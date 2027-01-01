/// <summary>
/// The tour and the feature map in the docs are one list, written once in <see cref="Tour"/>. These
/// hold that list to what the pages themselves say, so that neither can send somebody to a page for
/// something that is no longer on it.
/// </summary>
public class TourTests
{
    // begin-snippet: brindleTourTest
    [Test]
    public async Task TheTourSaysOfEachPageWhatThePageSaysOfItself()
    {
        var named = typeof(Features)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(_ => _.PropertyType == typeof(Feature))
            .ToDictionary(_ => _.Name, _ => (Feature) _.GetValue(null)!);

        foreach (var (place, features) in Tour.Uses)
        {
            // A page tags its regions with entries from the catalog, by name, in its own file.
            var source = await File.ReadAllTextAsync(Path.Combine(Showcase(), "Brindle.Web", "Pages", $"{place.Page}.razor.cs"));
            var tagged = Regex.Matches(source, @"Features\.(\w+)")
                .Select(_ => named[_.Groups[1].Value].Key)
                .Distinct()
                .Order();

            await Assert.That(features.Select(_ => _.Key).Order()).IsEquivalentTo(tagged, CollectionOrdering.Matching);
        }
    }
    // end-snippet

    [Test]
    public async Task EveryFeatureCanBeSeenSomewhere()
    {
        foreach (var feature in Features.All)
        {
            await Assert.That(Tour.Places(feature)).IsNotEmpty();
        }
    }

