using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PdfSuite.Pdf.Remote;

namespace PdfSuite.App;

/// <summary>Where the project lives on the web. One place, so a new name or home changes one line.</summary>
internal static class ProjectLinks
{
    public static Uri Home { get; } = new("https://github.com/MI-OM/alpha-pdf-suite");

    public static Uri Issues { get; } = new("https://github.com/MI-OM/alpha-pdf-suite/issues");

    public static Uri SecurityPolicy { get; } = new("https://github.com/MI-OM/alpha-pdf-suite/security/policy");
}

/// <summary>
/// About (docs/04-UI-COPY-AND-PRODUCT-RULES.md §15; Windows release plan, item 5): the version and
/// build, the licence, the engines' versions, and the way to the licences of everything bundled.
/// The licence files ship beside the app and open offline; the web links open only when chosen.
/// </summary>
internal sealed class AboutDialog : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    public AboutDialog(DocumentSession? session)
    {
        Title = "About";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        Assembly app = typeof(AboutDialog).Assembly;
        string version = app.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
        string build = app.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildCommit")?.Value is { Length: >= 7 } commit
            ? $"build {commit[..7]}"
            : "local build";

        var content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Alpha PDF Suite (working name)", FontSize = 18, FontWeight = FontWeight.SemiBold });
        content.Children.Add(Line($"Version {version}, {build}"));
        content.Children.Add(Line("A free, open-source application for working with PDF documents. It does not use the network or collect any data."));
        content.Children.Add(Line("Licensed under the Apache License 2.0. It includes PDFium, qpdf, Avalonia, SkiaSharp, HarfBuzz and .NET, each under its own licence."));

        var engines = Line($"PDFium (chromium/8111) · qpdf … · .NET {RuntimeInformation.FrameworkDescription.Replace(".NET ", string.Empty, StringComparison.Ordinal)} · Avalonia {typeof(Application).Assembly.GetName().Version?.ToString(3)}");
        content.Children.Add(engines);
        if (session is not null)
        {
            // qpdf's version comes from the worker, which loads it; without a document it is left out.
            _ = FillQpdfVersionAsync(session, engines);
        }
        else
        {
            engines.Text = engines.Text!.Replace("qpdf … · ", string.Empty, StringComparison.Ordinal);
        }

        var links = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        links.Children.Add(Link("Licence", () => OpenFileAsync("LICENSE.txt")));
        links.Children.Add(Link("Third-Party Licences", () => OpenFileAsync("THIRD-PARTY-NOTICES.txt")));
        links.Children.Add(Link("Source Code", () => OpenUriAsync(ProjectLinks.Home)));
        links.Children.Add(Link("Security Policy", () => OpenUriAsync(ProjectLinks.SecurityPolicy)));
        links.Children.Add(Link("Report a Bug", () => OpenUriAsync(ProjectLinks.Issues)));
        content.Children.Add(links);
        content.Children.Add(_status);

        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        close.Click += (_, _) => Close();
        content.Children.Add(close);
        Content = content;
        Opened += (_, _) => close.Focus();
    }

    private static TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

    private static Button Link(string text, Func<Task> action)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 6) };
        button.Click += async (_, _) => await action();
        return button;
    }

    private static async Task FillQpdfVersionAsync(DocumentSession session, TextBlock engines)
    {
        try
        {
            string qpdf = await session.GetQpdfVersionAsync();
            engines.Text = engines.Text!.Replace("qpdf …", $"qpdf {qpdf}", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is WorkerException or WorkerExitedException or ObjectDisposedException)
        {
            engines.Text = engines.Text!.Replace("qpdf … · ", string.Empty, StringComparison.Ordinal);
        }
    }

    // A licence file beside the app, opened with the reader's text viewer.
    private async Task OpenFileAsync(string name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, name);
        if (!File.Exists(path) || !await Launcher.LaunchFileInfoAsync(new FileInfo(path)))
        {
            _status.Text = $"We couldn't open {name}. It is in the app's folder: {AppContext.BaseDirectory}";
        }
    }

    private async Task OpenUriAsync(Uri link)
    {
        if (!await Launcher.LaunchUriAsync(link))
        {
            _status.Text = $"We couldn't open your web browser. The address is {link}";
        }
    }
}
