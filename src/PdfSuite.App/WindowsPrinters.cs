using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The Windows printers, for fiypdf's Print window (decisions for review, Q55): their names, the
/// default one, each one's settings as a DEVMODE, its own settings window, and its paper and printable
/// area. Only printer information is read here; the document is printed by the worker.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WindowsPrinters
{
    private const int PrinterEnumLocal = 0x2, PrinterEnumConnections = 0x4;
    private const int DmOutBuffer = 2, DmInPrompt = 4, DmInBuffer = 8;
    private const int IdOk = 1;
    private const int HorzRes = 8, VertRes = 10, LogPixelsX = 88, LogPixelsY = 90, PhysicalWidth = 110, PhysicalHeight = 111, PhysicalOffsetX = 112, PhysicalOffsetY = 113;

    // DEVMODEW: the fields fiypdf sets, by their offsets, and the dmFields bits that say they are set.
    private const int FieldsOffset = 72, OrientationOffset = 76, CopiesOffset = 86, CollateOffset = 100;
    private const uint DmOrientation = 0x1, DmCopies = 0x100, DmCollate = 0x8000;

    /// <summary>The installed printers' names, the default first.</summary>
    public static IReadOnlyList<string> Names()
    {
        var names = new List<string>();
        uint needed = 0, returned = 0;
        EnumPrintersW(PrinterEnumLocal | PrinterEnumConnections, null, 4, null, 0, &needed, &returned);
        if (needed > 0)
        {
            byte[] buffer = new byte[needed];
            fixed (byte* start = buffer)
            {
                if (EnumPrintersW(PrinterEnumLocal | PrinterEnumConnections, null, 4, start, needed, &needed, &returned))
                {
                    var info = (PrinterInfo4*)start;
                    for (int i = 0; i < returned; i++)
                    {
                        if (Marshal.PtrToStringUni((nint)info[i].PrinterName) is { Length: > 0 } name)
                        {
                            names.Add(name);
                        }
                    }
                }
            }
        }

        if (DefaultName() is string preferred && names.Remove(preferred))
        {
            names.Insert(0, preferred);
        }

        return names;
    }

    /// <summary>The default printer's name, or null when there is none.</summary>
    public static string? DefaultName()
    {
        uint size = 0;
        GetDefaultPrinterW(null, &size);
        if (size == 0)
        {
            return null;
        }

        char[] buffer = new char[size];
        fixed (char* name = buffer)
        {
            return GetDefaultPrinterW(name, &size) ? new string(name) : null;
        }
    }

    /// <summary>The printer's default settings, or empty when they cannot be read.</summary>
    public static byte[] DefaultSettings(string printer) => Settings(printer, 0, null, DmOutBuffer) ?? [];

    /// <summary>
    /// The settings with copies, collation and, unless automatic, the paper's orientation set, checked
    /// by the printer's driver; the settings unchanged when the driver will not take them.
    /// </summary>
    public static byte[] WithChoices(string printer, byte[] settings, int copies, bool collate, PrintOrientation orientation)
    {
        if (settings.Length < CollateOffset + 2)
        {
            return settings;
        }

        byte[] changed = [.. settings];
        uint fields = BitConverter.ToUInt32(changed, FieldsOffset) | DmCopies | DmCollate;
        BitConverter.TryWriteBytes(changed.AsSpan(CopiesOffset), (short)Math.Clamp(copies, 1, 999));
        BitConverter.TryWriteBytes(changed.AsSpan(CollateOffset), (short)(collate ? 1 : 0));
        if (orientation != PrintOrientation.Automatic)
        {
            fields |= DmOrientation;
            BitConverter.TryWriteBytes(changed.AsSpan(OrientationOffset), (short)(orientation == PrintOrientation.Landscape ? 2 : 1));
        }

        BitConverter.TryWriteBytes(changed.AsSpan(FieldsOffset), fields);
        return Settings(printer, 0, changed, DmInBuffer | DmOutBuffer) ?? settings;
    }

    /// <summary>The printer's own settings window; the new settings, or null if cancelled.</summary>
    public static byte[]? Edit(nint owner, string printer, byte[] settings) =>
        Settings(printer, owner, settings.Length > 0 ? settings : null, DmInPrompt | DmOutBuffer | (settings.Length > 0 ? DmInBuffer : 0));

    /// <summary>The paper and its printable area with these settings, or US Letter when the printer cannot say.</summary>
    public static PrintSheet Sheet(string printer, byte[] settings)
    {
        nint dc;
        fixed (byte* devMode = settings)
        {
            dc = CreateICW("WINSPOOL", printer, null, settings.Length > 0 ? devMode : null);
        }

        if (dc == 0)
        {
            return PrintSheet.Letter;
        }

        try
        {
            int width = GetDeviceCaps(dc, PhysicalWidth), height = GetDeviceCaps(dc, PhysicalHeight);
            if (width <= 0 || height <= 0)
            {
                return PrintSheet.Letter;
            }

            return PrintSheet.FromDevice(width, height, GetDeviceCaps(dc, PhysicalOffsetX), GetDeviceCaps(dc, PhysicalOffsetY),
                GetDeviceCaps(dc, HorzRes), GetDeviceCaps(dc, VertRes), GetDeviceCaps(dc, LogPixelsX), GetDeviceCaps(dc, LogPixelsY));
        }
        finally
        {
            DeleteDC(dc);
        }
    }

    // DocumentPropertiesW, sized first; null when the printer cannot be opened, or the person cancelled.
    private static byte[]? Settings(string printer, nint owner, byte[]? input, int mode)
    {
        nint handle;
        if (!OpenPrinterW(printer, &handle, 0))
        {
            return null;
        }

        try
        {
            int size = DocumentPropertiesW(0, handle, printer, null, null, 0);
            if (size <= 0)
            {
                return null;
            }

            byte[] output = new byte[size];
            byte[] given = input is { Length: > 0 } ? [.. input, .. new byte[Math.Max(0, size - input.Length)]] : new byte[size];
            fixed (byte* outBuffer = output)
            fixed (byte* inBuffer = given)
            {
                int result = DocumentPropertiesW(owner, handle, printer, outBuffer, input is null ? null : inBuffer, mode);
                return result == IdOk || ((mode & DmInPrompt) == 0 && result >= 0) ? output : null;
            }
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo4
    {
        public char* PrinterName;
        public char* ServerName;
        public uint Attributes;
    }

    [LibraryImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumPrintersW(int flags, char* name, int level, byte* buffer, uint size, uint* needed, uint* returned);

    [LibraryImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinterW(char* buffer, uint* size);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinterW(string name, nint* handle, nint defaults);

    [LibraryImport("winspool.drv", EntryPoint = "ClosePrinter")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClosePrinter(nint handle);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DocumentPropertiesW(nint window, nint printer, string device, byte* output, byte* input, int mode);

    [LibraryImport("gdi32.dll", EntryPoint = "CreateICW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateICW(string driver, string device, string? port, byte* devMode);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(nint dc, int index);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);
}
