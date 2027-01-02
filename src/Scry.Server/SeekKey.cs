/// <summary>
/// One key of the order a page is read in: the member, the direction, and where its nulls sort.
/// </summary>
/// <param name="Key">The member the rows are ordered by.</param>
/// <param name="Descending">Whether the query orders by it descending.</param>
/// <param name="Nulls">
/// Where the order puts null, and so whether there can be one: null for a key that is never null,
/// whose comparisons need say nothing about it.
/// </param>
readonly record struct SeekKey(Node Key, bool Descending, ScryNullOrder? Nulls = null);