    [Test]
    public async Task WhatIsElsewhereNamesPagesThatExist()
    {
        foreach (var other in Tour.Elsewhere)
        {
            await Assert.That(File.Exists(Path.Combine(Showcase(), "docs", other.Page))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(Showcase(), "..", "docs", other.Doc))).IsTrue();
        }
    }

    [Test]
    public async Task APageThatHasBeenOnScreenIsTickedOff()
    {
        await using var context = await PageHost.SignedIn("priya");
        var fresh = context.Render<TourPage>();
        await Assert.That(fresh.Find("[data-testid='tour-count']").TextContent).IsEqualTo($"0 of {Features.All.Count} seen");

        // The workboard, with the Lens off: what was shown counts, whether or not it was labelled.
        var board = context.Render<Workboard>();
        await board.WaitForStateAsync(
            () => board.FindAll("[data-testid='board-count']").Count == 1,
            TimeSpan.FromSeconds(20));

        var tour = context.Render<TourPage>();
        var seen = tour
            .FindAll("tr[data-seen='true']")
            .Select(_ => _.GetAttribute("data-tour-feature")!)
            .Order();
        await Assert.That(seen).IsEquivalentTo(Tour.Uses[Tour.Workboard].Select(_ => _.Key).Order(), CollectionOrdering.Matching);
        await Assert.That(tour.FindAll("tr[data-seen='false']").Count).IsEqualTo(Features.All.Count - Tour.Uses[Tour.Workboard].Count);
    }

    [Test]
    public async Task ResettingTheTourTakesEveryTickOff()
    {
        await using var context = await PageHost.SignedIn("priya");
        context.Services.GetRequiredService<LensState>().Saw(Tour.Uses[Tour.Workboard]);
        var tour = context.Render<TourPage>();
        await Assert.That(PageHost.Off(tour.Find("[data-testid='tour-reset']"))).IsFalse();

        await tour.Find("[data-testid='tour-reset']").ClickAsync(new());

        await Assert.That(tour.FindAll("tr[data-seen='true']")).IsEmpty();
        await Assert.That(tour.Find("[data-testid='tour-count']").TextContent).IsEqualTo($"0 of {Features.All.Count} seen");
        await Assert.That(PageHost.Off(tour.Find("[data-testid='tour-reset']"))).IsTrue();

        // And from what the tab remembers, or a reload would bring them back.
        var kept = context.JSInterop.Invocations["sessionStorage.setItem"];
        await Assert.That(kept[^1].Arguments[1]).IsEqualTo("");
    }

    [Test]
    public async Task EveryPageOfTheDocsIsALink()
    {
        await using var context = await PageHost.SignedIn("priya");

        var tour = context.Render<TourPage>();

        const string repository = "https://github.com/WebScry/Scry/blob/main/";
        var links = tour
            .FindAll("a[target='_blank']")
            .Select(_ => (Text: _.TextContent, Page: _.GetAttribute("href")!.Replace(repository, "")))
            .ToList();
        await Assert.That(links.Select(_ => _.Page)).IsEquivalentTo(
            [
                .. Features.All.Select(_ => $"docs/{_.Doc}"),
                .. Tour.Elsewhere.Select(_ => $"docs/{_.Doc}"),
                .. Tour.Elsewhere.Select(_ => $"showcase/docs/{_.Page}")
            ]);
        foreach (var (text, page) in links)
        {
            // The heading of the column says whose docs they are, so a link is the file's name alone.
            await Assert.That(text).IsEqualTo(Path.GetFileName(page));
            await Assert.That(File.Exists(Path.Combine(Showcase(), "..", page))).IsTrue();
        }

        // None left as the name of a file and nothing more.
        await Assert.That(tour.FindAll("td > code")).IsEmpty();
    }

    [Test]
    public async Task TheTourAsksTheServerNothing()
    {
        await using var context = await PageHost.SignedIn("priya");

        context.Render<TourPage>();

        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests).IsEmpty();
    }

    // begin-snippet: brindleFeatureMapTest
    [Test]
    public async Task TheFeatureMapInTheDocsIsTheCatalog()
    {
        var page = Path.Combine(Showcase(), "docs", "feature-map.md");
        var written = FeatureMap();
        var kept = File.Exists(page) ? (await File.ReadAllTextAsync(page)).ReplaceLineEndings("\n") : "";

        if (kept != written)
        {
            // Accepted the way a snapshot is: by moving this over the page.
            await File.WriteAllTextAsync(Path.ChangeExtension(page, ".received.md"), written);
        }

        await Assert.That(kept).IsEqualTo(written);
    }
    // end-snippet

    static string FeatureMap()
    {
        var map = new StringBuilder();
        map.Append("# Feature map\n\n");
        map.Append("Every Scry feature Brindle uses, and where. ");
        map.Append("This page is written by a test from the same catalog [the Lens](lens.md) labels a page with and [the tour](lens.md#the-tour) is laid out from, ");
        map.Append("and the test fails while the two differ: change `Brindle.Web/Lens/Feature.cs` or `Tour.cs`, and accept the page it writes beside this one.\n\n\n");
        map.Append("## In the staff app\n\n");
        map.Append("Turn the Lens on and each of these is a chip on the part of the page it is at work in.\n\n");
        map.Append("| Feature | Where to see it | In Scry's docs |\n");
        map.Append("| --- | --- | --- |\n");
        foreach (var feature in Features.All)
        {
            var places = string.Join(", ", Tour.Places(feature).Select(_ => _.Name));
            map.Append($"| {feature.Name} | {places} | [{feature.Doc}](/docs/{feature.Doc}) |\n");
        }

        map.Append("\n\n## Elsewhere in Brindle\n\n");
        map.Append("| Feature | What it does here | Where | Brindle's page | In Scry's docs |\n");
        map.Append("| --- | --- | --- | --- | --- |\n");
        foreach (var other in Tour.Elsewhere)
        {
            map.Append($"| {other.Name} | {other.Summary} | {other.Where} | [{other.Page}]({other.Page}) | [{other.Doc}](/docs/{other.Doc}) |\n");
        }

        map.Append("\n\n## Not used\n\n");
        map.Append("Left out on purpose, each a setting or a package away: the Redis, MessagePipe and NServiceBus backplanes, since the database's own change marker carries a change between nodes; ");
        map.Append("the MassTransit, Rebus and NServiceBus command adapters, since Wolverine carries the commands; the PostgreSQL mailbox; and the F# client.\n");
        return map.ToString();
    }

    // showcase/, found from where this file was compiled.
    static string Showcase([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}
