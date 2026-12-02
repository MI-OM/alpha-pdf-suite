using PdfSuite.FixtureGenerator;
using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Pdfium;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.Spike.Tests;

/// <summary>Prepare Form: adding and removing form fields (decisions for review, Q82).</summary>
public sealed class PrepareFormTests
{
    [Fact]
    public async Task EveryKindOfField_IsAdded_Listed_AndFilledIn()
    {
        byte[] pdf = Fixtures.SimpleText();
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Text, 0, new PageRect(400, 100, 560, 122), "Full name", []));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.CheckBox, 0, new PageRect(400, 140, 414, 154), "Agree", []));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Radio, 0, new PageRect(400, 170, 414, 184), "Size", [], "Small"));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Radio, 0, new PageRect(430, 170, 444, 184), "Size", [], "Large"));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Dropdown, 0, new PageRect(400, 200, 560, 222), "Country", ["Nigeria", "Ghana", "Kenya"]));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Signature, 1, new PageRect(400, 600, 560, 650), "Signature", []));

        DocumentForm form = await FormAsync(pdf);
        Assert.Equal(FormFieldKind.Text, form.Fields.Single(f => f.Name == "Full name").Kind);
        Assert.Equal(FormFieldKind.CheckBox, form.Fields.Single(f => f.Name == "Agree").Kind);
        Assert.Equal(2, form.Fields.Count(f => f.Name == "Size" && f.Kind == FormFieldKind.RadioButton));
        Assert.Equal(["Nigeria", "Ghana", "Kenya"], form.Fields.Single(f => f.Name == "Country").Options);
        FormField signature = form.Fields.Single(f => f.Name == "Signature");
        Assert.Equal((FormFieldKind.Signature, 1), (signature.Kind, signature.Page));

        // Drawn before they are filled in: the text field's grey border.
        Assert.True(IsInk(pdf, 0, 480, 100.5), "The text field's border should be drawn.");

        // Filled in with the app's own form engine.
        FormField name = form.Fields.Single(f => f.Name == "Full name"), agree = form.Fields.Single(f => f.Name == "Agree");
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        byte[] filled = await session.FillFormAsync([new FormEdit(name.Page, name.Annotation, Text: "Ada Lovelace"), new FormEdit(agree.Page, agree.Annotation, Checked: true)], Ct);
        DocumentForm after = await FormAsync(filled);
        Assert.Equal("Ada Lovelace", after.Fields.Single(f => f.Name == "Full name").Value);
        Assert.True(after.Fields.Single(f => f.Name == "Agree").Checked);
    }

    [Fact]
    public async Task ATakenName_IsRefused_AndAFieldIsRemoved()
    {
        byte[] pdf = await AddAsync(Fixtures.SimpleText(), new NewFormField(NewFieldKind.Text, 0, new PageRect(400, 100, 560, 122), "Email", []));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Radio, 0, new PageRect(400, 170, 414, 184), "Size", [], "Small"));
        pdf = await AddAsync(pdf, new NewFormField(NewFieldKind.Radio, 0, new PageRect(430, 170, 444, 184), "Size", [], "Large"));

        await Assert.ThrowsAsync<FieldNameTakenException>(() => AddAsync(pdf, new NewFormField(NewFieldKind.CheckBox, 0, new PageRect(400, 140, 414, 154), "Email", [])));

        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        byte[] removed = await session.RemoveFormFieldAsync("Size", Ct);
        DocumentForm form = await FormAsync(removed);
        Assert.Equal(["Email"], form.Fields.Select(f => f.Name));
        using var document = (PdfiumDocument)new PdfiumEngine().Open(removed);
        Assert.False(IsInk(removed, 0, 407, 177), "The removed radio button should no longer be drawn.");
    }

    [Fact]
    public async Task ANameWithAFullStop_IsRefused()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => AddAsync(Fixtures.SimpleText(), new NewFormField(NewFieldKind.Text, 0, new PageRect(400, 100, 560, 122), "a.b", [])));
        Assert.NotNull(NewFormField.NameProblem("a.b"));
        Assert.Null(NewFormField.NameProblem("Full name"));
    }

    private static async Task<byte[]> AddAsync(byte[] pdf, NewFormField field)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return await session.AddFormFieldAsync(field, Ct);
    }

    private static async Task<DocumentForm> FormAsync(byte[] pdf)
    {
        using DocumentSession session = await DocumentSession.OpenAsync(StartWorker, pdf, null, Ct);
        return await session.GetFormAsync(Ct);
    }

    private static bool IsInk(byte[] pdf, int page, double x, double y)
    {
        using var document = (PdfiumDocument)new PdfiumEngine().Open(pdf);
        byte[] bgra = new byte[4];
        document.RenderRegion(page, 1, new PixelRegion((int)x, (int)y, 1, 1), bgra);
        return bgra[0] < 230 || bgra[1] < 230 || bgra[2] < 230;
    }

    private static WorkerClient StartWorker() => WorkerClient.Start(new WorkerOptions(WorkerOptions.DefaultWorkerPath()));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
