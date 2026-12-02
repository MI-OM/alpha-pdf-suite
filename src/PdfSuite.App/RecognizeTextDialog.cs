using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace PdfSuite.App;

/// <summary>
/// Recognize Text (decisions for review, Q71; copy rules §5z3): what it does, how many pages it will
/// read, and in which language. Closes with the language's tag, or null.
/// </summary>
internal sealed class RecognizeTextDialog : Window
{
    private RecognizeTextDialog(int pages, int total, IReadOnlyList<(string Tag, string Name)> languages)
    {
        Title = "Recognize Text";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var language = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = languages.Select(l => l.Name).ToList() };
        AutomationProperties.SetName(language, "Language");
        language.SelectedIndex = Math.Max(0, Preferred(languages));

        var recognize = new Button { Content = "Recognize", IsDefault = true, Classes = { "accent" } };
        recognize.Click += (_, _) => Close(language.SelectedIndex >= 0 ? languages[language.SelectedIndex].Tag : null);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close(null);

        Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Recognize Text", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = "Finds the words in scanned pages, so you can search, select and copy them, and screen readers can read them. The pages look the same. fiypdf uses Windows' own text recognition: nothing leaves this computer.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock
                {
                    Text = pages == total
                        ? (pages == 1 ? "The page has no text, so it will be read." : $"All {pages} pages have no text, so they will be read.")
                        : $"{pages} of {total} pages have no text, so they will be read. Pages that already have text are left as they are.",
                    TextWrapping = TextWrapping.Wrap,
                },
                new TextBlock { Text = "Language of the text", Margin = new Thickness(0, 4, 0, 0) },
                language,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { recognize, cancel } },
            },
        };
    }

    public static Task<string?> AskAsync(Window owner, int pages, int total, IReadOnlyList<(string Tag, string Name)> languages) =>
        new RecognizeTextDialog(pages, total, languages).ShowDialog<string?>(owner);

    // The reader's own language if Windows can read it, else the same language in another region.
    private static int Preferred(IReadOnlyList<(string Tag, string Name)> languages)
    {
        CultureInfo culture = CultureInfo.CurrentUICulture;
        int exact = languages.ToList().FindIndex(l => string.Equals(l.Tag, culture.Name, StringComparison.OrdinalIgnoreCase));
        return exact >= 0 ? exact : languages.ToList().FindIndex(l => l.Tag.StartsWith(culture.TwoLetterISOLanguageName + "-", StringComparison.OrdinalIgnoreCase) || string.Equals(l.Tag, culture.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase));
    }
}
