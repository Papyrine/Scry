namespace Brindle.Client;

/// <summary>A part of the country claims are handled from.</summary>
public sealed record RegionRow(int Id, string Code, string Name);

/// <summary>A kind of cover a policy can carry.</summary>
public sealed record CoverRow(int Id, string Code, string Name, Availability Availability);

/// <summary>How many days Brindle promises a stage of a claim will take.</summary>
public sealed record PromiseRow(ClaimStatus Stage, int Days);

/// <summary>
/// The queries for reference data: the lists every screen draws on and almost nothing changes.
/// </summary>
/// <remarks>
/// Each is asked alone and not in the batch of the page that wanted it. What is sent goes as a URL,
/// which is what a cache can know an answer by: the server sends an <c>ETag</c> with it, and asked
/// again while nothing has been written it answers <c>304 Not Modified</c> with no rows. A batch is
/// kept in the same way, but as one answer, and these lists in each page's would be sent, and kept,
/// once for every page.
/// </remarks>
public static class ReferenceQueries
{
    // begin-snippet: brindleReferenceQueries
    public static IQueryable<RegionRow> Regions(this ScryQuery query) =>
        query
            .Region
            .OrderBy(_ => _.Name)
            .Select(_ => new RegionRow(_.Id, _.Code, _.Name));

    public static IQueryable<CoverRow> CoverTypes(this ScryQuery query) =>
        query
            .CoverType
            .OrderBy(_ => _.Name)
            .Select(_ => new CoverRow(_.Id, _.Code, _.Name, _.Availability));

    /// <summary>The desk's promise for each stage still being worked, soonest first.</summary>
    public static IQueryable<PromiseRow> Promises(this ScryQuery query) =>
        query
            .ServicePromise
            .OrderBy(_ => _.Days)
            .Select(_ => new PromiseRow(_.Stage, _.Days));
    // end-snippet
}

/// <summary>
/// Reference data as a screen uses it: asked for once, and handed to every page that wants it after.
/// </summary>
/// <remarks>
/// Two caches are at work and they answer different questions. This one saves the round trip: a page
/// opened a second time asks nothing. The one below it, the browser's or
/// <see cref="AnswerCacheHandler"/>, saves the answer: when this is asked again after
/// <see cref="Forget"/>, or in a new tab, the request is made and the server says only that nothing
/// changed.
/// </remarks>
// begin-snippet: brindleReferenceData
public sealed class ReferenceData(ScryQuery query)
{
    Task<List<RegionRow>>? regions;
    Task<List<CoverRow>>? covers;
    Task<List<PromiseRow>>? promises;

    public async Task<IReadOnlyList<RegionRow>> Regions() =>
        await Once(ref regions, () => Asked(query.Regions()));

    public async Task<IReadOnlyList<CoverRow>> CoverTypes() =>
        await Once(ref covers, () => Asked(query.CoverTypes()));

    public async Task<IReadOnlyList<PromiseRow>> Promises() =>
        await Once(ref promises, () => Asked(query.Promises()));

    static async Task<List<T>> Asked<T>(IQueryable<T> rows)
    {
        using (Purpose.Of("Reference data"))
        {
            return await rows.ToListAsync();
        }
    }

    /// <summary>Drops what is held, so the next page to ask checks with the server.</summary>
    public void Forget()
    {
        regions = null;
        covers = null;
        promises = null;
    }

    // The task is what is kept, so two pages asking at once share one request. A request that
    // failed is not kept: the next to ask tries again.
    static Task<T> Once<T>(ref Task<T>? held, Func<Task<T>> ask)
    {
        if (held is null or {IsFaulted: true} or {IsCanceled: true})
        {
            held = ask();
        }

        return held;
    }
}
// end-snippet
