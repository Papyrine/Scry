namespace Scry;

/// <summary>What a <see cref="ScryUsageShape"/> is the shape of.</summary>
public enum ScryUsageKind
{
    /// <summary>A query, live or not, by itself or in a batch.</summary>
    Query,

    /// <summary>A command.</summary>
    Command,

    /// <summary>An attachment fetched.</summary>
    Attachment
}
