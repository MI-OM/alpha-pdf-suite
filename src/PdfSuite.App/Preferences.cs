using System.Text.Json;
using System.Text.Json.Nodes;
using PdfSuite.Pdf.Abstractions;

namespace PdfSuite.App;

/// <summary>The zoom a newly opened document starts at.</summary>
internal enum DefaultZoom
{
    ActualSize,
    FitWidth,
    FitPage,

    /// <summary>Fit the width, but no larger than actual size (Q54); the default.</summary>
    Automatic,
}

/// <summary>
/// The reader's preferences (Edit, Preferences; copy rules §14; decisions for review, Q31), in a
/// small JSON file beside the recent documents. Only settings that do something are kept, as the copy
/// rules require. A file that cannot be read gives the defaults, which change nothing.
/// </summary>
internal sealed class Preferences
{
    private readonly string _path;

    private Preferences(string path) => _path = path;

    /// <summary>The name written as the author of new comments; empty writes none (Q16).</summary>
    public string AuthorName { get; set; } = string.Empty;

    /// <summary>Whether Open Recent remembers the documents opened.</summary>
    public bool RememberRecent { get; set; } = true;

    public DefaultZoom DefaultZoom { get; set; } = DefaultZoom.Automatic;

    /// <summary>Light, dark, or as Windows is set (decisions for review, Q49).</summary>
    public AppTheme Theme { get; set; } = AppTheme.System;

    public static Preferences Load(string directory)
    {
        var preferences = new Preferences(Path.Combine(directory, "preferences.json"));
        try
        {
            if (JsonNode.Parse(File.ReadAllText(preferences._path)) is JsonObject json)
            {
                if (json["authorName"] is JsonValue author && author.TryGetValue(out string? name))
                {
                    preferences.AuthorName = Clean(name);
                }

                if (json["rememberRecent"] is JsonValue remember && remember.TryGetValue(out bool on))
                {
                    preferences.RememberRecent = on;
                }

                if (json["theme"] is JsonValue theme && theme.TryGetValue(out string? t) && Enum.TryParse(t, out AppTheme chosen) && Enum.IsDefined(chosen))
                {
                    preferences.Theme = chosen;
                }

                if (json["defaultZoom"] is JsonValue zoom && zoom.TryGetValue(out string? z) && Enum.TryParse(z, out DefaultZoom parsed) && Enum.IsDefined(parsed))
                {
                    preferences.DefaultZoom = parsed;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // No file, or one that cannot be read: the defaults.
        }

        return preferences;
    }

    /// <summary>Writes the preferences; false if they could not be saved, when they last only until the app closes.</summary>
    public bool Save()
    {
        var json = new JsonObject
        {
            ["authorName"] = AuthorName,
            ["rememberRecent"] = RememberRecent,
            ["defaultZoom"] = DefaultZoom.ToString(),
            ["theme"] = Theme.ToString(),
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A name as it is kept: trimmed, without control characters, at most <see cref="AddNote.MaxAuthorLength"/> characters.</summary>
    public static string Clean(string? name)
    {
        string kept = new string((name ?? string.Empty).Where(c => !char.IsControl(c)).ToArray()).Trim();
        return kept.Length <= AddNote.MaxAuthorLength ? kept : kept[..AddNote.MaxAuthorLength];
    }
}
