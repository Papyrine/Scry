namespace Brindle.Model;

public enum DocumentKind
{
    Photo,
    Quote,
    Invoice,
    Report,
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

    /// <summary>The file itself. Not a queryable member until the server registers who may fetch it.</summary>
    [QueryIgnore]
    public byte[]? Content { get; set; }

    /// <summary>A small preview, drawn in lists.</summary>
    [QueryIgnore]
    public byte[]? Thumbnail { get; set; }
}
