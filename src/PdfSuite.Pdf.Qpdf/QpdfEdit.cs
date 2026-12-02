using System.Runtime.InteropServices;

namespace PdfSuite.Pdf.Qpdf;

/// <summary>A qpdf object handle, valid while the <see cref="QpdfEdit"/> that made it is open.</summary>
public readonly record struct QpdfObject(uint Handle);

/// <summary>
/// Edits a document through qpdf's object API: read, change dictionaries, arrays and streams,
/// write a complete new file. Redaction uses it to strip document-level content; the fixture
/// generator uses it to build structures PDFium cannot write. Every call checks qpdf's error state,
/// so a failed edit throws at once rather than at save time.
/// </summary>
public sealed unsafe class QpdfEdit : IDisposable
{
    private readonly QpdfFile _file;

    private QpdfEdit(QpdfFile file) => _file = file;

    public static QpdfEdit Open(ReadOnlySpan<byte> pdf, string? password = null) => new(QpdfFile.Read(pdf, password));

    /// <summary>
    /// Opens a copy that qpdf has rewritten keeping unreferenced objects. Objects are then numbered
    /// from 1 with generation 0, so <see cref="AllObjects"/> sees everything the file holds, not
    /// just what the trailer reaches. Encryption is removed, so a password is needed for encrypted input.
    /// </summary>
    public static QpdfEdit OpenEverything(ReadOnlySpan<byte> pdf, string? password = null)
    {
        byte[] renumbered;
        using (var file = QpdfFile.Read(pdf, password))
        {
            renumbered = file.Write(
                handle =>
                {
                    QpdfNative.qpdf_set_preserve_unreferenced_objects(handle, 1);
                    QpdfNative.qpdf_set_preserve_encryption(handle, 0);
                },
                encryptedOutput: false);
        }

        return Open(renumbered);
    }

    public QpdfObject Root => Checked(QpdfNative.qpdf_get_root(Handle));

    public QpdfObject Trailer => Checked(QpdfNative.qpdf_get_trailer(Handle));

    public int PageCount => Checked(QpdfNative.qpdf_get_num_pages(Handle));

    private nint Handle => _file.Handle;

    public QpdfObject Page(int index) => Checked(QpdfNative.qpdf_get_page_n(Handle, (nuint)index));

    public QpdfObject Get(QpdfObject dictionary, string key) => Checked(QpdfNative.qpdf_oh_get_key(Handle, dictionary.Handle, key));

    public bool Has(QpdfObject dictionary, string key) => Checked(QpdfNative.qpdf_oh_has_key(Handle, dictionary.Handle, key)) != 0;

    public int IntValue(QpdfObject value) => Checked(QpdfNative.qpdf_oh_get_int_value_as_int(Handle, value.Handle));

