using System.Runtime.InteropServices;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Pdf.Worker;

/// <summary>
/// Windows' own text recognition, Windows.Media.Ocr (decisions for review, Q71), called through its
/// WinRT interfaces directly, so nothing is downloaded or added: the recognizer and its languages
/// come with Windows. Interface IDs and method order are those in Windows' metadata
/// (System32\WinMetadata); IMemoryBufferByteAccess's is MemoryBuffer.h's. It runs on the calling
/// thread, which must not be a single-threaded apartment's.
/// </summary>
public static unsafe partial class WindowsOcr
{
    private static readonly Guid IOcrEngineStatics = new("5bffa85a-3384-3540-9940-699120d428a8");
    private static readonly Guid ILanguageFactory = new("9b0252ac-0c27-44f8-b792-9793fb66c63e");
    private static readonly Guid ISoftwareBitmapFactory = new("c99feb69-2d62-4d47-a6b3-4fdb6a07fdf8");
    private static readonly Guid IMemoryBuffer = new("fbc4dd2a-245b-11e4-af98-689423260cf8");
    private static readonly Guid IMemoryBufferByteAccess = new("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
    private static readonly Guid IClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    private static readonly Guid IAsyncInfo = new("00000036-0000-0000-c000-000000000046");

    private const int Bgra8 = 87;
    private const int WriteAccess = 2;
    private const int Started = 0, Completed = 1;

    /// <summary>Whether this system has Windows' text recognition: Windows 10 or later.</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240);

    /// <summary>The languages Windows can recognize here, as (tag, name), such as ("en-US", "English (United States)").</summary>
    public static IReadOnlyList<(string Tag, string Name)> Languages()
    {
        if (!IsSupported)
        {
            return [];
        }

        Initialize();
        nint statics = Factory("Windows.Media.Ocr.OcrEngine", IOcrEngineStatics);
        nint vector = 0;
        try
        {
            Check(Call(statics, 7, &vector));
            var languages = new List<(string, string)>();
            uint count = Size(vector);
            for (uint i = 0; i < count; i++)
            {
                nint language = At(vector, i);
                try
                {
                    languages.Add((String(language, 6), String(language, 7)));
                }
                finally
                {
                    Release(language);
                }
            }

            return languages;
        }
        finally
        {
            Release(vector);
            Release(statics);
        }
    }

    /// <summary>The largest width or height Windows' recognizer takes, in pixels.</summary>
    public static int MaxImageDimension()
    {
        Initialize();
        nint statics = Factory("Windows.Media.Ocr.OcrEngine", IOcrEngineStatics);
        try
        {
            uint size;
            Check(((delegate* unmanaged<nint, uint*, int>)Vtable(statics)[6])(statics, &size));
            return (int)size;
        }
        finally
        {
            Release(statics);
        }
    }

    /// <summary>
    /// The words in a picture (BGRA, 4 bytes a pixel), each with its box in the picture's pixels, in
    /// reading order by line; and the language used. With no <paramref name="languageTag"/>, the
    /// reader's own languages are tried, in their order.
    /// </summary>
    /// <exception cref="OcrUnavailableException">Windows has no recognizer for the language.</exception>
    public static (IReadOnlyList<RecognizedWord> Words, string Language) Recognize(ReadOnlySpan<byte> bgra, int width, int height, int stride, string? languageTag)
    {
        if (!IsSupported)
        {
            throw new OcrUnavailableException("Text recognition needs Windows 10 or later.");
        }

        Initialize();
        nint engine = Engine(languageTag);
        nint bitmap = 0, operation = 0, result = 0;
        try
        {
            bitmap = Bitmap(bgra, width, height, stride);
            Check(((delegate* unmanaged<nint, nint, nint*, int>)Vtable(engine)[6])(engine, bitmap, &operation));
            result = Await(operation);
            string language = RecognizerLanguage(engine);
            return (Words(result), language);
        }
        finally
        {
            Release(result);
            Release(operation);
            Release(bitmap);
            Release(engine);
        }
    }

    private static nint Engine(string? languageTag)
    {
        nint statics = Factory("Windows.Media.Ocr.OcrEngine", IOcrEngineStatics);
        nint engine = 0;
        try
        {
            if (languageTag is { Length: > 0 })
            {
                nint factory = Factory("Windows.Globalization.Language", ILanguageFactory);
                nint tag = CreateString(languageTag), language = 0;
                try
                {
                    Check(((delegate* unmanaged<nint, nint, nint*, int>)Vtable(factory)[6])(factory, tag, &language));
                    Check(((delegate* unmanaged<nint, nint, nint*, int>)Vtable(statics)[9])(statics, language, &engine));
                }
                finally
                {
                    Release(language);
                    DeleteString(tag);
                    Release(factory);
                }
            }
            else
            {
                Check(Call(statics, 10, &engine));
            }
        }
        finally
        {
            Release(statics);
        }

        return engine != 0 ? engine : throw new OcrUnavailableException(languageTag is { Length: > 0 }
            ? $"Windows has no text recognition for {languageTag}."
            : "Windows has no text recognition for your languages.");
    }

    private static string RecognizerLanguage(nint engine)
    {
        nint language = 0;
        Check(Call(engine, 7, &language));
        try
        {
            return String(language, 6);
        }
        finally
        {
            Release(language);
        }
    }

    // A SoftwareBitmap holding the pixels, written through its buffer.
    private static nint Bitmap(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        nint factory = Factory("Windows.Graphics.Imaging.SoftwareBitmap", ISoftwareBitmapFactory);
        nint bitmap = 0;
        try
        {
            Check(((delegate* unmanaged<nint, int, int, int, nint*, int>)Vtable(factory)[6])(factory, Bgra8, width, height, &bitmap));
        }
        finally
        {
            Release(factory);
        }

        nint buffer = 0, memory = 0, reference = 0, access = 0;
        try
        {
            Check(((delegate* unmanaged<nint, int, nint*, int>)Vtable(bitmap)[15])(bitmap, WriteAccess, &buffer));
            Plane plane;
            Check(((delegate* unmanaged<nint, int, Plane*, int>)Vtable(buffer)[7])(buffer, 0, &plane));
            memory = Query(buffer, IMemoryBuffer);
            Check(Call(memory, 6, &reference));
            access = Query(reference, IMemoryBufferByteAccess);
            byte* data;
            uint capacity;
            Check(((delegate* unmanaged<nint, byte**, uint*, int>)Vtable(access)[3])(access, &data, &capacity));
            int row = width * 4;
            if (plane.Stride < row || (long)plane.StartIndex + ((long)(height - 1) * plane.Stride) + row > capacity || bgra.Length < ((height - 1) * stride) + row)
            {
                throw new InvalidOperationException("The picture does not fit the recognizer's buffer.");
            }

            for (int y = 0; y < height; y++)
            {
                bgra.Slice(y * stride, row).CopyTo(new Span<byte>(data + plane.StartIndex + ((long)y * plane.Stride), row));
            }
        }
        catch
        {
            Release(bitmap);
            throw;
        }
        finally
        {
            Release(access);
            Close(reference);
            Release(reference);
            Release(memory);
            Close(buffer);
            Release(buffer);
        }

        return bitmap;
    }

    // Waits for an IAsyncOperation and gives its result.
    private static nint Await(nint operation)
    {
        nint info = Query(operation, IAsyncInfo);
        try
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            int status;
            while (true)
            {
                Check(((delegate* unmanaged<nint, int*, int>)Vtable(info)[7])(info, &status));
                if (status != Started)
                {
                    break;
                }

                if (waited.Elapsed > TimeSpan.FromMinutes(2))
                {
                    ((delegate* unmanaged<nint, int>)Vtable(info)[9])(info);
                    throw new TimeoutException("Text recognition took too long.");
                }

                Thread.Sleep(5);
            }

            if (status != Completed)
            {
                int error;
                Check(((delegate* unmanaged<nint, int*, int>)Vtable(info)[8])(info, &error));
                throw new InvalidOperationException($"Text recognition failed (0x{error:X8}).");
            }

            nint result = 0;
            Check(Call(operation, 8, &result));
            return result;
        }
        finally
        {
            Release(info);
        }
    }

