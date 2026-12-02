using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>What the reader chose to sign with (Q67): the certificate, the reason, the place, and whether the signature shows on the page.</summary>
internal sealed record CertificateChoice(X509Certificate2 Certificate, string Reason, string Location, bool Shown);

/// <summary>
/// Sign with Certificate (decisions for review, Q67; copy rules §5y): the certificates in the
/// reader's personal store that can sign, or one from a .pfx or .p12 file with its password; a
/// reason and a place, both optional; and whether the signature shows on the page. It says what a
/// digital signature does, and what fiypdf does not do (a trusted time, revocation).
/// </summary>
internal sealed class CertificateSignDialog : Window
{
    private readonly ListBox _list = new() { MaxHeight = 180, SelectionMode = SelectionMode.Single };
    private readonly TextBox _reason = new() { PlaceholderText = "Optional, such as I approve this document" };
    private readonly TextBox _location = new() { PlaceholderText = "Optional, such as Lagos" };
    private readonly CheckBox _shown = new() { Content = "Show the signature on the page", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _sign = new() { Content = "Sign…", IsDefault = true, Classes = { "accent" }, IsEnabled = false };
    private readonly List<X509Certificate2> _certificates = [];
    private readonly TextBox _password = new() { PasswordChar = '●', Width = 260 };
    private readonly StackPanel _passwordRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false };
    private readonly TextBlock _passwordLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private string? _pendingFile;