    // The type checks take an empty handle (default) as no object, without asking qpdf, which would
    // otherwise record an error for an unknown handle and report it on the next call.
    public bool IsNumber(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_number(Handle, value.Handle) != 0;

    public double NumberValue(QpdfObject value)
    {
        double result = QpdfNative.qpdf_oh_get_numeric_value(Handle, value.Handle);
        _file.ThrowIfError();
        return result;
    }

    /// <summary>A name's text with its slash ("/Highlight"), or null if the value is not a name.</summary>
    public string? NameValue(QpdfObject value)
    {
        if (value.Handle == 0 || QpdfNative.qpdf_oh_is_name(Handle, value.Handle) == 0)
        {
            return null;
        }

        nint name = QpdfNative.qpdf_oh_get_name(Handle, value.Handle);
        _file.ThrowIfError();
        return Marshal.PtrToStringUTF8(name);
    }

    public bool IsDictionary(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_dictionary(Handle, value.Handle) != 0;

    public bool IsArray(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_array(Handle, value.Handle) != 0;

    public bool IsStream(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_stream(Handle, value.Handle) != 0;

    public bool IsString(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_string(Handle, value.Handle) != 0;

    public bool IsNull(QpdfObject value) => value.Handle == 0 || QpdfNative.qpdf_oh_is_null(Handle, value.Handle) != 0;

    /// <summary>Whether this is a reference to an object of its own rather than a value held in place.</summary>
    public bool IsIndirect(QpdfObject value) => value.Handle != 0 && QpdfNative.qpdf_oh_is_indirect(Handle, value.Handle) != 0;

    /// <summary>Whether <paramref name="value"/> is the name <paramref name="name"/> (written with its slash, "/Page").</summary>
    public bool IsName(QpdfObject value, string name) => value.Handle != 0 && QpdfNative.qpdf_oh_is_name_and_equals(Handle, value.Handle, name) != 0;

    /// <summary>The object number of an indirect object; 0 for a direct value.</summary>
    public int ObjectId(QpdfObject value) => Checked(QpdfNative.qpdf_oh_get_object_id(Handle, value.Handle));

    public IReadOnlyList<string> Keys(QpdfObject dictionary)
    {
        var keys = new List<string>();
        QpdfNative.qpdf_oh_begin_dict_key_iter(Handle, dictionary.Handle);
        while (QpdfNative.qpdf_oh_dict_more_keys(Handle) != 0)
        {
            keys.Add(Marshal.PtrToStringUTF8(QpdfNative.qpdf_oh_dict_next_key(Handle))!);
        }

        _file.ThrowIfError();
        return keys;
    }

    /// <summary>
    /// Every indirect object with generation 0, by object number from 1 to the trailer's /Size.
    /// Complete for files opened with <see cref="OpenEverything"/>.
    /// </summary>
    public IEnumerable<QpdfObject> AllObjects()
    {
        int size = Checked(QpdfNative.qpdf_oh_get_int_value_as_int(Handle, Get(Trailer, "/Size").Handle));
        for (int id = 1; id < size; id++)
        {
            QpdfObject value = Checked(QpdfNative.qpdf_get_object_by_id(Handle, id, 0));
            if (!IsNull(value))
            {
                yield return value;
            }
        }
    }

    /// <summary>A string's value as text: PDFDocEncoding and UTF-16 decoded.</summary>
    public string Text(QpdfObject value)
    {
        nint utf8 = QpdfNative.qpdf_oh_get_utf8_value(Handle, value.Handle);
        _file.ThrowIfError();
        return Marshal.PtrToStringUTF8(utf8) ?? "";
    }

    /// <summary>A string's bytes as written, with escapes and hex resolved but no text decoding.</summary>
    public byte[] Bytes(QpdfObject value)
    {
        nuint length;
        byte* bytes = QpdfNative.qpdf_oh_get_binary_string_value(Handle, value.Handle, &length);
        _file.ThrowIfError();
        return new ReadOnlySpan<byte>(bytes, checked((int)length)).ToArray();
    }

    /// <summary>A stream's data with general-purpose filters (such as Flate) decoded; raw if they cannot be.</summary>
    public byte[] StreamData(QpdfObject stream) => StreamData(stream, QpdfNative.qpdf_dl_generalized, out _);

    /// <summary>A stream's data as stored, its filters not undone (but decrypted).</summary>
    public byte[] RawStreamData(QpdfObject stream) => StreamData(stream, QpdfNative.qpdf_dl_none, out _);

    /// <summary>A stream's data with general-purpose filters decoded, and whether all its filters were.</summary>
    public byte[] DecodedStreamData(QpdfObject stream, out bool decoded) => StreamData(stream, QpdfNative.qpdf_dl_generalized, out decoded);

    private byte[] StreamData(QpdfObject stream, int level, out bool decoded)
    {
        byte* buffer = null;
        nuint length;
        int filtered = 0;
        QpdfNative.qpdf_oh_get_stream_data(Handle, stream.Handle, level, &filtered, &buffer, &length);
        decoded = filtered != 0;
        try
        {
            _file.ThrowIfError();
            return new ReadOnlySpan<byte>(buffer, checked((int)length)).ToArray();
        }
        finally
        {
            if (buffer != null)
            {
                QpdfNative.qpdf_oh_free_buffer(&buffer);
            }
        }
    }

    /// <summary>Replaces a stream's data with <paramref name="data"/>, unfiltered.</summary>
    public void ReplaceStreamData(QpdfObject stream, ReadOnlySpan<byte> data)
    {
        uint none = QpdfNative.qpdf_oh_new_null(Handle);
        _file.ThrowIfError();
        fixed (byte* bytes = data)
        {
            QpdfNative.qpdf_oh_replace_stream_data(Handle, stream.Handle, bytes, (nuint)data.Length, none, none);
        }

        _file.ThrowIfError();
    }

    /// <summary>Replaces a stream's data with <paramref name="data"/> already encoded by <paramref name="filter"/>, a name; any decode parameters go.</summary>
    public void ReplaceStreamData(QpdfObject stream, ReadOnlySpan<byte> data, QpdfObject filter)
    {
        uint none = QpdfNative.qpdf_oh_new_null(Handle);
        _file.ThrowIfError();
        fixed (byte* bytes = data)
        {
            QpdfNative.qpdf_oh_replace_stream_data(Handle, stream.Handle, bytes, (nuint)data.Length, filter.Handle, none);
        }

        _file.ThrowIfError();
    }

    public IReadOnlyList<QpdfObject> Items(QpdfObject array)
    {
        int count = Checked(QpdfNative.qpdf_oh_get_array_n_items(Handle, array.Handle));
        return [.. Enumerable.Range(0, count).Select(i => Checked(QpdfNative.qpdf_oh_get_array_item(Handle, array.Handle, i)))];
    }

    public void Set(QpdfObject dictionary, string key, QpdfObject value)
    {
        QpdfNative.qpdf_oh_replace_key(Handle, dictionary.Handle, key, value.Handle);
        _file.ThrowIfError();
    }

    public void Remove(QpdfObject dictionary, string key)
    {
        QpdfNative.qpdf_oh_remove_key(Handle, dictionary.Handle, key);
        _file.ThrowIfError();
    }

    public void Append(QpdfObject array, QpdfObject item)
    {
        QpdfNative.qpdf_oh_append_item(Handle, array.Handle, item.Handle);
        _file.ThrowIfError();
    }

    public QpdfObject NewDictionary() => Checked(QpdfNative.qpdf_oh_new_dictionary(Handle));

    public QpdfObject NewArray() => Checked(QpdfNative.qpdf_oh_new_array(Handle));

    public QpdfObject NewName(string name) => Checked(QpdfNative.qpdf_oh_new_name(Handle, name));

    /// <summary>A PDF text string (PDFDocEncoding where possible, otherwise UTF-16BE).</summary>
    public QpdfObject NewText(string text) => Checked(QpdfNative.qpdf_oh_new_unicode_string(Handle, text));

    /// <summary>A string of bytes, which need not be text.</summary>
    public QpdfObject NewBinaryString(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* b = bytes)
        {
            return Checked(QpdfNative.qpdf_oh_new_binary_string(Handle, b, (nuint)bytes.Length));
        }
    }

    public QpdfObject NewInteger(long value) => Checked(QpdfNative.qpdf_oh_new_integer(Handle, value));

    /// <summary>A real number written with at most <paramref name="decimals"/> decimal places.</summary>
    public QpdfObject NewReal(double value, int decimals = 3) => Checked(QpdfNative.qpdf_oh_new_real_from_double(Handle, value, decimals));

    public QpdfObject NewBoolean(bool value) => Checked(QpdfNative.qpdf_oh_new_bool(Handle, value ? 1 : 0));

    /// <summary>A new indirect stream holding <paramref name="data"/> unfiltered; set its dictionary entries with <see cref="StreamDictionary"/>.</summary>
    public QpdfObject NewStream(ReadOnlySpan<byte> data)
    {
        QpdfObject stream = Checked(QpdfNative.qpdf_oh_new_stream(Handle));
        ReplaceStreamData(stream, data);
        return stream;
    }

    public QpdfObject StreamDictionary(QpdfObject stream) => Checked(QpdfNative.qpdf_oh_get_dict(Handle, stream.Handle));

    public QpdfObject MakeIndirect(QpdfObject value) => Checked(QpdfNative.qpdf_make_indirect_object(Handle, value.Handle));

    /// <summary>Whether the document's permissions allow assembling it: inserting, rotating and deleting pages.</summary>
    public bool AllowsPageAssembly => Checked(QpdfNative.qpdf_allow_modify_assembly(Handle)) != 0;

    /// <summary>Whether the document's permissions allow other changes, such as to its details (ISO 32000-1 Table 22, bit 4).</summary>
    public bool AllowsOtherChanges => Checked(QpdfNative.qpdf_allow_modify_other(Handle)) != 0;

    /// <summary>Whether the document's permissions allow adding and changing annotations.</summary>
    public bool AllowsAnnotationChanges => Checked(QpdfNative.qpdf_allow_modify_annotation(Handle)) != 0;

    /// <summary>Copies attributes pages inherit from the page tree (/Rotate, /MediaBox, /Resources) onto each page, so pages can be moved.</summary>
    public void PushInheritedPageAttributes() => Checked(QpdfNative.qpdf_push_inherited_attributes_to_page(Handle));

    public void RemovePage(QpdfObject page) => Checked(QpdfNative.qpdf_remove_page(Handle, page.Handle));

    /// <summary>Appends a page: one of this document's, or one of <paramref name="from"/>'s, copied in.</summary>
    public void AddPage(QpdfEdit from, QpdfObject page) => Checked(QpdfNative.qpdf_add_page(Handle, from.Handle, page.Handle, 0));

    /// <summary>Writes the edited document as a complete new file (deterministic ID unless encrypted).</summary>
    /// <summary>Whether the document is encrypted.</summary>
    public bool IsEncrypted => _file.IsEncrypted;

    /// <summary>An object's value in PDF syntax, as Latin-1 bytes (strings may hold any byte); indirect objects inside it as "n g R".</summary>
    public byte[] Unparse(QpdfObject value)
    {
        nint text = QpdfNative.qpdf_oh_unparse_resolved(Handle, value.Handle);
        _file.ThrowIfError();
        // The C string's bytes as they are: qpdf writes strings that hold other bytes in hex.
        return text == 0 ? [] : MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)text).ToArray();
    }

    public int Generation(QpdfObject value) => Checked(QpdfNative.qpdf_oh_get_generation(Handle, value.Handle));

    public byte[] Save(bool inspectable = false) => _file.Write(_ => { }, encryptedOutput: _file.IsEncrypted, inspectable);

    /// <summary>Saves with streams compressed and, if <paramref name="objectStreams"/>, objects in compressed object streams (Q70).</summary>
    public byte[] SaveCompact(bool objectStreams) => _file.Write(
        handle =>
        {
            QpdfNative.qpdf_set_compress_streams(handle, 1);
            QpdfNative.qpdf_set_object_stream_mode(handle, objectStreams ? QpdfNative.qpdf_o_generate : QpdfNative.qpdf_o_preserve);
        },
        encryptedOutput: _file.IsEncrypted);

    public void Dispose() => _file.Dispose();

    private QpdfObject Checked(uint handle)
    {
        _file.ThrowIfError();
        return new QpdfObject(handle);
    }

    private int Checked(int value)
    {
        _file.ThrowIfError();
        return value;
    }
}