    private static List<RecognizedWord> Words(nint result)
    {
        var words = new List<RecognizedWord>();
        nint lines = 0;
        Check(Call(result, 6, &lines));
        try
        {
            uint lineCount = Size(lines);
            for (uint l = 0; l < lineCount; l++)
            {
                nint line = At(lines, l), lineWords = 0;
                try
                {
                    Check(Call(line, 6, &lineWords));
                    uint wordCount = Size(lineWords);
                    for (uint w = 0; w < wordCount; w++)
                    {
                        nint word = At(lineWords, w);
                        try
                        {
                            Rect box;
                            Check(((delegate* unmanaged<nint, Rect*, int>)Vtable(word)[6])(word, &box));
                            string text = String(word, 7);
                            if (text.Length > 0)
                            {
                                words.Add(new RecognizedWord(text, (int)l, box.X, box.Y, box.X + box.Width, box.Y + box.Height));
                            }
                        }
                        finally
                        {
                            Release(word);
                        }
                    }
                }
                finally
                {
                    Release(lineWords);
                    Release(line);
                }
            }
        }
        finally
        {
            Release(lines);
        }

        return words;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Plane
    {
        public int StartIndex;
        public int Width;
        public int Height;
        public int Stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public float X;
        public float Y;
        public float Width;
        public float Height;
    }

    private static void Initialize()
    {
        // The multithreaded apartment; a thread already in it gets S_FALSE, which is fine.
        _ = RoInitialize(1);
    }

    private static nint Factory(string className, Guid iid)
    {
        nint name = CreateString(className), factory = 0;
        try
        {
            Check(RoGetActivationFactory(name, &iid, &factory));
            return factory;
        }
        finally
        {
            DeleteString(name);
        }
    }

    private static void** Vtable(nint instance) => *(void***)instance;

    private static int Call(nint instance, int slot, nint* result) =>
        ((delegate* unmanaged<nint, nint*, int>)Vtable(instance)[slot])(instance, result);

    private static nint Query(nint instance, Guid iid)
    {
        nint result = 0;
        Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Vtable(instance)[0])(instance, &iid, &result));
        return result;
    }

    private static void Release(nint instance)
    {
        if (instance != 0)
        {
            ((delegate* unmanaged<nint, uint>)Vtable(instance)[2])(instance);
        }
    }

    private static void Close(nint instance)
    {
        if (instance == 0)
        {
            return;
        }

        nint closable = 0;
        Guid iid = IClosable;
        if (((delegate* unmanaged<nint, Guid*, nint*, int>)Vtable(instance)[0])(instance, &iid, &closable) >= 0 && closable != 0)
        {
            ((delegate* unmanaged<nint, int>)Vtable(closable)[6])(closable);
            Release(closable);
        }
    }

    private static uint Size(nint vector)
    {
        uint size;
        Check(((delegate* unmanaged<nint, uint*, int>)Vtable(vector)[7])(vector, &size));
        return size;
    }

    private static nint At(nint vector, uint index)
    {
        nint item = 0;
        Check(((delegate* unmanaged<nint, uint, nint*, int>)Vtable(vector)[6])(vector, index, &item));
        return item;
    }

    // A string property: the HSTRING the method at the slot gives, as text.
    private static string String(nint instance, int slot)
    {
        nint value = 0;
        Check(Call(instance, slot, &value));
        try
        {
            if (value == 0)
            {
                return string.Empty;
            }

            uint length;
            char* chars = WindowsGetStringRawBuffer(value, &length);
            return new string(chars, 0, (int)length);
        }
        finally
        {
            DeleteString(value);
        }
    }

    private static nint CreateString(string text)
    {
        nint value = 0;
        fixed (char* chars = text)
        {
            Check(WindowsCreateString(chars, (uint)text.Length, &value));
        }

        return value;
    }

    private static void DeleteString(nint value)
    {
        if (value != 0)
        {
            _ = WindowsDeleteString(value);
        }
    }

    private static void Check(int hresult)
    {
        if (hresult < 0)
        {
            throw new InvalidOperationException($"Windows' text recognition failed (0x{hresult:X8}).");
        }
    }

    [LibraryImport("combase.dll")]
    private static partial int RoInitialize(int initType);

    [LibraryImport("combase.dll")]
    private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);

    [LibraryImport("combase.dll")]
    private static partial int WindowsCreateString(char* sourceString, uint length, nint* value);

    [LibraryImport("combase.dll")]
    private static partial int WindowsDeleteString(nint value);

    [LibraryImport("combase.dll")]
    private static partial char* WindowsGetStringRawBuffer(nint value, uint* length);
}
