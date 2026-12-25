/// <summary>
/// A claim's page in a real browser, through the gateway: reached the way a person reaches it, and
/// counted the way the network sees it.
/// </summary>
[Category("Browser")]
public class ClaimPageTests :
    BrowserTests
{
    // Two of the claims the seed tells a story with, known by what happened.
    const string roof = "Roof tiles lifted in overnight gale";
    const string kitchen = "Kitchen fire from chip pan";

    [Test]
    public async Task AClaimOpensFromTheWorkboardAndItsAddressOpensItAgain()
    {
        var page = await SignedIn("priya");

        await OpenClaim(page, roof);
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(roof);

        // The address is the claim's own, so a reload, a bookmark or a link from a colleague lands
        // on it: the gateway serves the app at any path, and the app asks whichever node answers.
        await page.ReloadAsync();
        await ClaimLoaded(page);
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync(roof);

        await page.Locator(".back").ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard");
    }

    // begin-snippet: brindleBrowserRoundTrip
    [Test]
    public async Task TheBrowserSendsOneRequestForTheWholePage()
    {
        var page = await SignedIn("marcus");
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            var path = new Uri(request.Url).AbsolutePath;
            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                asked.Enqueue($"{request.Method} {path}");
            }
        };

        await OpenClaim(page, kitchen);
        await Assertions.Expect(page.Locator("[data-testid='notes'] .note")).ToHaveCountAsync(3);

        // A supervisor's page is ten queries: the claim, its policy, its customer, four parts of its
        // file and three kinds of other people. The network saw one request.
        string[] expected = [$"POST {Routes.Query}/batch"];
        await Assert.That(asked).IsEquivalentTo(expected);
    }
    // end-snippet

    [Test]
    public async Task TheSameClaimIsADifferentPageForItsCustomerAndItsRoofer()
    {
        var page = await SignedIn("harriet");
        await OpenClaim(page, roof);

        // Her own claim: what she claimed and the account a payment would go to, and nothing the
        // desk keeps to itself.
        await Assertions.Expect(page.Locator("[data-testid='claimed']")).ToHaveTextAsync("£4,800");
        await Assertions.Expect(page.Locator("[data-testid='bank-account']")).ToContainTextAsync("GB00BRDL");
        await Assertions.Expect(page.Locator("[data-testid='notes'], [data-testid='reserve'], [data-testid='fraud-score']")).ToHaveCountAsync(0);

        // The firm re-tiling the roof, at the same address. It is told whose roof and where, and
        // has the photographs and its own job. What was claimed and what is insured are not on
        // its page.
        await SwitchTo(page, "Reyes Roofing");
        await ClaimLoaded(page);

        await Assertions.Expect(page.Locator("[data-testid='customer']")).ToContainTextAsync("Harriet Lowe");
        await Assertions.Expect(page.Locator("[data-testid='jobs'] tbody tr")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-testid='claimed'], [data-testid='bank-account'], [data-testid='payments']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='policy']")).Not.ToContainTextAsync("Sum insured");
    }

    [Test]
    public async Task AClaimThatIsNotTheCallersIsNotThere()
    {
        var page = await SignedIn("priya");
        await OpenClaim(page, kitchen);

        // Somebody else's kitchen, at an address Harriet has been handed. The page says what it
        // would say of an address with no claim behind it at all.
        await SwitchTo(page, "Harriet Lowe");

        await Assertions.Expect(page.Locator("[data-testid='no-claim']")).ToHaveCountAsync(1, timeout: slow);
        await Assertions.Expect(page.Locator("[data-testid='claim']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("body")).Not.ToContainTextAsync("Kitchen fire");
    }

    [Test]
    public async Task WithTheLensOnEachPartOfThePageSaysWhatIsBehindIt()
    {
        var page = await SignedIn("priya", "?lens=1");

        await OpenClaim(page, roof);

        await Assertions.Expect(page.Locator("[data-lens-region]")).ToHaveCountAsync(7);
        await Assertions.Expect(page.Locator("[data-lens-region='Customer and policy'] [data-lens-feature='joins']")).ToHaveCountAsync(1);
    }
}
