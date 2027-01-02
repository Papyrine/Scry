namespace Scry;

/// <summary>
/// Terminal: returns a bounded page of rows plus whether more exist. <see cref="Size"/> is the
/// requested page size; when null the server applies its <c>DefaultPageSize</c>. Either way the
/// effective size is capped by <c>MaxPageSize</c>. <see cref="Cursor"/> is an opaque resume token
/// from another page's response; when set the server seeks past it (keyset paging) instead of
/// starting from the beginning. Which way it seeks is the token's own: a page's <c>cursor</c> leads to
/// the page after it, and its <c>previous</c> to the page before. Clients must not parse or synthesize
/// a cursor.
/// </summary>
public sealed record PageOp(int? Size = null, string? Cursor = null) :
    QueryOp;