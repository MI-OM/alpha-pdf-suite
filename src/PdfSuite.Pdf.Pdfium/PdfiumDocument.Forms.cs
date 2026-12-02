using System.Runtime.InteropServices;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium.Native;

namespace PdfSuite.Pdf.Pdfium;

/// <summary>
/// Form filling (PRD §4.12; decisions for review, Q59), through PDFium's own form engine: it knows
/// each field type's rules (maximum length, combs, radio groups, choice lists) and draws the new
/// appearance when a value changes. Scripts never run: this PDFium build has no JavaScript engine.
/// </summary>
public sealed unsafe partial class PdfiumDocument
{
    // FPDF_FORMFILLINFO, version 1, with every callback null. Its size varies by version, so a
    // generous zeroed block stands in for it.
    private const int FormFillInfoSize = 512;

    // The document's form environment, made once, before the first page is loaded, when the document
    // has a form; every loaded page is registered with it. It draws the fields and fills them in.
    private nint _form;
    private void* _formInfo;
    private bool _formChecked;

    /// <summary>Whether the document has an interactive form (AcroForm or XFA).</summary>
    public bool HasForm
    {
        get
        {
            lock (PdfiumLibrary.Sync)
            {
                ThrowIfDisposed();
                return PdfiumNative.FPDF_GetFormType(_document) != 0;
            }
        }
    }

    /// <summary>
    /// The document with every form field given an appearance by the form engine (many forms have
    /// values but none), as an incremental update; for flattening the form (Q66).
    /// </summary>
    public byte[] SaveWithFieldAppearances()
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            if (ViewForm() != 0)
            {
                int pages = PdfiumNative.FPDF_GetPageCount(_document);
                for (int i = 0; i < pages; i++)
                {
                    GetLoadedPage(i);
                }
            }