    private CertificateSignDialog()
    {
        Title = "Sign with Certificate";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(_list, "Certificates");
        AutomationProperties.SetName(_reason, "Reason");
        AutomationProperties.SetName(_location, "Location");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var file = new Button { Content = "Use a Certificate File…", Margin = new Thickness(0, 6, 0, 0) };
        ToolTip.SetTip(file, "A .pfx or .p12 file holding a certificate and its private key");
        file.Click += async (_, _) => await AddFileAsync();
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);
        _sign.Click += (_, _) =>
        {
            if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _certificates.Count)
            {
                Close(new CertificateChoice(_certificates[_list.SelectedIndex], _reason.Text ?? string.Empty, _location.Text ?? string.Empty, _shown.IsChecked == true));
            }
        };
        _list.SelectionChanged += (_, _) => _sign.IsEnabled = _list.SelectedIndex >= 0;

        // A certificate file's password, asked for here, masked, and never kept.
        AutomationProperties.SetLabeledBy(_password, _passwordLabel);
        var open = new Button { Content = "Open" };
        open.Click += (_, _) => OpenFile();
        _passwordRow.Children.Add(_passwordLabel);
        _passwordRow.Children.Add(_password);
        _passwordRow.Children.Add(open);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Sign with Certificate", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "A digital signature shows who signed, with their certificate, and that the document has not changed since. fiypdf works offline, so it adds no trusted time and does not check whether the certificate has been revoked.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock { Text = "Certificate", Margin = new Thickness(0, 8, 0, 0) },
                _list,
                file,
                _passwordRow,
                new TextBlock { Text = "Reason", Margin = new Thickness(0, 8, 0, 0) },
                _reason,
                new TextBlock { Text = "Location" },
                _location,
                _shown,
                _status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { _sign, cancel } },
            },
        };
    }

    public static async Task<CertificateChoice?> AskAsync(Window owner)
    {
        var dialog = new CertificateSignDialog();
        dialog.LoadStore();

        // Test switch, as FIYPDF_SETTINGS_DIR: "path|password" of a certificate file to offer, so
        // checks can sign without the file picker or a certificate in this device's store.
        if (Environment.GetEnvironmentVariable("FIYPDF_TEST_CERTIFICATE") is { Length: > 0 } test && test.Split('|', 2) is [string path, string password])
        {
            dialog.UseFile(path, password);
        }

        return await dialog.ShowDialog<CertificateChoice?>(owner);
    }

    /// <summary>"Ada Lovelace, issued by Example CA, valid until 1 Dec 2027"</summary>
    public static string Describe(X509Certificate2 certificate)
    {
        string name = certificate.GetNameInfo(X509NameType.SimpleName, false);
        string issuer = certificate.GetNameInfo(X509NameType.SimpleName, true);
        string until = certificate.NotAfter.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
        string state = DateTime.Now > certificate.NotAfter ? " (expired)" : DateTime.Now < certificate.NotBefore ? " (not yet valid)" : string.Empty;
        return name == issuer ? $"{name}, self-signed, valid until {until}{state}" : $"{name}, issued by {issuer}, valid until {until}{state}";
    }

    // The personal store's certificates that can sign documents.
    private void LoadStore()
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            foreach (X509Certificate2 certificate in store.Certificates)
            {
                if (CmsSignature.CanSign(certificate) && SignsDocuments(certificate) && DateTime.Now >= certificate.NotBefore && DateTime.Now <= certificate.NotAfter)
                {
                    Add(certificate);
                }
            }
        }
        catch (CryptographicException)
        {
            // No personal store: only files can be used.
        }

        _status.Text = _certificates.Count == 0
            ? "No certificate on this device can sign. Use a certificate file, or ask your organisation or a certification authority for one."
            : string.Empty;
    }

    // Uses that make a certificate one for signing documents: document signing (Microsoft), Adobe's
    // authentic documents, email protection, or any use.
    private static readonly string[] SigningUses = ["1.3.6.1.4.1.311.10.3.12", "1.2.840.113583.1.1.5", "1.3.6.1.5.5.7.3.4", "2.5.29.37.0"];

    // Key usage, when the certificate says, must allow signing (digital signature or non-repudiation);
    // and its intended uses, when it lists them, must include signing documents, which leaves out
    // certificates for web servers and devices.
    private static bool SignsDocuments(X509Certificate2 certificate)
    {
        bool keyUsage = certificate.Extensions.OfType<X509KeyUsageExtension>().FirstOrDefault() is not { } usage
            || (usage.KeyUsages & (X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation)) != 0;
        bool intended = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault() is not { } uses
            || uses.EnhancedKeyUsages.Cast<Oid>().Any(o => SigningUses.Contains(o.Value));
        return keyUsage && intended;
    }

    private void Add(X509Certificate2 certificate)
    {
        _certificates.Add(certificate);
        var item = new ListBoxItem { Content = Describe(certificate) };
        AutomationProperties.SetName(item, Describe(certificate));
        _list.Items.Add(item);
    }

    private async Task AddFileAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Use a certificate file",
            FileTypeFilter = [new FilePickerFileType("Certificate files") { Patterns = ["*.pfx", "*.p12"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not string path)
        {
            return;
        }

        _pendingFile = path;
        _passwordLabel.Text = $"Password for {Path.GetFileName(path)}";
        _password.Text = string.Empty;
        _passwordRow.IsVisible = true;
        _password.Focus();
    }

    private void OpenFile()
    {
        if (_pendingFile is not string path)
        {
            return;
        }

        try
        {
            X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12FromFile(path, _password.Text ?? string.Empty, X509KeyStorageFlags.EphemeralKeySet);
            if (!CmsSignature.CanSign(certificate))
            {
                _status.Text = "That certificate has no private key fiypdf can sign with.";
                return;
            }

            Add(certificate);
            _list.SelectedIndex = _certificates.Count - 1;
            _status.Text = $"Added {Describe(certificate)}.";
            _passwordRow.IsVisible = false;
            _pendingFile = null;
        }
        catch (CryptographicException)
        {
            _status.Text = "We couldn't open that certificate file. Check the password.";
        }
        finally
        {
            _password.Text = string.Empty;
        }
    }

    /// <summary>For tests: a certificate file and its password, as if chosen with Use a Certificate File….</summary>
    internal void UseFile(string path, string password)
    {
        _pendingFile = path;
        _password.Text = password;
        OpenFile();
    }
}
