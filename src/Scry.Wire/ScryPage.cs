namespace Scry;

/// <summary>
/// A bounded page of query results: the rows for this page, whether a further page exists, and an
/// opaque cursor the next page resumes from. The cursor is null on the last page, for a page taken
/// with <c>Skip</c>, and for an ordering the server cannot seek on; such a page advances with
/// <c>Skip</c> and relies on <see cref="HasMore"/>.
/// </summary>
public sealed record ScryPage<T>(IReadOnlyList<T> Items, bool HasMore, string? Cursor = null);
