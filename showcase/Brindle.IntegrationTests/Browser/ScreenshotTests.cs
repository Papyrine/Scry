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

    static async Task<byte[]> Capture(IPage page)
    {
        // Nothing moving, and no caret: a capture taken mid-transition is a different picture each time.
        await page.EvaluateAsync("() => document.fonts.ready");
        return await page.ScreenshotAsync(
            animations: ScreenshotAnimations.Disabled,
            caret: ScreenshotCaret.Hide);
    }
}
