using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// The Signatures panel (decisions for review, Q42 and Q53; copy rules §5m): each signature, who it
/// names as the signer, when, why, and whether the document has changed since. Trust in the signer is
/// not evaluated, and the panel says so first.
/// </summary>
internal sealed class SignaturesPanel : DockPanel
{
    public const string TrustNotChecked =
        "Signatures are checked only for changes. Whether to trust who signed is not checked here: certificates are not checked against trusted authorities, and revocation and timestamps are not checked.";

    private readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 8) };
    private readonly Button _view;
    private ListBox _list;
    private Func<DocumentSignature, Task>? _viewSigned;

    public SignaturesPanel()
    {
        // The document as a signature signed it, when it has changed since (Q44).
        _view = new Button { IsEnabled = false, Margin = new Thickness(8, 0, 0, 8) }
            .WithIcon("View Signed Version", FluentIcons.DocumentPdf, "Open the document as it was when the chosen signature was made, in a new tab");
        _list = NewList([]);
        _view.Click += async (_, _) =>
        {
            if (_viewSigned is not null && _list.SelectedItem is DocumentSignature chosen)
            {
                await _viewSigned(chosen);
            }
        };

        SetDock(_intro, Dock.Top);
        SetDock(_view, Dock.Top);
        Children.Add(_intro);
        Children.Add(_view);
        Children.Add(_list);
        Show(null, null);
    }

    // A new list for each document: a list given new items kept drawing an old row over the new one
    // (Avalonia 12.1.4).
    private ListBox NewList(IReadOnlyList<DocumentSignature> signatures)
    {
        var list = new ListBox
        {
            ItemsSource = signatures,
            IsVisible = signatures.Count > 0,
            ItemTemplate = new FuncDataTemplate<DocumentSignature>((s, _) => Entry(s), supportsRecycling: false),
        };
        AutomationProperties.SetName(list, "Signatures");
        list.ContainerPrepared += (_, e) =>
        {
            if (e.Container.DataContext is DocumentSignature s)
            {
                AutomationProperties.SetName(e.Container, string.Join(" ", Lines(s)));
            }
        };
        list.SelectionChanged += (_, _) => _view.IsEnabled = _viewSigned is not null && list.SelectedItem is DocumentSignature { SignedLength: > 0, CoversWholeDocument: false };
        return list;
    }

    /// <summary>Shows a document's signatures, or null while there is no document or they are being read.</summary>
    public void Show(IReadOnlyList<DocumentSignature>? signatures, Func<DocumentSignature, Task>? viewSigned)
    {
        _viewSigned = viewSigned;
        _intro.Text = signatures switch
        {
            null => "Open a document to see its signatures.",
            { Count: 0 } => "This document has no signatures.",
            _ => TrustNotChecked,
        };
        Children.Remove(_list);
        _list = NewList(signatures ?? []);
        Children.Add(_list);
        _view.IsVisible = signatures is { Count: > 0 };
        _view.IsEnabled = false;
        if (signatures is { Count: > 0 })
        {
            _list.SelectedIndex = 0;
        }
    }

    /// <summary>"Broken: the signed part of the document has changed since it was signed."</summary>
    public static string Status(DocumentSignature s) => s.Integrity switch
    {
        SignatureIntegrity.Intact when s.CoversWholeDocument => "Intact: the document has not changed since it was signed.",
        SignatureIntegrity.Intact => "Intact, but the document was changed after this signature.",
        SignatureIntegrity.Altered => "Broken: the signed part of the document has changed since it was signed.",
        SignatureIntegrity.Invalid => "Broken: the signature does not match the document and its certificate.",
        _ => $"Not checked: {(s.Problem.Length > 0 ? s.Problem : "it could not be read")}.",
    };

    /// <summary>The signature's lines, in order: who, when, why, its state, its certificate.</summary>
    public static IEnumerable<string> Lines(DocumentSignature s)
    {
        yield return s.Signer.Length > 0 ? $"Signed by {s.Signer}." : $"Signature {s.Index + 1}, by a signer it does not name.";
        if (s.SignedAt is DateTimeOffset when)
        {
            yield return $"Signed {when.ToLocalTime():f}.";
        }

        if (s.Reason.Trim().Length > 0)
        {
            yield return $"Reason: {s.Reason.Trim()}.";
        }

        yield return Status(s);
        if (s.CertificateFrom is DateTimeOffset from && s.CertificateTo is DateTimeOffset to)
        {
            yield return $"Certificate issued by {(s.Issuer.Length > 0 ? s.Issuer : "an unnamed issuer")}, valid from {from.ToLocalTime():d} to {to.ToLocalTime():d}.";
        }

        if (s.HasTimestamp)
        {
            yield return "It has a timestamp, which is not checked.";
        }
    }

    private static Control Entry(DocumentSignature s)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 6), Spacing = 2 };
        bool first = true;
        foreach (string line in Lines(s))
        {
            panel.Children.Add(new TextBlock
            {
                Text = line,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = first ? FontWeight.SemiBold : FontWeight.Normal,
                FontSize = first ? 14 : 12,
            });
            first = false;
        }

        return panel;
    }
}
