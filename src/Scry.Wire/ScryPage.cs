namespace Scry;

/// <summary>
/// A bounded page of query results: the rows for this page, whether a further page exists, and an
/// opaque cursor the next page resumes from. The cursor is null on the last page, for a page taken
/// with <c>Skip</c>, and for an ordering the server cannot seek on; such a page advances with
/// <c>Skip</c> and relies on <see cref="HasMore"/>.
/// </summary>
public sealed record ScryPage<T>(IReadOnlyList<T> Items, bool HasMore, string? Cursor = null)
{
    // Beside the constructor rather than in it, where it would change the signatures that code compiled
    // against the released record calls. Ordered, so that it is written after the members that were
    // there before it.

    /// <summary>
    /// An opaque cursor for the page before this one, passed back in the place <see cref="Cursor"/> is.
    /// That page's rows come in the order the query asked for, as every page's do. Null where there is
    /// no page before — the first page, and one reached by going back that turned out to be first — on
    /// a page that came back empty, and on one paged by offset. Null too from a server released before
    /// a page could be read backward.
    /// </summary>
    [JsonPropertyOrder(1)]
    public string? Previous { get; init; }
}
