using Microsoft.EntityFrameworkCore;

/// <summary>
/// A whole set read a page at a time, forward to its end and back again, against the same set read at
/// once: every row, each of them once, in one order both ways. What a page asks for is a predicate
/// written for where the database sorts each value, so the database is asked for the order too.
/// </summary>
public class PageWalkTests
{
    static PagingModel model = null!;

    // Twenty-four rows: pages that end on the last of them, pages that do not, and ones that hold them all.
    static int[] sizes = [1, 4, 7, 24, 50];

    [Before(Class)]
    public static async Task Start() =>
        model = await PagingModel.Start("PageWalk");

    [After(Class)]
    public static async Task Stop() =>
        await model.DisposeAsync();

    public static IEnumerable<string> Orderings()
    {
        // Never null: with ties, without, and in both directions at once.
        yield return "Id";
        yield return "-Id";
        yield return "Title";
        yield return "-Title";
        yield return "Shelf,-Title";
        yield return "-Shelf,Title";
        yield return "-Shelf,-Id";

        // One key of each type, its nulls at one end and then at the other.
        foreach (var key in PagingModel.NullableKeys)
        {
            yield return key;
            yield return $"-{key}";
        }

        // Several at once, so that a cursor holds a null in one key and a value in the next, and the
        // nulls of one are parted by another.
        yield return "Rank,Label";
        yield return "-Rank,Label";
        yield return "Rank,-Label";
        yield return "-Label,Flag,-Token";
        yield return "Flag,-Level,Rank,-Label";
        yield return "Shelf,-Rank";
        yield return "-Rank,Shelf,Id";

        // Null in every row, ahead of a key and behind one.
        yield return "Nothing,-Rank";
        yield return "-Never,Title";
        yield return "Level,-Nothing,-Never";
    }

    [Test]
    [MethodDataSource(nameof(Orderings))]
    public async Task AnEntity(string keys) =>
        await Walk("Entry", keys);

    [Test]
    [MethodDataSource(nameof(Orderings))]
    public async Task RowsInMemory(string keys) =>
        await Walk("Loose", keys);

    // A policy is applied before the page's own predicate, whichever way that looks, so the rows it
    // leaves out are on no page and take no place on one.
    [Test]
    [Arguments("Title")]
    [Arguments("-Rank,Label")]
    [Arguments("Shelf,-Token")]
    public async Task RowsAPolicyNarrows(string keys)
    {
        var seen = await Walk("Guarded", keys);

        // The same rows, in memory and behind no policy.
        var shown = PagingModel.Loose()
            .Cast<dynamic>()
            .Where(_ => _.Shelf != 1)
            .Select(_ => $$"""{"id":{{_.Id}}}""")
            .Cast<string>();
        await Assert.That(seen).IsEquivalentTo(shown);
    }

    // Two columns to a key, each of them a tiebreaker of its own.
    [Test]
    [Arguments("Note")]
    [Arguments("-Note")]
    [Arguments("Column")]
    [Arguments("-Column,Note")]
    [Arguments("Line,-Note")]
    public async Task ACompositeKey(string keys) =>
        await Walk("Cell", keys);

    [Test]
    [Arguments("Title")]
    [Arguments("-Rank")]
    [Arguments("Label,-Flag")]
    public async Task TheRowsOfACollection(string keys) =>
        await Walk("Crate", keys, new SelectManyOp(["Entries"]));

    static async Task<List<string>> Walk(string root, string keys, params IReadOnlyList<QueryOp> shape)
    {
        await using var context = model.Open();
        var all = model.All(context, root, keys, shape);
        foreach (var size in sizes)
        {
            var pages = await Forward(context, root, keys, size, shape);
            await Assert.That(pages.SelectMany(_ => _.Items)).IsEquivalentTo(all, CollectionOrdering.Matching).Because($"forward by {size}");

            await Back(context, root, keys, size, shape, pages);
        }

        return all;
    }

    // Every page from the first, each saying truly what lies either side of it.
    static async Task<List<PagingModel.Paged>> Forward(DbContext context, string root, string keys, int size, IReadOnlyList<QueryOp> shape)
    {
        var pages = new List<PagingModel.Paged>();
        string? cursor = null;
        do
        {
            var page = model.Page(context, root, keys, size, cursor, shape);
            await Assert.That(page.Items).IsNotEmpty().Because($"page {pages.Count + 1} by {size}");
            await Assert.That(page.HasMore).IsEqualTo(page.Cursor is not null);
            await Assert.That(page.Previous is null).IsEqualTo(pages.Count == 0);
            pages.Add(page);
            cursor = page.Cursor;
        }
        while (cursor is not null);

        return pages;
    }

    // Back from the last page to the first. They are the pages that were read going forward, since
    // only the last of those can be short, and each leads forward again to the one it was reached from.
    static async Task Back(DbContext context, string root, string keys, int size, IReadOnlyList<QueryOp> shape, List<PagingModel.Paged> pages)
    {
        var page = pages[^1];
        for (var i = pages.Count - 2; i >= 0; i--)
        {
            var before = model.Page(context, root, keys, size, page.Previous, shape);
            await Assert.That(before.Items).IsEquivalentTo(pages[i].Items, CollectionOrdering.Matching).Because($"page {i + 1} by {size}, reached going back");
            await Assert.That(before.HasMore).IsTrue();
            await Assert.That(before.Previous is null).IsEqualTo(i == 0);

            var again = model.Page(context, root, keys, size, before.Cursor, shape);
            await Assert.That(again.Items).IsEquivalentTo(page.Items, CollectionOrdering.Matching).Because($"page {i + 2} by {size}, returned to");
            page = before;
        }
    }
}
