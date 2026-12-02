using System.Diagnostics;

namespace PdfSuite.Pdf.Remote;

/// <summary>A program on this computer that can save Office documents as PDF.</summary>
public sealed record OfficeConverter(string Name, string Kind, string Program);

/// <summary>The program could not make a PDF of the file.</summary>
public sealed class OfficeConversionException(string message, string detail = "") : Exception(message)
{
    /// <summary>What the program said, for logs and tests; not shown to the reader.</summary>
    public string Detail { get; } = detail;
}

/// <summary>
/// Word, Excel and PowerPoint files (and their OpenDocument cousins) made into PDFs by the office
/// programs already on the computer (decisions for review, Q73): Microsoft Office on Windows, driven
/// by a short Windows PowerShell script through its automation interface, or LibreOffice anywhere,
/// headless. Nothing is downloaded. Each conversion runs in a process of its own, invisibly, with
/// macros forced off, alerts off, the file opened read-only and kept off recent-file lists; a file
/// with a password fails rather than asking. An Office program the reader already had running is
/// left running, with its settings as they were.
/// </summary>
public static class OfficeConversion
{
    private static readonly string[] WordFiles = [".doc", ".docx", ".docm", ".dot", ".dotx", ".rtf", ".odt"];
    private static readonly string[] ExcelFiles = [".xls", ".xlsx", ".xlsm", ".xlsb", ".ods"];
    private static readonly string[] PowerPointFiles = [".ppt", ".pptx", ".pptm", ".pps", ".ppsx", ".odp"];

    /// <summary>The file extensions this converts, such as ".docx".</summary>
    public static IReadOnlyList<string> Extensions { get; } = [.. WordFiles, .. ExcelFiles, .. PowerPointFiles];

    public static bool IsOfficeName(string name) => Extensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>How long a conversion may take before it is stopped.</summary>
    public static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(3);

    /// <summary>The program that will convert a file of this name here, or null if none is installed.</summary>
    public static OfficeConverter? For(string name)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (OperatingSystem.IsWindows() && WindowsPowerShell() is string shell)
        {
            (string ProgId, string Kind, string Name)? office =
                WordFiles.Contains(extension) ? ("Word.Application", "word", "Microsoft Word")
                : ExcelFiles.Contains(extension) ? ("Excel.Application", "excel", "Microsoft Excel")
                : PowerPointFiles.Contains(extension) ? ("PowerPoint.Application", "powerpoint", "Microsoft PowerPoint")
                : null;
            if (office is { } o && Registered(o.ProgId))
            {
                return new OfficeConverter(o.Name, o.Kind, shell);
            }
        }

