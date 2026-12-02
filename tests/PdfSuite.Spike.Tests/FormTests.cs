using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Qpdf;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Filling in forms (PRD §4.12; decisions for review, Q59).</summary>
public sealed class FormTests
{
    [Fact]
    public void TheFormsFields_AreListedWithTheirValues()
    {
        DocumentForm form = Read(FormPdf());

        Assert.Equal(FormType.AcroForm, form.Type);
        FormField name = form.Fields.Single(f => f.Name == "name");
        Assert.Equal(("Full name", FormFieldKind.Text, "Jane"), (name.Label, name.Kind, name.Value));
        Assert.Equal(new PageRect(150, 42, 400, 62), name.Bounds);
        FormField agree = form.Fields.Single(f => f.Name == "agree");
        Assert.Equal((FormFieldKind.CheckBox, false, "Yes"), (agree.Kind, agree.Checked, agree.ExportValue));
        Assert.Equal(["Small", "Large"], form.Fields.Where(f => f.Name == "size").Select(f => f.ExportValue));
        FormField country = form.Fields.Single(f => f.Name == "country");
        Assert.Equal((FormFieldKind.ComboBox, "Kenya"), (country.Kind, country.Value));
        Assert.Equal(["Ghana", "Kenya", "Nigeria"], country.Options);
        Assert.Equal([1], country.Selected);
        FormField topics = form.Fields.Single(f => f.Name == "topics");
        Assert.True(topics.MultiSelect);
        Assert.True(form.Fields.Single(f => f.Name == "id").ReadOnly);
        Assert.DoesNotContain(form.Fields, f => f.Name == "secret");
        Assert.True(form.Fields.Single(f => f.Name == "total").HasScripts);
        Assert.True(form.HasScripts);
    }

    [Fact]
    public void FillingIn_ChangesEachKindOfField_AsAnIncrementalUpdate_ThatDrawsTheNewText()
    {
        byte[] pdf = FormPdf();
        DocumentForm before = Read(pdf);
        int Widget(string name, string? export = null) => before.Fields.Single(f => f.Name == name && (export is null || f.ExportValue == export)).Annotation;

        byte[] filled = Fill(pdf,
        [
            new FormEdit(0, Widget("name"), Text: "Ada Lovelace"),
            new FormEdit(0, Widget("agree"), Checked: true),
            new FormEdit(0, Widget("size", "Large"), Checked: true),
            new FormEdit(0, Widget("country"), Selected: [2]),
            new FormEdit(0, Widget("topics"), Selected: [0, 2]),
        ]);

        Assert.True(filled.AsSpan().StartsWith(pdf), "The filled document is not an incremental update.");
        DocumentForm after = Read(filled);
        Assert.Equal("Ada Lovelace", after.Fields.Single(f => f.Name == "name").Value);
        Assert.True(after.Fields.Single(f => f.Name == "agree").Checked);
        Assert.Equal([false, true], after.Fields.Where(f => f.Name == "size").Select(f => f.Checked));
        Assert.Equal("Nigeria", after.Fields.Single(f => f.Name == "country").Value);
        Assert.Equal([0, 2], after.Fields.Single(f => f.Name == "topics").Selected);

        // The field shows its new text: there is ink inside it, drawn from the new appearance.
        using var document = (PdfiumDocument)new PdfiumEngine().Open(filled);
        Assert.True(InkIn(document, new PageRect(150, 42, 400, 62)) > 40);
        Assert.Contains("Ada Lovelace", System.Text.Encoding.Latin1.GetString(QpdfStructure.Rewrite(filled, inspectable: true)));
    }

    [Fact]
    public void ReadOnlyFields_AndButtonsThatAreNotFields_AreRefused()
    {
        byte[] pdf = FormPdf();
        DocumentForm form = Read(pdf);

        Assert.Throws<FormFieldNotFillableException>(() => Fill(pdf, [new FormEdit(0, form.Fields.Single(f => f.Name == "id").Annotation, Text: "B-1")]));
        int large = form.Fields.Single(f => f.ExportValue == "Large").Annotation;
        byte[] chosen = Fill(pdf, [new FormEdit(0, large, Checked: true)]);
        Assert.Throws<FormFieldNotFillableException>(() => Fill(chosen, [new FormEdit(0, large, Checked: false)]));
        Assert.Throws<FormFieldNotFillableException>(() => Fill(pdf, [new FormEdit(0, 99, Text: "x")]));
        Assert.Throws<FormFieldNotFillableException>(() => Fill(pdf, [new FormEdit(0, form.Fields.Single(f => f.Name == "country").Annotation, Selected: [7])]));
    }

    [Fact]
    public void FlatteningTheForm_DrawsTheValuesIntoThePages_AndRemovesTheFields()
    {
        // Q66: the form engine first gives every field an appearance ("Jane" had none), then qpdf draws them in.
        byte[] drawn;
        using (var document = (PdfiumDocument)new PdfiumEngine().Open(FormPdf()))
        {
            drawn = document.SaveWithFieldAppearances();
        }

        FlattenResult result = QpdfFlatten.FlattenFormFields(new PageSource(drawn));

        Assert.True(result.Flattened >= 6, $"Only {result.Flattened} fields were flattened.");
        Assert.Equal(FormType.None, Read(result.Pdf).Type);
        using IPdfDocument flat = new PdfiumEngine().Open(result.Pdf);
        string text = flat.GetPageText(0);
        Assert.Contains("Jane", text);
        Assert.Contains("Kenya", text);
        Assert.DoesNotContain("hidden", text);
        string content = System.Text.Encoding.Latin1.GetString(QpdfStructure.Rewrite(result.Pdf, inspectable: true));
        Assert.DoesNotContain("/Subtype /Widget", content);
    }

