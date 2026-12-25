/// <summary>
/// The staff app in a real browser, through the gateway, against two nodes. What a person would do,
/// and what they would then see.
/// </summary>
[Category("Browser")]
public class StaffAppTests :
    BrowserTests
{
    [Test]
    public async Task ItOpensOnTheChoiceOfWhoToBe()
    {
        var page = await Open();

        await Assertions.Expect(page.Locator("[data-persona]")).ToHaveCountAsync(8);
        await Assertions.Expect(page.Locator(".shell")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task SigningInOpensThatPersonsDesk()
    {
        var page = await SignedIn("priya");

        // An adjuster in the North, so the North's open claims and no others.
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard");
        await Assertions.Expect(page.Locator("[data-testid='open-count']")).ToHaveTextAsync("5 open");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] tbody tr")).ToHaveCountAsync(5);
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Priya Nair");
    }

    // begin-snippet: brindleBrowserTest
    [Test]
    public async Task TheSamePageIsADifferentDeskForSomeoneElse()
    {
        var page = await SignedIn("harriet");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your claims");
        await Assertions.Expect(page.Locator("[data-testid='open-count']")).ToHaveTextAsync("2 open");

        // Switching is a sign-in as someone else, and the page starts again: nothing answered for
        // one caller is left on screen for the next.
        await page.Locator(".persona-button").ClickAsync();
        await page.Locator(".persona-item", hasText: "Reyes Roofing").ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your jobs", timeout: slow);

        await Assertions.Expect(page.Locator("[data-testid='open-count']")).ToHaveTextAsync("1 open");

        // A firm is told whose roof it is, and never what was claimed for it: its desk has no
        // column for a value the server would not send.
        var board = page.Locator("[data-testid='workboard']");
        await Assertions.Expect(board.Locator("tbody tr")).ToContainTextAsync("Harriet Lowe");
        await Assertions.Expect(board.Locator("thead")).Not.ToContainTextAsync("Claimed");
    }
    // end-snippet

    [Test]
    public async Task ASignInOutlivesTheTab()
    {
        var page = await SignedIn("marcus");

        await page.ReloadAsync();
        await Loaded(page);

        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Marcus Bell");
    }

    [Test]
    public async Task SigningOutReturnsToTheChoice()
    {
        var page = await SignedIn("felix");

        await page.Locator(".persona-button").ClickAsync();
        await page.Locator(".persona-signout").ClickAsync();

        await Assertions.Expect(page.Locator("[data-persona]")).ToHaveCountAsync(8, timeout: slow);
    }

    [Test]
    public async Task TheLensIsOffUntilAskedForAndThenRemembered()
    {
        var page = await SignedIn("priya");
        var regions = page.Locator("[data-lens-region]");
        await Assertions.Expect(regions).ToHaveCountAsync(0);

        await page.Locator(".lens-toggle").ClickAsync();

        await Assertions.Expect(regions).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-lens-region='Open claims'] [data-lens-feature]")).ToHaveCountAsync(5);

        // Remembered by the browser, so it is still on after the page starts again.
        await page.ReloadAsync();
        await Loaded(page);
        await Assertions.Expect(regions).ToHaveCountAsync(1);

        await page.Locator(".lens-toggle").ClickAsync();
        await Assertions.Expect(regions).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ALinkCanTurnTheLensOn()
    {
        var page = await SignedIn("priya", "?lens=1");

        await Assertions.Expect(page.Locator("[data-lens-region]")).ToHaveCountAsync(1);
    }
}