            using var output = new MemoryStream();
            PdfiumSaver.Save(_document, output, PdfiumNative.FPDF_INCREMENTAL);
            return output.ToArray();
        }
    }

    /// <summary>
    /// For printing a copy: merges each page's printable annotations and form fields into its content,
    /// so a printer, which is drawn on without the form, shows the fields' values. Call before any
    /// page of this document is shown or printed; the document is changed in memory only.
    /// </summary>
    public void FlattenForPrinting()
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            if (_loadedPages.Count > 0)
            {
                throw new InvalidOperationException("Flatten a document for printing before its pages are used.");
            }

            // Loading a page with the form engine gives every field an appearance (many forms have
            // values but none); flattening then draws those into the page.
            nint form = ViewForm();
            int pages = PdfiumNative.FPDF_GetPageCount(_document);
            for (int pass = form != 0 ? 0 : 1; pass < 2; pass++)
            {
                for (int i = 0; i < pages; i++)
                {
                    nint page = PdfiumNative.FPDF_LoadPage(_document, i);
                    if (page == 0)
                    {
                        continue;
                    }

                    if (pass == 0)
                    {
                        PdfiumNative.FORM_OnAfterLoadPage(page, form);
                        PdfiumNative.FORM_OnBeforeClosePage(page, form);
                    }
                    else
                    {
                        PdfiumNative.FPDFPage_Flatten(page, PdfiumNative.FLAT_PRINT);
                    }

                    PdfiumNative.FPDF_ClosePage(page);
                }
            }
        }
    }

    // The form environment, made the first time it is asked for. Caller holds Sync.
    private nint ViewForm()
    {
        if (!_formChecked)
        {
            _formChecked = true;
            if (PdfiumNative.FPDF_GetFormType(_document) != 0)
            {
                _formInfo = NativeMemory.AllocZeroed(FormFillInfoSize);
                *(int*)_formInfo = 1;
                _form = PdfiumNative.FPDFDOC_InitFormFillEnvironment(_document, _formInfo);
            }
        }

        return _form;
    }

    // Caller holds Sync.
    private void ClosePage(nint page)
    {
        if (_form != 0)
        {
            PdfiumNative.FORM_OnBeforeClosePage(page, _form);
        }

        PdfiumNative.FPDF_ClosePage(page);
    }

    // After every page is closed. Caller holds Sync.
    private void CloseForm()
    {
        if (_form != 0)
        {
            PdfiumNative.FPDFDOC_ExitFormFillEnvironment(_form);
            _form = 0;
        }

        if (_formInfo != null)
        {
            NativeMemory.Free(_formInfo);
            _formInfo = null;
        }
    }

    /// <summary>The document's form: its type, and every widget that is shown, page by page.</summary>
    public DocumentForm GetForm()
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            var type = (FormType)Math.Clamp(PdfiumNative.FPDF_GetFormType(_document), 0, 3);
            if (type == FormType.None)
            {
                return DocumentForm.None;
            }

            var fields = new List<FormField>();
            WithForm((form, pageAt) =>
            {
                int pages = PdfiumNative.FPDF_GetPageCount(_document);
                for (int pageIndex = 0; pageIndex < pages && fields.Count < FormField.MaxFields; pageIndex++)
                {
                    nint page = pageAt(pageIndex);
                    PageGeometry geometry = Geometry(page);
                    int count = PdfiumNative.FPDFPage_GetAnnotCount(page);
                    for (int i = 0; i < count && fields.Count < FormField.MaxFields; i++)
                    {
                        nint annotation = PdfiumNative.FPDFPage_GetAnnot(page, i);
                        if (annotation == 0)
                        {
                            continue;
                        }

                        try
                        {
                            if (ReadField(form, annotation, pageIndex, i, geometry) is FormField field)
                            {
                                fields.Add(field);
                            }
                        }
                        finally
                        {
                            PdfiumNative.FPDFPage_CloseAnnot(annotation);
                        }
                    }
                }
            });

            return new DocumentForm(type, fields);
        }
    }

    /// <summary>
    /// Fills in the form and returns the document as an incremental update, so the bytes before it,
    /// and any signature over them, stay as they were.
    /// </summary>
    /// <exception cref="FormFieldNotFillableException">A widget is not there, is read-only, or is not a kind filled here.</exception>
    public byte[] FillForm(IReadOnlyList<FormEdit> edits)
    {
        lock (PdfiumLibrary.Sync)
        {
            ThrowIfDisposed();
            WithForm((form, pageAt) =>
            {
                foreach (FormEdit edit in edits)
                {
                    nint page = pageAt(edit.Page);
                    nint annotation = edit.Annotation >= 0 && edit.Annotation < PdfiumNative.FPDFPage_GetAnnotCount(page) ? PdfiumNative.FPDFPage_GetAnnot(page, edit.Annotation) : 0;
                    if (annotation == 0)
                    {
                        throw new FormFieldNotFillableException($"Page {edit.Page + 1} has no annotation {edit.Annotation}.");
                    }

                    try
                    {
                        Fill(form, page, annotation, edit);
                    }
                    finally
                    {
                        PdfiumNative.FPDFPage_CloseAnnot(annotation);
                    }
                }
            });

            using var output = new MemoryStream();
            PdfiumSaver.Save(_document, output, PdfiumNative.FPDF_INCREMENTAL);
            return output.ToArray();
        }
    }

    private static void Fill(nint form, nint page, nint annotation, FormEdit edit)
    {
        var kind = (FormFieldKind)PdfiumNative.FPDFAnnot_GetFormFieldType(form, annotation);
        int flags = PdfiumNative.FPDFAnnot_GetFormFieldFlags(form, annotation);
        if (PdfiumNative.FPDFAnnot_GetSubtype(annotation) != PdfiumNative.FPDF_ANNOT_WIDGET || (flags & 1) != 0)
        {
            throw new FormFieldNotFillableException("The field is read-only or is not a form field.");
        }

        switch (kind)
        {
            case FormFieldKind.Text when edit.Text is string text:
                Focus(form, annotation);
                PdfiumNative.FORM_SelectAllText(form, page);
                fixed (char* value = text)
                {
                    PdfiumNative.FORM_ReplaceSelection(form, page, value);
                }

                PdfiumNative.FORM_ForceToKillFocus(form);
                break;
            case FormFieldKind.CheckBox or FormFieldKind.RadioButton when edit.Checked is bool wanted:
                // A click is how a reader changes it; PDFium then sets the field and its group.
                if ((PdfiumNative.FPDFAnnot_IsChecked(form, annotation) != 0) != wanted)
                {
                    if (kind == FormFieldKind.RadioButton && !wanted)
                    {
                        throw new FormFieldNotFillableException("A radio button is cleared by choosing another in its group.");
                    }

                    FS_RECTF rect;
                    if (PdfiumNative.FPDFAnnot_GetRect(annotation, &rect) == 0)
                    {
                        throw new FormFieldNotFillableException("The field has no place on the page.");
                    }

                    double x = (rect.Left + rect.Right) / 2, y = (rect.Top + rect.Bottom) / 2;
                    PdfiumNative.FORM_OnLButtonDown(form, page, 0, x, y);
                    PdfiumNative.FORM_OnLButtonUp(form, page, 0, x, y);
                    PdfiumNative.FORM_ForceToKillFocus(form);
                }

                break;
            case FormFieldKind.ComboBox or FormFieldKind.ListBox when edit.Selected is IReadOnlyList<int> selected:
                Focus(form, annotation);
                int options = PdfiumNative.FPDFAnnot_GetOptionCount(form, annotation);
                if (selected.Any(i => i < 0 || i >= options) || (kind == FormFieldKind.ComboBox && selected.Count != 1)
                    || (kind == FormFieldKind.ListBox && (flags & (1 << 21)) == 0 && selected.Count > 1))
                {
                    throw new FormFieldNotFillableException("The choice is not one of the field's options.");
                }

                if (kind == FormFieldKind.ListBox)
                {
                    for (int i = 0; i < options; i++)
                    {
                        if (!selected.Contains(i) && PdfiumNative.FPDFAnnot_IsOptionSelected(form, annotation, i) != 0)
                        {
                            PdfiumNative.FORM_SetIndexSelected(form, page, i, 0);
                        }
                    }
                }

                foreach (int i in selected)
                {
                    PdfiumNative.FORM_SetIndexSelected(form, page, i, 1);
                }

                PdfiumNative.FORM_ForceToKillFocus(form);
                break;
            default:
                throw new FormFieldNotFillableException($"A {kind} field is not filled here.");
        }
    }

    private static void Focus(nint form, nint annotation)
    {
        if (PdfiumNative.FORM_SetFocusedAnnot(form, annotation) == 0)
        {
            throw new FormFieldNotFillableException("The field could not be chosen.");
        }
    }

    private static FormField? ReadField(nint form, nint annotation, int pageIndex, int index, PageGeometry geometry)
    {
        if (PdfiumNative.FPDFAnnot_GetSubtype(annotation) != PdfiumNative.FPDF_ANNOT_WIDGET
            || (PdfiumNative.FPDFAnnot_GetFlags(annotation) & (PdfiumNative.FPDF_ANNOT_FLAG_HIDDEN | PdfiumNative.FPDF_ANNOT_FLAG_NOVIEW)) != 0)
        {
            return null;
        }

        FS_RECTF rect;
        if (PdfiumNative.FPDFAnnot_GetRect(annotation, &rect) == 0)
        {
            return null;
        }

        var kind = (FormFieldKind)Math.Clamp(PdfiumNative.FPDFAnnot_GetFormFieldType(form, annotation), 0, 7);
        string name = FormText((b, n) => PdfiumNative.FPDFAnnot_GetFormFieldName(form, annotation, b, n));
        string label = FormText((b, n) => PdfiumNative.FPDFAnnot_GetFormFieldAlternateName(form, annotation, b, n));
        var options = new List<string>();
        var selected = new List<int>();
        if (kind is FormFieldKind.ComboBox or FormFieldKind.ListBox)
        {
            int count = Math.Min(PdfiumNative.FPDFAnnot_GetOptionCount(form, annotation), FormField.MaxOptions);
            for (int i = 0; i < count; i++)
            {
                options.Add(FormText((b, n) => PdfiumNative.FPDFAnnot_GetOptionLabel(form, annotation, i, b, n)));
                if (PdfiumNative.FPDFAnnot_IsOptionSelected(form, annotation, i) != 0)
                {
                    selected.Add(i);
                }
            }
        }

        bool checkable = kind is FormFieldKind.CheckBox or FormFieldKind.RadioButton;
        bool scripted = new[] { PdfiumNative.FPDF_ANNOT_AACTION_KEY_STROKE, PdfiumNative.FPDF_ANNOT_AACTION_FORMAT, PdfiumNative.FPDF_ANNOT_AACTION_VALIDATE, PdfiumNative.FPDF_ANNOT_AACTION_CALCULATE }
            .Any(e => FormText((b, n) => PdfiumNative.FPDFAnnot_GetFormAdditionalActionJavaScript(form, annotation, e, b, n)).Length > 0);
        return new FormField(
            pageIndex,
            index,
            name,
            label.Length > 0 ? label : name,
            kind,
            geometry.ToDisplay(Math.Min(rect.Left, rect.Right), Math.Min(rect.Bottom, rect.Top), Math.Max(rect.Left, rect.Right), Math.Max(rect.Bottom, rect.Top)),
            FormText((b, n) => PdfiumNative.FPDFAnnot_GetFormFieldValue(form, annotation, b, n)),
            checkable && PdfiumNative.FPDFAnnot_IsChecked(form, annotation) != 0,
            checkable ? FormText((b, n) => PdfiumNative.FPDFAnnot_GetFormFieldExportValue(form, annotation, b, n)) : string.Empty,
            options,
            selected,
            PdfiumNative.FPDFAnnot_GetFormFieldFlags(form, annotation),
            scripted);
    }

    private delegate CULong FormString(char* buffer, CULong length);

    // A UTF-16 string from one of PDFium's two-call string functions, cut to FormField.MaxText.
    private static string FormText(FormString read)
    {
        ulong bytes = read(null, new CULong(0)).Value;
        if (bytes <= 2 || bytes > int.MaxValue)
        {
            return string.Empty;
        }

        var buffer = new char[(int)(bytes / 2)];
        fixed (char* chars = buffer)
        {
            read(chars, new CULong((nuint)bytes));
        }

        int length = Array.IndexOf(buffer, '\0');
        string text = new(buffer, 0, length < 0 ? buffer.Length : length);
        return text.Length > FormField.MaxText ? text[..FormField.MaxText] : text;
    }

    // Runs work with the document's form environment and its loaded pages. Caller holds Sync.
    private void WithForm(Action<nint, Func<int, nint>> work)
    {
        nint form = ViewForm();
        if (form == 0)
        {
            throw new FormFieldNotFillableException("The document has no form.");
        }

        work(form, GetLoadedPage);
    }
}
