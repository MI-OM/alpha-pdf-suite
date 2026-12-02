using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// A bar under the tabs saying what a document holds that this app never runs or opens (decisions
/// for review, Q36; copy rules §5j), with Details… and Dismiss. Screen readers announce it when it
/// appears. It informs; it never asks the reader to allow anything, as nothing can be allowed.
/// </summary>
internal sealed class ActiveContentNotice : Border
{
    private readonly TextBlock _summary;
    private readonly Button _attachments;
    private readonly Button _signatures;
    private ActiveContent? _content;

    public ActiveContentNotice()
    {
        IsVisible = false;
        this.UseBrush(BackgroundProperty, Appearance.NoticeBackground);
        this.UseBrush(BorderBrushProperty, Appearance.NoticeBorder);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Margin = new Thickness(8, 6, 8, 2);
        Padding = new Thickness(12, 6);
        _summary = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _summary.UseBrush(TextBlock.ForegroundProperty, Appearance.Text);
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);

        var details = new Button { Content = "Details…", Margin = new Thickness(12, 0, 0, 0) };
        details.Click += async (_, _) =>
        {
            if (_content is ActiveContent content && TopLevel.GetTopLevel(this) is Window owner)
            {
                await ChoiceDialog.AskAsync(owner, "Content that does not run here", DetailsOf(content), ["Close"], defaultIndex: 0, cancelIndex: 0);
            }
        };
        _attachments = new Button { Content = "Attachments…", Margin = new Thickness(8, 0, 0, 0) };
        _attachments.Click += (_, _) => AttachmentsRequested?.Invoke();
        _signatures = new Button { Content = "Signatures…", Margin = new Thickness(8, 0, 0, 0) };
        _signatures.Click += (_, _) => SignaturesRequested?.Invoke();
        var dismiss = new Button { Content = "Dismiss", Margin = new Thickness(8, 0, 0, 0) };
        AutomationProperties.SetName(dismiss, "Dismiss this notice");
        dismiss.Click += (_, _) =>
        {
            IsVisible = false;
            Dismissed?.Invoke();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(details);
        buttons.Children.Add(_attachments);
        buttons.Children.Add(_signatures);
        buttons.Children.Add(dismiss);
        PathIcon icon = Ui.Icon(FluentIcons.Info);
        icon.Margin = new Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.UseBrush(PathIcon.ForegroundProperty, Appearance.Text);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(icon);
        row.Children.Add(buttons);
        row.Children.Add(_summary);
        Child = row;
    }

    /// <summary>Raised when the reader dismisses the notice; the window remembers it for the document.</summary>
    public event Action? Dismissed;

    /// <summary>Raised to list the document's attached files, so one can be saved (Q37).</summary>
    public event Action? AttachmentsRequested;

    /// <summary>Raised to show the document's signatures (Q42).</summary>
    public event Action? SignaturesRequested;

    /// <summary>
    /// Shows what was found and whether the document is signed, or hides the bar when there is nothing
    /// to say, or it was dismissed.
    /// </summary>
    public void Show(ActiveContent? content, bool dismissed, int signatures)
    {
        _content = content;
        bool active = content is { Any: true };
        bool show = (active || signatures > 0) && !dismissed;
        string signed = signatures switch
        {
            0 => string.Empty,
            1 => "This document is signed; Signatures… shows whether it has changed since.",
            _ => $"This document has {signatures} signatures; Signatures… shows whether it has changed since.",
        };
        _summary.Text = !show ? string.Empty : string.Join(" ", new[] { active ? SummaryOf(content!) : string.Empty, signed }.Where(t => t.Length > 0));
        _attachments.IsVisible = content is { AttachedFiles: > 0 };
        _signatures.IsVisible = signatures > 0;
        IsVisible = show;
    }

    /// <summary>"This document has scripts and 2 attached files. For your safety, they do not run or open here."</summary>
    public static string SummaryOf(ActiveContent content)
    {
        var parts = new List<(string Text, bool Plural)>();
        if (content.Scripts)
        {
            parts.Add(("scripts", true));
        }

        if (content.AttachedFiles > 0)
        {
            parts.Add(content.AttachedFiles == 1 ? ("an attached file", false) : ($"{content.AttachedFiles} attached files", true));
        }

        if (content.OpensOtherFiles)
        {
            parts.Add(("links to other files or programs", true));
        }

        if (content.SubmitsForms)
        {
            parts.Add(("forms that send data", true));
        }

        if (content.XfaForm)
        {
            parts.Add(("an XFA form", false));
        }

        if (content.Multimedia)
        {
            parts.Add(("sound, video or 3D content", false));
        }

        string list = parts.Count == 1 ? parts[0].Text : string.Join(", ", parts.Take(parts.Count - 1).Select(p => p.Text)) + " and " + parts[^1].Text;
        string they = parts.Count > 1 || parts[0].Plural ? "they do" : "it does";
        return $"This document has {list}. For your safety, {they} not run or open here.";
    }

    /// <summary>A sentence for each kind found, saying what it means for the reader.</summary>
    public static string DetailsOf(ActiveContent content)
    {
        var lines = new List<string>();
        if (content.Scripts)
        {
            lines.Add("• Scripts do not run, so some buttons or form calculations may not work.");
        }

        if (content.AttachedFiles > 0)
        {
            lines.Add(content.AttachedFiles == 1
                ? "• Its attached file is not opened. You can save it with Attachments…."
                : $"• Its {content.AttachedFiles} attached files are not opened. You can save them with Attachments….");
        }

        if (content.OpensOtherFiles)
        {
            lines.Add("• Links and actions that would open other files or programs are not followed.");
        }

        if (content.SubmitsForms)
        {
            lines.Add("• Its forms do not send anything to a website.");
        }

        if (content.XfaForm)
        {
            lines.Add("• Its XFA form cannot be shown here, so a page may only ask you to wait or to use another app.");
        }

        if (content.Multimedia)
        {
            lines.Add("• Sound, video and 3D content does not play.");
        }

        if (!content.Complete)
        {
            lines.Add("• The document is too large to look through entirely, so it may hold more.");
        }

        return string.Join("\n", lines);
    }
}
