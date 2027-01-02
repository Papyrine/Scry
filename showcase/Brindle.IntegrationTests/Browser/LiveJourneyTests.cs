/// <summary>
/// Two people with the app open, and what one of them does appearing in front of the other with
/// nobody pressing anything. A topology of its own, since every test here writes, and one test at a
/// time, since the freeze stops the others' commands.
/// </summary>
[Category("Browser")]
[NotInParallel(nameof(LiveJourneyTests))]
public class LiveJourneyTests :
    BrowserTests
{
    [ClassDataSource<ListedTopology>(Shared = SharedType.PerClass)]
    public required Topology Writing { get; init; }

    protected override Topology Running => Writing;

    // begin-snippet: brindleLiveInTheBrowser
    [Test]
    public async Task ANoteWrittenAtOneDeskAppearsOnTheClaimOpenAtAnother()
    {
        var adjuster = await SignedIn("priya");
        await OpenClaim(adjuster, "Roof tiles lifted in overnight gale");
        await Live(adjuster);
        var notes = adjuster.Locator("[data-testid='notes'] .note");
        var before = await notes.CountAsync();

        // A supervisor, in a browser of their own, writes on the same file.
        var supervisor = await SignedIn("marcus");
        await OpenClaim(supervisor, "Roof tiles lifted in overnight gale");
        await supervisor.Locator("[data-testid='note-text']").FillAsync("Roofer can start on Thursday.");
        await supervisor.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();

        // The adjuster's page was told its file had changed, read it again, and shows the note.
        await Assertions.Expect(notes).ToHaveCountAsync(before + 1, timeout: slow);
        await Assertions.Expect(adjuster.Locator("[data-testid='notes']")).ToContainTextAsync("Roofer can start on Thursday.");

        await Verify(await Capture(adjuster, whole: true), "png");
    }
    // end-snippet

    // begin-snippet: brindleLiveFreezeInTheBrowser
    [Test]
    public async Task TheFreezeReachesAPageThatWasAlreadyOpen()
    {
        var adjuster = await SignedIn("priya");
        await OpenClaim(adjuster, "Kitchen fire from chip pan");
        await Live(adjuster);
        var reserve = adjuster.Locator("[data-testid='do-reserve']");
        await Assertions.Expect(reserve).ToBeEnabledAsync();

        var finance = await SignedIn("felix");
        await finance.Locator("[data-testid='nav-desk']").ClickAsync();
        await finance.Locator("[data-testid='freeze-reason']").FillAsync("May's books are closing.");
        await finance.Locator("[data-testid='start-freeze']").ClickAsync();

        try
        {
            // Nothing was pressed on the adjuster's page. The banner is across it, and the button
            // that was on a moment ago is off, with the reason.
            await Assertions.Expect(adjuster.Locator("[data-testid='freeze-banner']")).ToContainTextAsync("May's books are closing.", timeout: slow);
            await Assertions.Expect(reserve).ToBeDisabledAsync();
        }
        finally
        {
            await finance.Locator("[data-testid='end-freeze']").ClickAsync();
        }

        await Assertions.Expect(adjuster.Locator("[data-testid='freeze-banner']")).ToHaveCountAsync(0, timeout: slow);
        await Assertions.Expect(reserve).ToBeEnabledAsync();
    }
    // end-snippet

    // begin-snippet: brindleSocketInTheBrowser
    [Test]
    public async Task EveryQueryAWindowHoldsOpenSharesOneWebSocket()
    {
        var adjuster = await Open();
        var held = new ConcurrentQueue<string>();
        var sockets = new ConcurrentQueue<string>();
        adjuster.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/subscribe", StringComparison.Ordinal))
            {
                held.Enqueue(request.Url);
            }
        };
        adjuster.WebSocket += (_, socket) => sockets.Enqueue(new Uri(socket.Url).AbsolutePath);

        // The freeze, then the board, then a claim: three queries held open, one after another.
        await adjuster.Locator("[data-persona='priya']").ClickAsync();
        await Loaded(adjuster);
        await Live(adjuster);
        await OpenClaim(adjuster, "Burst pipe in loft flooded two bedrooms");
        await Live(adjuster);

        await Assert.That(sockets).IsEquivalentTo([Routes.Hub]);
        await Assert.That(held).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task TheSamePageIsKeptCurrentByHeldResponsesWhereThatIsChosen()
    {
        var adjuster = await SignedIn("priya");
        await Live(adjuster);
        var held = new ConcurrentQueue<string>();
        adjuster.Request += (_, request) =>
        {
            if (request.Url.EndsWith("/subscribe", StringComparison.Ordinal))
            {
                held.Enqueue(request.Url);
            }
        };

        // Pressing the chip changes how held queries travel, and starts the page again.
        await adjuster.Locator("[data-testid='live']").ClickAsync();
        await Assertions.Expect(adjuster.Locator("[data-testid='live'][data-transport='Events'][data-state='Live']")).ToBeVisibleAsync(timeout: slow);
        await Loaded(adjuster);

        await OpenClaim(adjuster, "Burst pipe in loft flooded two bedrooms");
        await Live(adjuster);
        var notes = adjuster.Locator("[data-testid='notes'] .note");
        var before = await notes.CountAsync();

        var supervisor = await SignedIn("marcus");
        await OpenClaim(supervisor, "Burst pipe in loft flooded two bedrooms");
        await supervisor.Locator("[data-testid='note-text']").FillAsync("Loss adjuster booked for Friday.");
        await supervisor.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();

        await Assertions.Expect(notes).ToHaveCountAsync(before + 1, timeout: slow);

        // The freeze, the board and the claim, each a response of its own.
        await Assert.That(held.Count).IsEqualTo(3);
    }

    // Waits for every query the page holds open to have been answered.
    static Task Live(IPage page) =>
        Assertions.Expect(page.Locator("[data-testid='live'][data-state='Live']")).ToBeVisibleAsync(timeout: slow);
}
