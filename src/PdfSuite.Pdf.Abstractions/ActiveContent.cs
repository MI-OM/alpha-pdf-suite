namespace PdfSuite.Pdf.Abstractions;

/// <summary>
/// What a document holds that this app never runs or opens (decisions for review, Q36): found by
/// looking through its structure, not by running anything.
/// - <paramref name="Scripts"/>: JavaScript, in actions or anywhere a script can be.
/// - <paramref name="AttachedFiles"/>: embedded files (file specifications with an /EF stream).
/// - <paramref name="OpensOtherFiles"/>: actions that launch programs or go to other files.
/// - <paramref name="SubmitsForms"/>: form actions that would send data to an address.
/// - <paramref name="XfaForm"/>: an XFA form, which this app cannot show.
/// - <paramref name="Multimedia"/>: sound, video, rich media or 3D.
/// - <paramref name="Complete"/>: false when the document was too large to look through entirely.
/// </summary>
public sealed record ActiveContent(bool Scripts, int AttachedFiles, bool OpensOtherFiles, bool SubmitsForms, bool XfaForm, bool Multimedia, bool Complete)
{
    /// <summary>The most objects looked at in one document.</summary>
    public const int MaxObjects = 2_000_000;

    public static ActiveContent None { get; } = new(false, 0, false, false, false, false, true);

    /// <summary>Whether there is anything to tell the reader about.</summary>
    public bool Any => Scripts || AttachedFiles > 0 || OpensOtherFiles || SubmitsForms || XfaForm || Multimedia;
}
