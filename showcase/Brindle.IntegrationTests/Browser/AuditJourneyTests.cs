/// <summary>
/// The privacy officer asking the record who was sent a claim, in a browser, through the gateway and
/// the audit host. A topology of its own, since the page shows the record and the record is whatever
/// has been asked so far.
/// </summary>
[Category("Browser")]
[NotInParallel(nameof(AuditJourneyTests))]
public class AuditJourneyTests :
    BrowserTests
{
    [ClassDataSource<ListedTopology>(Shared = SharedType.PerClass)]
    public required Topology Recorded { get; init; }

    protected override Topology Running => Recorded;

    // begin-snippet: brindleAuditInTheBrowser
    [Test]
    public async Task ThePrivacyOfficerAsksWhoWasSentAClaim()
    {
        var burglary = await Recorded.Scalar<int>(
            "SELECT Id FROM Claims WHERE Summary = 'Jewellery and laptop stolen while away' AND ClaimedAmount = 23900");

        // An agent, working for the fraud analyst, reads the claim the screen flagged. With a query
        // the claim's own page has: these nodes answer no other.
        using (var agent = Topology.Agent(Recorded.Url))
        {
            var asked = new ScryQuery(ScryClient.ForHttp(agent, Routes.Query));
            await asked.ClaimById(burglary).SingleOrDefaultAsync();
        }

        await Recorded.RecordSettled();

        // The privacy officer signs in as anyone does, and opens the record at the question.
        var page = await Audit("olive", $"row?source=Claim&key={burglary}");
        var rows = page.Locator("[data-testid='row-table'] tbody tr");
        await Assertions.Expect(rows).ToHaveCountAsync(1, timeout: slow);
        await Assertions.Expect(rows).ToContainTextAsync("dana");

        // The row's version is the database's own counter, which is whatever the seed left it at.
        await Verify(await Capture(page, masked: "[data-testid='row-table'] tbody td:nth-child(5)"), "png");

        // And reads what was sent: the answer itself, as the bytes that left.
        await rows.Locator("[data-testid='open-event']").ClickAsync();
        await page.Locator("[data-testid='event-view']").WaitForAsync(timeout: slow);
        var answer = page.Locator("[data-testid='event-view']");
        await Assertions.Expect(answer).ToContainTextAsync("fraudScore");
        await Assertions.Expect(answer).ToContainTextAsync("claims-assistant");
    }
    // end-snippet

    // After the test that takes a picture of the record: a workboard read here is in it from then on.
    [Test]
    [DependsOn(nameof(ThePrivacyOfficerAsksWhoWasSentAClaim))]
    public async Task TheStaffAppTakesThePrivacyOfficerToTheRecordAndOffersItToNobodyElse()
    {
        var adjuster = await SignedIn("priya");
        await Assertions.Expect(adjuster.Locator("[data-testid='nav-record']")).ToHaveCountAsync(0);

        // Another application at the same origin, so the link leaves the staff app for it.
        var officer = await SignedIn("olive");
        await officer.Locator("[data-testid='nav-record']").ClickAsync();

        await officer.Locator("[data-testid='rail-status']").WaitForAsync(timeout: slow);
        await Assert.That(new Uri(officer.Url).AbsolutePath).IsEqualTo(Routes.Audit + "/");
    }

    // The record's page is Scry's and knows nothing of tabs. What it asks is answered as whoever the
    // browser is, so the link from the officer's tab makes the browser hers.
    [Test]
    [DependsOn(nameof(ThePrivacyOfficerAsksWhoWasSentAClaim))]
    public async Task TheOfficersTabReachesTheRecordWhoeverElseIsSignedIn()
    {
        var supervisor = await SignedIn("marcus");
        var officer = await Beside(supervisor, "?as=olive");
        await officer.Locator("[data-testid='nav-record']").ClickAsync(timeout: slow);

        await officer.Locator("[data-testid='rail-status']").WaitForAsync(timeout: slow);
        await Assertions.Expect(officer).ToHaveURLAsync(new Regex($"^{Regex.Escape($"{Running.Url}{Routes.Audit}/")}(#.*)?$"));

        // His tab is still his.
        await supervisor.ReloadAsync();
        await Loaded(supervisor);
        await Assertions.Expect(supervisor.Locator(".persona-button")).ToContainTextAsync("Marcus Bell");
    }

    /// <summary>
    /// A page at the record's explorer, signed in as that persona. The sign-in is the staff app's:
    /// a cookie from a node, which the audit host reads by the keys the nodes share.
    /// </summary>
    async Task<IPage> Audit(string login, string question)
    {
        var context = await Browsers.Browser.NewContextAsync(
            viewportSize: Desktop,
            locale: "en-GB",
            timezoneId: "UTC");
        var signedIn = await context.APIRequest.PostAsync(
            $"{Running.Url}/api/session",
            dataObject: new
            {
                login
            });
        await Assert.That(signedIn.Ok).IsTrue();

        var page = await Watched(context);
        await page.GotoAsync($"{Running.Url}{Routes.Audit}/#{question}");
        return page;
    }
}
