/// <summary>
/// What the app looks like. Each baseline here is also a picture the docs show: they point straight
/// at the verified file, so a screenshot in the docs is never one somebody remembered to retake.
/// </summary>
/// <remarks>
/// To change one, change the app, let the test fail, and accept the received file.
/// </remarks>
[Category("Browser")]
public class ScreenshotTests :
    BrowserTests
{
    [Test]
    public async Task SignIn()
    {
        var page = await Open();

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task Workboard()
    {
        var page = await SignedIn("priya");

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task WorkboardWithTheLensOn()
    {
        var page = await SignedIn("priya", "?lens=1");

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task WorkboardAsACustomer()
    {
        var page = await SignedIn("harriet");

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task WorkboardSearch()
    {
        // A supervisor looking for a roof among every claim, open or closed.
        var page = await SignedIn("marcus");
        await page.Locator("[data-testid='stage-all']").ClickAsync();
        await page.Locator("[data-testid='board-search']").FillAsync("roof");
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("3 claims");
        await Loaded(page);

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task WorkboardArchive()
    {
        // The archive, which a supervisor is offered and an adjuster is not.
        var page = await SignedIn("marcus");
        await page.Locator("[data-testid='stage-archived']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("17 archived");
        await Loaded(page);

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task Claim()
    {
        // The kitchen fire as a supervisor reads it: everything on file, counsel's advice included.
        var page = await SignedIn("marcus");
        await OpenClaim(page, "Kitchen fire from chip pan");

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task ClaimWithTheLensOn()
    {
        var page = await SignedIn("priya", "?lens=1");
        await OpenClaim(page, "Roof tiles lifted in overnight gale");

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task ClaimAsTheFirm()
    {
        // The same roof as the firm re-tiling it reads it: whose it is and its own job, and nothing
        // of what was claimed or insured.
        var page = await SignedIn("tomas");
        await OpenClaim(page, "Roof tiles lifted in overnight gale");

        await Verify(await Capture(page), "png");
    }

    [Test]
    public async Task ClaimPhoto()
    {
        // A photo of the kitchen, fetched when it was asked for and drawn under the list.
        var page = await SignedIn("priya", "?lens=1");
        await OpenClaim(page, "Kitchen fire from chip pan");
        await page.Locator("[data-testid='documents'] .file:has(img) [data-testid='file-open']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='photo'] img")).ToHaveJSPropertyAsync("naturalWidth", 480);

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task Dashboard()
    {
        var page = await SignedIn("marcus", "dashboard");
        await DashboardLoaded(page);

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task DashboardWithTheLensOn()
    {
        // An adjuster's: one region's line, and what is behind each part of the page.
        var page = await SignedIn("priya", "dashboard?lens=1");
        await DashboardLoaded(page);

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task DashboardInspected()
    {
        // One part of the page, asked what is behind it: the LINQ, and the SQL it became for her.
        var page = await SignedIn("priya", "dashboard?lens=1");
        await DashboardLoaded(page);
        await page.Locator("[data-lens-region='Regions'] [data-testid='lens-inspect']").ClickAsync();
        await page.Locator("[data-testid='lens-explain']").ClickAsync();
        await page.Locator("[data-testid='lens-sql']").WaitForAsync(timeout: slow);
        await Settled(page);

        await Verify(await Capture(page, whole: true, wider: panel), "png");
    }

    [Test]
    public async Task DashboardAsked()
    {
        // Everything the app has asked since it opened, newest first.
        var page = await SignedIn("priya", "?lens=1");
        await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
        await DashboardLoaded(page);
        await page.Locator("[data-testid='lens-timeline']").ClickAsync();
        await page.Locator("[data-testid='lens-exchanges']").WaitForAsync();
        await Settled(page);

        await Verify(await Capture(page, whole: true, wider: panel), "png");
    }

    // The panel's own width, so that the page beside it is as wide as it is in every other picture.
    const int panel = 440;

    // Which node answered and how long it took are true of one run only, so a picture is given
    // the same words for them every time.
    static Task Settled(IPage page) =>
        page.EvaluateAsync(
            "() => document.querySelectorAll('.lens-took').forEach(_ => _.textContent = ' \u00b7 answered by api-1 \u00b7 12 ms')");

    /// <param name="whole">
    /// The page from top to bottom, for one whose point is how much is on it, and not only what a
    /// screen shows of it.
    /// </param>
    /// <param name="wider">How much wider than the usual screen, for a page with the Lens's panel beside it.</param>
    static async Task<byte[]> Capture(IPage page, bool whole = false, int? wider = null)
    {
        if (whole)
        {
            // A taller screen, and not Playwright's full-page capture: the rail is as tall as the
            // screen, and would stop partway down a picture that is taller than one.
            var width = Desktop.Width + (wider ?? 0);
            await page.SetViewportSizeAsync(width, Desktop.Height);
            var height = await page.EvaluateAsync<int>("() => document.documentElement.scrollHeight");
            await page.SetViewportSizeAsync(width, height);
        }

        // Nothing moving, and no caret: a capture taken mid-transition is a different picture each time.
        await page.EvaluateAsync("() => document.fonts.ready");
        return await page.ScreenshotAsync(
            animations: ScreenshotAnimations.Disabled,
            caret: ScreenshotCaret.Hide);
    }
}
