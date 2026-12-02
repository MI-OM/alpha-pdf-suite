using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.Spike.Tests;

/// <summary>
/// The first start of fiypdf moves the settings from the folder used before the rename
/// (docs/fiypdf-plan.md, "Keeping testers' settings"; decisions for review, Q46).
/// </summary>
public sealed class SettingsFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fiypdf-settings-").FullName;

    private string Old => Path.Combine(_root, "PDF Suite (spike)");

    private string New => Path.Combine(_root, "fiypdf");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void MovesBothFiles_AndRemovesTheEmptyOldFolder()
    {
        Directory.CreateDirectory(Old);
        File.WriteAllText(Path.Combine(Old, "preferences.json"), """{"theme":"dark"}""");
        File.WriteAllText(Path.Combine(Old, "recent-files.json"), """["C:\\a.pdf"]""");

        Assert.True(SettingsFolder.MoveFromOldFolder(Old, New));

        Assert.Equal("""{"theme":"dark"}""", File.ReadAllText(Path.Combine(New, "preferences.json")));
        Assert.Equal("""["C:\\a.pdf"]""", File.ReadAllText(Path.Combine(New, "recent-files.json")));
        Assert.False(Directory.Exists(Old));
    }

    [Fact]
    public void LeavesOtherFilesInTheOldFolder()
    {
        Directory.CreateDirectory(Old);
        File.WriteAllText(Path.Combine(Old, "recent-files.json"), "[]");
        File.WriteAllText(Path.Combine(Old, "notes.txt"), "mine");

        Assert.True(SettingsFolder.MoveFromOldFolder(Old, New));

        Assert.True(File.Exists(Path.Combine(New, "recent-files.json")));
        Assert.False(File.Exists(Path.Combine(New, "preferences.json")));
        Assert.Equal(["notes.txt"], Directory.GetFiles(Old).Select(Path.GetFileName));
    }

    [Fact]
    public void DoesNothing_WhenTheNewFolderExists()
    {
        Directory.CreateDirectory(Old);
        Directory.CreateDirectory(New);
        File.WriteAllText(Path.Combine(Old, "preferences.json"), "{}");

        Assert.False(SettingsFolder.MoveFromOldFolder(Old, New));

        Assert.True(File.Exists(Path.Combine(Old, "preferences.json")));
        Assert.Empty(Directory.GetFiles(New));
    }

    [Fact]
    public void DoesNothing_WithoutAnOldFolder()
    {
        Assert.False(SettingsFolder.MoveFromOldFolder(Old, New));

        Assert.False(Directory.Exists(New));
    }

    [Fact]
    public void KeepsTheOldFiles_WhenACopyFails()
    {
        // Windows refuses to open a file another handle holds with no sharing; Unix does not.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Needs Windows file sharing rules.");
        Directory.CreateDirectory(Old);
        File.WriteAllText(Path.Combine(Old, "preferences.json"), "{}");
        File.WriteAllText(Path.Combine(Old, "recent-files.json"), "[]");

        using (new FileStream(Path.Combine(Old, "recent-files.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(SettingsFolder.MoveFromOldFolder(Old, New));
        }

        Assert.False(Directory.Exists(New));
        Assert.True(File.Exists(Path.Combine(Old, "preferences.json")));
        Assert.True(File.Exists(Path.Combine(Old, "recent-files.json")));

        // The next start tries again, and succeeds.
        Assert.True(SettingsFolder.MoveFromOldFolder(Old, New));
        Assert.Equal(2, Directory.GetFiles(New).Length);
    }
}
