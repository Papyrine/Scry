/// <summary>
/// The Lens's panel: what one part of a page asked the server, read back out of what was sent, and
/// what the server ran for it. The panel is the layout's and a page is a page, so a test renders
/// the two side by side over the same services, as the layout does.
/// </summary>
public class LensInspectorTests
{
    // begin-snippet: brindleInspectorTest
    [Test]
    public async Task APartOfThePageSaysWhatItAskedAndWhatTheServerRan()
    {
        await using var context = await PageHost.SignedIn("priya", lens: true);
        var page = await Dashboard(context);
        var panel = context.Render<LensInspector>();

        await page.Find("[data-lens-region='Regions'] [data-testid='lens-inspect']").ClickAsync(new());

        // Ten queries went in the page's one request, and the panel picks out the one that filled
        // this part: each said what it was for as it was put in the batch.
        await Assert.That(panel.Find("[data-testid='lens-travel']").TextContent.Trim())
            .IsEqualTo("One request carried 10 queries. 1 was for this part.");

        // The LINQ is written back from the bytes that were sent, not kept from the source.
        await Assert.That(panel.Find("[data-testid='lens-linq']").TextContent).IsEqualTo(
            """
            Query.RegionWorkload
            .OrderBy(_ => _.Region)
            .ToListAsync()
            """);

        await panel.Find("[data-testid='lens-explain']").ClickAsync(new());
        await panel.WaitForStateAsync(() => panel.FindAll("[data-testid='lens-sql']").Count == 1, TimeSpan.FromSeconds(20));

        // The query named no region. The SQL does: Priya's, put there by the row policy.
        await Verify(panel.Find("[data-testid='lens-sql']").TextContent);
    }
    // end-snippet

    [Test]
    public async Task APartFilledBySeveralQueriesShowsEachOfThem()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        var page = await Dashboard(context);
        var panel = context.Render<LensInspector>();

        await page.Find("[data-lens-region='Headline'] [data-testid='lens-inspect']").ClickAsync(new());

        var queries = panel.FindAll("[data-testid='lens-linq']").Select(_ => _.TextContent).ToList();
        await Assert.That(panel.FindAll("[data-testid='lens-query']").Count).IsEqualTo(4);

        // Three counts are written back as the LINQ that asks for them. The sum is not: the renderer
        // spells no aggregate, and the page says so and still shows the request itself.
        await Assert.That(queries.Count).IsEqualTo(3);
        await Assert.That(queries.All(_ => _.EndsWith(".CountAsync()", StringComparison.Ordinal))).IsTrue();
        await Assert.That(panel.FindAll("[data-testid='lens-no-linq']").Count).IsEqualTo(1);
        await Assert.That(panel.FindAll("[data-testid='lens-wire']").Count).IsEqualTo(4);
    }

    [Test]
    public async Task AQueryThatFoldsToOneValueSaysWhyThereIsNoSqlToShow()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        var page = await Dashboard(context);
        var panel = context.Render<LensInspector>();
        await page.Find("[data-lens-region='Headline'] [data-testid='lens-inspect']").ClickAsync(new());

        await panel.FindAll("[data-testid='lens-explain']")[0].ClickAsync(new());
        await panel.WaitForStateAsync(() => panel.FindAll("[data-testid='lens-refused']").Count == 1, TimeSpan.FromSeconds(20));

        // The server's own words, and the other three queries are still there to be asked about.
        await Assert.That(panel.Find("[data-testid='lens-refused']").TextContent).IsNotEmpty();
        await Assert.That(panel.FindAll("[data-testid='lens-explain']").Count).IsEqualTo(3);
    }

    [Test]
    public async Task EverythingAskedIsListedNewestFirstWithThePartsItWasFor()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        await Dashboard(context);
        var claim = context.Render<ClaimPage>(_ => _.Add(page => page.Id, Stories.Kitchen(app)));
        await claim.WaitForStateAsync(() => claim.FindAll("[data-testid='claim']").Count == 1, TimeSpan.FromSeconds(20));
        var panel = context.Render<LensInspector>();

        await panel.InvokeAsync(() => context.Services.GetRequiredService<LensState>().ShowTimeline());
        panel.WaitForState(() => panel.FindAll("[data-testid='lens-exchanges']").Count == 1);

        var newest = panel.FindAll(".lens-exchange")[0];
        await Assert.That(newest.QuerySelector("code")!.TextContent).IsEqualTo($"GET {ApiHost.QueryRoute}/batch");
        await Assert.That(newest.QuerySelectorAll(".lens-chip-part").Select(_ => _.TextContent)).IsEquivalentTo(
            ["The claim", "Actions", "Customer and policy", "Notes", "Documents", "Payments", "Repair work", "Other people"],
            CollectionOrdering.Matching);
    }

    [Test]
    public async Task WithTheLensOffThereIsNoPanelAndNothingToOpenOne()
    {
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Dashboard(context);
        var panel = context.Render<LensInspector>();

        await Assert.That(page.FindAll("[data-testid='lens-inspect']")).IsEmpty();
        panel.MarkupMatches("");
    }

    [Test]
    public async Task WhatAPartIsForIsNotSent()
    {
        // The names are for the Lens and stay in the browser. A request is the address it would be
        // with the Lens off: no header carries them, and a batch is its queries and nothing else.
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        var traffic = context.Services.GetRequiredService<Traffic>();
        var headers = new List<string>();
        var carried = new List<string>();
        traffic.Before = request =>
        {
            headers.AddRange(request.Headers.Select(_ => _.Key));
            var batch = QueryUrl.DecodeBatch(request.RequestUri!.Query[$"?{QueryUrl.Parameter}=".Length..]);
            carried.Add(JsonSerializer.Serialize(batch, ScryJson.Options));
        };

        await Dashboard(context);

        await Assert.That(carried).HasSingleItem();
        await Assert.That(carried[0]).DoesNotContain("Headline");
        await Assert.That(carried[0]).DoesNotContain("Kinds of loss");
        await Assert.That(headers.Where(_ => !_.Equals("Accept", StringComparison.OrdinalIgnoreCase))).IsEmpty();
    }

    static async Task<IRenderedComponent<DashboardPage>> Dashboard(BunitContext context)
    {
        var page = context.Render<DashboardPage>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='totals']").Count == 1,
            TimeSpan.FromSeconds(20));
        return page;
    }
}
