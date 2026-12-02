namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// The move of a person's settings from the folder the app used before it was named fiypdf
/// (docs/fiypdf-plan.md, "Keeping testers' settings"; decisions for review, Q46).
/// </summary>
public static class SettingsFolder
{
    /// <summary>The files the app keeps in its settings folder.</summary>
    public static IReadOnlyList<string> Files { get; } = ["preferences.json", "recent-files.json"];

    /// <summary>
    /// Moves the settings files from <paramref name="oldFolder"/> into <paramref name="newFolder"/>,
    /// when the new folder does not exist yet and the old one does. Every file is copied first; only
    /// then are the old files deleted, and the old folder too if nothing else is left in it. Returns
    /// true if the settings were moved. It never throws: if a copy fails, the new folder is removed
    /// again, the old files stay where they were, the app starts with its defaults, and the next
    /// start tries again.
    /// </summary>
    public static bool MoveFromOldFolder(string oldFolder, string newFolder)
    {
        if (Directory.Exists(newFolder) || !Directory.Exists(oldFolder))
        {
            return false;
        }

        var copied = new List<string>();
        try
        {
            Directory.CreateDirectory(newFolder);
            foreach (string name in Files)
            {
                string from = Path.Combine(oldFolder, name);
                if (File.Exists(from))
                {
                    File.Copy(from, Path.Combine(newFolder, name));
                    copied.Add(from);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryRun(() => Directory.Delete(newFolder, recursive: true));
            return false;
        }

        foreach (string from in copied)
        {
            TryRun(() => File.Delete(from));
        }

        TryRun(() =>
        {
            if (!Directory.EnumerateFileSystemEntries(oldFolder).Any())
            {
                Directory.Delete(oldFolder);
            }
        });
        return true;
    }

    private static void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left as it is: the settings are already in the new folder, or still in the old one.
        }
    }
}
