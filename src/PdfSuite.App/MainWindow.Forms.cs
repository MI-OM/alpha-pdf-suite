using PdfSuite.Pdf.Abstractions;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Filling in forms (PRD §4.12; decisions for review, Q59; copy rules §5s).</summary>
internal sealed partial class MainWindow
{
    private const int FormTab = 5;
    private readonly FormPanel _formPanel = new();
    private DocumentSession? _formFor;
    private readonly HashSet<DocumentTab> _formAnnounced = [];

    /// <summary>
    /// Reads the form of the document shown, for the Form panel and the tint over fields on the page.
    /// The first time a tab's document turns out to have a form, the status bar says so.
    /// </summary>
    private async Task LoadFormAsync(DocumentSession? session)
    {
        _formFor = session;
        if (session is null)
        {
            _formPanel.Show(null);
            _view.SetFormFields([]);
            return;
        }

        DocumentForm form;
        try
        {
            form = await session.GetFormAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            form = DocumentForm.None;
        }

        if (_formFor != session || session != _view.Session)
        {
            return;
        }

        _formPanel.Show(form);
        _view.SetFormFields(form.Fields);
        if (form.Fields.Any(f => f.Fillable) && _activeTab is DocumentTab tab && _formAnnounced.Add(tab))
        {
            ShowBriefly("This document has a form. Click a field, or open the Form panel, to fill it in.");
        }
    }

    /// <summary>Fills in one field, as a new version with Undo.</summary>
    private Task FillFieldAsync(FormEdit edit, string label) =>
        ApplyVersionAsync(
            session => session.FillFormAsync([edit]),
            string.Empty,
            $"We couldn't fill in “{label}”.",
            ex => ex switch
            {
                DocumentChangeNotAllowedException => "This document's permissions do not allow filling in its form.",
                FormFieldNotFillableException => $"“{label}” can't be filled in here.",
                _ => null,
            },
            describe: () => $"Filled in “{label}”. {Shortcuts.Label("Z")} undoes it.");

    /// <summary>A click on a field on the page: a check box or radio button changes; any other field is chosen in the Form panel.</summary>
    private void OnFieldActivated(FormField field)
    {
        switch (field.Kind)
        {
            case FormFieldKind.CheckBox:
                _ = FillFieldAsync(new FormEdit(field.Page, field.Annotation, Checked: !field.Checked), field.Label);
                break;
            case FormFieldKind.RadioButton when !field.Checked:
                _ = FillFieldAsync(new FormEdit(field.Page, field.Annotation, Checked: true), field.Label);
                break;
            case FormFieldKind.RadioButton:
                break;
            default:
                ShowPanel(FormTab);
                _formPanel.FocusField(field.Page, field.Annotation);
                break;
        }
    }

    /// <summary>
    /// Annotate, Flatten Form… and the Form panel's Flatten Form… (Q66): after asking, the fields'
    /// values become part of the pages, as a new version with Undo.
    /// </summary>
    private async Task FlattenFormAsync()
    {
        if (_view.Session is not DocumentSession session)
        {
            return;
        }

        await SettleAsync();
        DocumentForm form;
        try
        {
            form = await session.GetFormAsync();
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or InvalidDataException or OperationCanceledException)
        {
            ShowBriefly("We couldn't read this document's form.");
            return;
        }

        if (!form.Fields.Any(f => f.Kind != FormFieldKind.Signature))
        {
            ShowBriefly("There is no form to flatten.");
            return;
        }

        if (await ChoiceDialog.AskAsync(this, "Flatten form?",
                "The form's fields and what is in them become part of the pages. They can no longer be filled in or changed. Signature fields are not changed. Undo takes it back until you close the document.",
                ["Flatten", "Cancel"], defaultIndex: 1, cancelIndex: 1) != 0)
        {
            return;
        }

        int flattened = 0;
        await ApplyVersionAsync(
            async s =>
            {
                var result = await s.FlattenFormAsync();
                flattened = result.Flattened;
                return result.Pdf;
            },
            string.Empty,
            "We couldn't flatten this form.",
            ex => ex is DocumentChangeNotAllowedException ? "This document's permissions do not allow flattening its form." : null,
            describe: () => $"Flattened {Count(flattened, "form field", "form fields")} into the pages. {Shortcuts.Label("Z")} undoes it.");
    }

    /// <summary>Protect, Fill In Form…: shows the Form panel.</summary>
    private Task ShowFormAsync()
    {
        ShowPanel(FormTab);
        return Task.CompletedTask;
    }
}
