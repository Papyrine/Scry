using Brindle.Web.Pages;

/// <summary>
/// Pages kept current: rendered against the real API, and then something is written by somebody
/// else. A server of their own, since they write.
/// </summary>
[NotInParallel(nameof(LivePageTests))]
public class LivePageTests
{
    static readonly Lazy<Task<BrindleApp>> live = new(async () => Stories.Remember(await BrindleApp.Start("PageLive")));

    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    // begin-snippet: brindleLivePageTest
    [Test]
    public async Task AClaimOnScreenShowsANoteAddedAtAnotherDesk()
    {
        var app = await live.Value;
        var claim = Stories.Car(app);
        await using var context = await PageHost.SignedIn("priya", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();

        var page = context.Render<ClaimPage>(_ => _.Add(_ => _.Id, claim));
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='claim']").Count == 1, patience);

        // One request for the page and one query held open, which has been answered once.
        await Wait(() => traffic.Held.Count == 1);

        var supervisor = await app.As("marcus");
        await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Garage confirms the parts are in."});

        // Nobody touched the page. It was told its file had changed, and read it again.
        await page.WaitForStateAsync(
            () => page.Find("[data-testid='notes']").TextContent.Contains("Garage confirms the parts are in."),
            patience);

        await Assert.That(traffic.Held).IsEquivalentTo(["Claim"]);
        await Assert.That(traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(
            [
                $"{ApiHost.QueryRoute}/batch",
                $"{ApiHost.QueryRoute}/batch"
            ]);
    }
    // end-snippet

    // begin-snippet: brindleLiveBoardTest
    [Test]
    public async Task ABoardOnItsFirstPageIsReadAgainWhenItsTopChanges()
    {
        var app = await live.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(() => Rows(page).Count > 0, patience);
        await Wait(() => traffic.Held.Count == 1);
        var top = Rows(page)[0];

        // The customer rings a supervisor and withdraws the claim at the top of her board.
        await Withdraw(app, top);

        // Still on its first page, so it was swapped for the board as it now is, unasked.
        await page.WaitForStateAsync(() => !Rows(page).Contains(top), patience);
        await Assert.That(page.FindAll("[data-testid='board-moved']")).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task ABoardReadFurtherDownSaysItHasChangedAndWaitsToBeAsked()
    {
        var app = await live.Value;
        await using var context = await PageHost.SignedIn("marcus", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();

        // A short page, so that the list, which asks for every row at once here, reads past it.
        var page = context.Render<Workboard>(_ => _.Add(board => board.PageSize, 5));
        await page.WaitForStateAsync(() => Rows(page).Count > 5, patience);
        await Wait(() => traffic.Held.Count == 1);
        var top = Rows(page)[0];

        await Withdraw(app, top);
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='board-moved']").Count == 1, patience);

        // The rows under the person reading are the rows they were reading.
        await Assert.That(Rows(page)).Contains(top);

        await page.Find("[data-testid='board-moved'] button").ClickAsync(new());
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='board-moved']").Count == 0 && !Rows(page).Contains(top),
            patience);
    }

    // Where each row of a board leads, top first: the claim's own address.
    static List<string> Rows(IRenderedComponent<Workboard> page) =>
        [.. page.FindAll("[data-testid='workboard'] .row .mono a").Select(_ => _.GetAttribute("href")!)];

    static async Task Withdraw(BrindleApp app, string address)
    {
        var supervisor = await app.As("marcus");
        var id = int.Parse(address.Split('/')[^1], System.Globalization.CultureInfo.InvariantCulture);
        var outcome = await supervisor.Query.Commands.WithdrawClaim(new() {Id = id, Reason = "Customer no longer wishes to claim."});
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    [Test]
    public async Task TheDashboardCountsAgainWhenTheDeskWrites()
    {
        var app = await live.Value;
        var claim = Stories.Burglary(app);
        await using var context = await PageHost.SignedIn("marcus", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();

        var page = context.Render<DashboardPage>();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='totals']").Count == 1, patience);
        await Wait(() => traffic.Held.Count == 2);

        var desk = await app.As("marcus");
        await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Police report received."});

        // The feed's newest line is the note, and nothing on the page was pressed.
        await page.WaitForStateAsync(
            () => page.Markup.Contains("Police report received."),
            patience);
        await Assert.That(traffic.Held).IsEquivalentTo(["RegionWorkload", "ClaimNote"]);
    }

    static async Task Wait(Func<bool> met)
    {
        using var limit = new CancellationTokenSource(patience);
        while (!met())
        {
            await Task.Delay(20, limit.Token);
        }
    }
}