    [Fact]
    public void ADocumentWithoutAForm_HasNone()
    {
        Assert.Equal(FormType.None, Read(RawPdf.OnePage("BT /F1 12 Tf 72 700 Td (No form) Tj ET")).Type);
    }

    [Fact]
    public async Task ThroughTheWorker_TheFormIsReadAndFilled()
    {
        Func<WorkerClient> start = () => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));
        using DocumentSession session = await DocumentSession.OpenAsync(start, FormPdf(), null, TestContext.Current.CancellationToken);
        DocumentForm form = await session.GetFormAsync(TestContext.Current.CancellationToken);
        Assert.Equal(8, form.Fields.Count);

        int name = form.Fields.Single(f => f.Name == "name").Annotation;
        byte[] filled = await session.FillFormAsync([new FormEdit(0, name, Text: "Grace")], TestContext.Current.CancellationToken);
        Assert.Equal("Grace", Read(filled).Fields.Single(f => f.Name == "name").Value);

        int id = form.Fields.Single(f => f.Name == "id").Annotation;
        await Assert.ThrowsAsync<FormFieldNotFillableException>(() => session.FillFormAsync([new FormEdit(0, id, Text: "B-1")], TestContext.Current.CancellationToken));
    }

    private static DocumentForm Read(byte[] pdf)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        return document.GetForm();
    }

    private static byte[] Fill(byte[] pdf, IReadOnlyList<FormEdit> edits)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        return document.FillForm(edits);
    }

    // Dark pixels inside an area of page 1, at 2 pixels per point.
    private static int InkIn(PdfiumDocument document, PageRect area)
    {
        var region = new PixelRegion((int)(area.Left * 2), (int)(area.Top * 2), (int)((area.Right - area.Left) * 2), (int)((area.Bottom - area.Top) * 2));
        byte[] bgra = new byte[region.Width * region.Height * 4];
        document.RenderRegion(0, 2, region, bgra);
        int ink = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            ink += bgra[i] < 100 && bgra[i + 1] < 100 && bgra[i + 2] < 100 ? 1 : 0;
        }

        return ink;
    }

    // One Letter page: a text field with a tooltip, a check box, a radio group of two, a combo box, a
    // multiple-choice list, a read-only field, a hidden field and a field with a calculation script.
    internal static byte[] FormPdf()
    {
        const string on = "<< /Type /XObject /Subtype /Form /BBox [0 0 15 15] /Length 15 >>\nstream\n0 0 m 15 15 l S\nendstream";
        const string off = "<< /Type /XObject /Subtype /Form /BBox [0 0 15 15] /Length 0 >>\nstream\n\nendstream";
        const string widget = "/Type /Annot /Subtype /Widget /F 4 /P 3 0 R";
        return RawPdf.Build(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R 6 0 R 7 0 R 10 0 R 11 0 R 12 0 R 13 0 R 14 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 15 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 15 0 R >> >> /Contents 4 0 R /Annots [5 0 R 6 0 R 8 0 R 9 0 R 10 0 R 11 0 R 12 0 R 13 0 R 14 0 R] >>",
            RawPdf.Stream("BT /F1 12 Tf 72 735 Td (Name) Tj 0 -30 Td (I agree) Tj 0 -30 Td (Size) Tj ET"),
            $"<< {widget} /FT /Tx /T (name) /TU (Full name) /Rect [150 730 400 750] /DA (/Helv 12 Tf 0 g) /V (Jane) >>",
            $"<< {widget} /FT /Btn /T (agree) /TU (I agree) /Rect [150 700 165 715] /V /Off /AS /Off /AP << /N << /Yes 16 0 R /Off 17 0 R >> >> >>",
            "<< /FT /Btn /Ff 49152 /T (size) /Kids [8 0 R 9 0 R] /V /Off >>",
            $"<< {widget} /Parent 7 0 R /Rect [150 670 165 685] /AS /Off /AP << /N << /Small 16 0 R /Off 17 0 R >> >> >>",
            $"<< {widget} /Parent 7 0 R /Rect [200 670 215 685] /AS /Off /AP << /N << /Large 16 0 R /Off 17 0 R >> >> >>",
            $"<< {widget} /FT /Ch /Ff 131072 /T (country) /Opt [(Ghana) (Kenya) (Nigeria)] /V (Kenya) /Rect [150 640 300 655] /DA (/Helv 10 Tf 0 g) >>",
            $"<< {widget} /FT /Ch /Ff 2097152 /T (topics) /Opt [(Art) (Math) (Music)] /Rect [150 580 300 630] /DA (/Helv 10 Tf 0 g) >>",
            $"<< {widget} /FT /Tx /Ff 1 /T (id) /V (A-17) /Rect [150 550 300 565] /DA (/Helv 10 Tf 0 g) >>",
            "<< /Type /Annot /Subtype /Widget /F 6 /P 3 0 R /FT /Tx /T (secret) /V (hidden) /Rect [150 520 300 535] /DA (/Helv 10 Tf 0 g) >>",
            $"<< {widget} /FT /Tx /T (total) /Rect [150 490 300 505] /DA (/Helv 10 Tf 0 g) /AA << /C << /S /JavaScript /JS (event.value = 1;) >> >> >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            on,
            off,
        ]);
    }
}