        return Extensions.Contains(extension) && LibreOffice() is string soffice ? new OfficeConverter("LibreOffice", "libreoffice", soffice) : null;
    }

    /// <summary>
    /// LibreOffice, if installed, to make Word documents of PDFs (Q79). Microsoft Word is not used:
    /// it asks before converting a PDF, which an unseen Word cannot show, so it would wait forever.
    /// </summary>
    public static OfficeConverter? ForPdfToWord() => LibreOffice() is string soffice ? new OfficeConverter("LibreOffice", "libreoffice", soffice) : null;

    /// <summary>A PDF made into a Word document (.docx) by LibreOffice.</summary>
    /// <exception cref="OfficeConversionException">LibreOffice failed, took too long, or made no document.</exception>
    public static Task<byte[]> PdfToWordAsync(string path, OfficeConverter converter, CancellationToken cancellationToken = default) =>
        ConvertAsync(path, converter, cancellationToken, toWord: true);

    /// <summary>The file as a PDF, made by the program.</summary>
    /// <exception cref="OfficeConversionException">The program failed, took too long, or made no PDF.</exception>
    public static async Task<byte[]> ConvertAsync(string path, OfficeConverter converter, CancellationToken cancellationToken = default) =>
        await ConvertAsync(path, converter, cancellationToken, toWord: false).ConfigureAwait(false);

    private static async Task<byte[]> ConvertAsync(string path, OfficeConverter converter, CancellationToken cancellationToken, bool toWord)
    {
        string folder = Path.Combine(Path.GetTempPath(), "fiypdf-convert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string output = Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + (toWord ? ".docx" : ".pdf"));
            var start = new ProcessStartInfo(converter.Program)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = folder,
            };
            if (converter.Kind == "libreoffice")
            {
                // A profile of its own, so a LibreOffice the reader has open is not used or changed.
                string[] convert = toWord ? ["--infilter=writer_pdf_import", "--convert-to", "docx:MS Word 2007 XML"] : ["--convert-to", "pdf"];
                foreach (string argument in new[] { "--headless", "--norestore", "--nolockcheck", "--nodefault", "-env:UserInstallation=" + new Uri(Path.Combine(folder, "profile")).AbsoluteUri }.Concat(convert).Concat(["--outdir", folder, path]))
                {
                    start.ArgumentList.Add(argument);
                }
            }
            else
            {
                string script = Path.Combine(folder, "convert.ps1");
                await File.WriteAllTextAsync(script, Script, cancellationToken).ConfigureAwait(false);
                foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-Kind", converter.Kind, "-In", path, "-Out", output })
                {
                    start.ArgumentList.Add(argument);
                }
            }

            // Office programs started for this conversion, found afterwards if it hangs (Q79).
            HashSet<int> before = OfficeProcesses().Select(p => p.Id).ToHashSet();
            DateTime started = DateTime.Now;
            using var process = Process.Start(start) ?? throw new OfficeConversionException($"{converter.Name} could not be started.");
            Task<string> errors = process.StandardError.ReadToEndAsync(cancellationToken);
            _ = process.StandardOutput.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                StopStarted(before, started);
                throw cancellationToken.IsCancellationRequested
                    ? new OperationCanceledException(cancellationToken)
                    : new OfficeConversionException($"{converter.Name} took too long to make a PDF of {Path.GetFileName(path)}.");
            }

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                string detail = (await errors.ConfigureAwait(false)).Trim();
                throw new OfficeConversionException(detail.Contains("password", StringComparison.OrdinalIgnoreCase)
                    ? $"{Path.GetFileName(path)} has a password. Open it in {converter.Name}, remove the password or save it as PDF there."
                    : $"{converter.Name} could not make a PDF of {Path.GetFileName(path)}.", detail);
            }

            return await File.ReadAllBytesAsync(output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A program still holding a file there; the system's temporary folder is cleaned later.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static readonly string[] OfficeProgramNames = ["WINWORD", "EXCEL", "POWERPNT", "soffice.bin", "soffice"];

    private static Process[] OfficeProcesses() => [.. OfficeProgramNames.SelectMany(Process.GetProcessesByName)];

    // An Office program this conversion started and that has no window of its own is waiting on
    // something no one can see; it is stopped, so it does not stay behind. Programs the reader has
    // open, or opened during the conversion with a window, are left alone.
    private static void StopStarted(HashSet<int> before, DateTime started)
    {
        foreach (Process program in OfficeProcesses())
        {
            using (program)
            {
                try
                {
                    if (!before.Contains(program.Id) && program.StartTime >= started.AddSeconds(-1) && program.MainWindowHandle == 0)
                    {
                        program.Kill();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // Gone already, or not ours to stop.
                }
            }
        }
    }

    private static string? WindowsPowerShell()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(path) ? path : null;
    }

    private static bool Registered(string progId)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(progId + @"\CLSID");
        return key is not null;
    }

    private static string? LibreOffice()
    {
        IEnumerable<string> places = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
               Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe")]
            : OperatingSystem.IsMacOS()
                ? ["/Applications/LibreOffice.app/Contents/MacOS/soffice"]
                : ["/usr/bin/soffice", "/usr/bin/libreoffice", "/usr/local/bin/soffice", "/snap/bin/libreoffice", "/opt/libreoffice/program/soffice"];
        return places.FirstOrDefault(File.Exists);
    }

    // Opens the file read-only with macros forced off (msoAutomationSecurityForceDisable) and alerts
    // off, saves it as PDF, closes it, and quits the program only if it has nothing else open and is
    // not showing: an instance the reader is using is left alone, its settings put back. A dummy
    // password makes a protected file fail instead of asking (for Excel, the open password only: a
    // dummy write-reservation password makes it refuse ordinary files).
    private const string Script = """
        param([string] $Kind, [string] $In, [string] $Out)
        $ErrorActionPreference = 'Stop'
        $missing = [Type]::Missing
        $none = 'fiypdf-has-no-password'
        $progId = @{ word = 'Word.Application'; excel = 'Excel.Application'; powerpoint = 'PowerPoint.Application' }[$Kind]
        $app = New-Object -ComObject $progId
        $alerts = $app.DisplayAlerts
        $security = $app.AutomationSecurity
        $file = $null
        try {
            $app.AutomationSecurity = 3
            switch ($Kind) {
                'word' {
                    $app.DisplayAlerts = 0
                    $file = $app.Documents.Open($In, $false, $true, $false, $none, $none)
                    $file.ExportAsFixedFormat($Out, 17)
                }
                'excel' {
                    $app.DisplayAlerts = $false
                    $file = $app.Workbooks.Open($In, 0, $true, $missing, $none)
                    $file.ExportAsFixedFormat(0, $Out)
                }
                'powerpoint' {
                    $app.DisplayAlerts = 1
                    $file = $app.Presentations.Open($In, -1, 0, 0)
                    $file.SaveAs($Out, 32)
                }
            }
        } finally {
            # Each step on its own, so a failure in one never keeps the program running. Quit takes
            # no arguments: Word's are by reference, which PowerShell will not pass as plain values.
            try { if ($file) { if ($Kind -eq 'word') { $file.Close(0) } elseif ($Kind -eq 'excel') { $file.Close($false) } else { $file.Close() } } } catch { }
            try { $app.DisplayAlerts = $alerts } catch { }
            try { $app.AutomationSecurity = $security } catch { }
            try {
                $open = switch ($Kind) { 'word' { $app.Documents.Count } 'excel' { $app.Workbooks.Count } 'powerpoint' { $app.Presentations.Count } }
                $shown = if ($Kind -eq 'powerpoint') { $app.Visible -ne 0 } else { [bool]$app.Visible }
                if ($open -eq 0 -and -not $shown) { $app.Quit() }
            } catch { }
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($app) } catch { }
        }
        """;
}
