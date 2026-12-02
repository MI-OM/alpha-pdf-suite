using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>
/// Document, Signatures… (decisions for review, Q42; copy rules §5m): each signature, who it names as
/// the signer, when, why, and whether the document has changed since. Trust in the signer is not
/// evaluated, and the dialog says so first.
/// </summary>
internal sealed class SignaturesDialog : Window
{
    public const string TrustNotChecked =
        "Signatures are checked only for changes. Whether to trust who signed is not checked here: certificates are not checked against trusted authorities, and revocation and timestamps are not checked.";

    public SignaturesDialog(IReadOnlyList<DocumentSignature> signatures, Func<DocumentSignature, Task>? viewSigned = null)
    {
        Title = "Signatures";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(new TextBlock { Text = "Signatures", FontSize = 16, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new TextBlock
        {
            Text = signatures.Count == 0 ? "This document has no signatures." : TrustNotChecked,
            TextWrapping = TextWrapping.Wrap,
        });

        var list = new ListBox
        {
            ItemsSource = signatures,
            MaxHeight = 360,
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
        content.Children.Add(list);

        // The document as a signature signed it, when it has changed since (Q44).
        var view = new Button { Content = "View Signed Version", IsEnabled = false };
        Avalonia.Controls.ToolTip.SetTip(view, "Open the document as it was when the chosen signature was made, in a new tab");
        list.SelectionChanged += (_, _) => view.IsEnabled = viewSigned is not null && list.SelectedItem is DocumentSignature { SignedLength: > 0, CoversWholeDocument: false };
        view.Click += async (_, _) =>
        {
            if (viewSigned is not null && list.SelectedItem is DocumentSignature chosen)
            {
                Close();
                await viewSigned(chosen);
            }
        };
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        if (signatures.Count > 0)
        {
            buttons.Children.Add(view);
        }

        buttons.Children.Add(close);
        content.Children.Add(buttons);
        Content = content;
        Opened += (_, _) =>
        {
            if (signatures.Count > 0)
            {
                list.SelectedIndex = 0;
                list.Focus();
            }
            else
            {
                close.Focus();
            }
        };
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
