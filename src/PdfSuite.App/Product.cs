using Avalonia.Controls;

namespace PdfSuite.App;

/// <summary>The product's name and icon (docs/fiypdf-plan.md; decisions for review, Q46).</summary>
internal static class Product
{
    /// <summary>The name, always written in lowercase, even at the start of a sentence.</summary>
    public const string Name = "fiypdf";

    /// <summary>The folder the app used for its settings before it was named fiypdf.</summary>
    public const string OldSettingsFolderName = "PDF Suite (spike)";

    private static readonly Lazy<WindowIcon?> s_icon = new(LoadIcon);

    /// <summary>The mark from assets/brand, for the title bar and the taskbar, or null if it is missing.</summary>
    public static WindowIcon? Icon => s_icon.Value;

    private static WindowIcon? LoadIcon()
    {
        using Stream? resource = typeof(Product).Assembly.GetManifestResourceStream("fiypdf.ico");
        if (resource is null)
        {
            return null;
        }

        var copy = new MemoryStream();
        resource.CopyTo(copy);
        copy.Position = 0;
        return new WindowIcon(copy);
    }
}
