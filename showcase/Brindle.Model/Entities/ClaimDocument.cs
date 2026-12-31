namespace Brindle.Model;

public enum DocumentKind
{
    Photo,
    Quote,
    Invoice,

    // begin-snippet: brindleRenamedValue
    /// <summary>An assessor's report. <c>Report</c> until the second contract, when other reports arrived.</summary>
    [PreviousNames("Report")]
    AssessorReport,
    // end-snippet

    Letter
}

/// <summary>A file on a claim: a photo of the damage, a repairer's quote, a letter sent.</summary>
[Queryable]
public class ClaimDocument
{
    public int Id { get; set; }

    public int ClaimId { get; set; }
    public Claim? Claim { get; set; }

    [StringLength(120)]
    public string FileName { get; set; } = "";

    public DocumentKind Kind { get; set; }

    [StringLength(80)]
    public string ContentType { get; set; } = "";

    public long Size { get; set; }
    public DateTimeOffset UploadedAt { get; set; }

    // begin-snippet: brindleDocumentModel
    /// <summary>
    /// The file itself. No query reads it: a row comes back with a handle, and the bytes are fetched
    /// by the row's key when somebody opens the file. The server says who may, and what the file is
    /// served as, since one column holds pictures and pages alike.
    /// </summary>
    [Attachment]
    public byte[]? Content { get; set; }

    /// <summary>
    /// A small preview of a photo, drawn in lists. Read with the row like any other member, and
    /// sent beside the JSON as the bytes it is.
    /// </summary>
    [BinaryTransfer]
    public byte[]? Thumbnail { get; set; }
    // end-snippet
}
