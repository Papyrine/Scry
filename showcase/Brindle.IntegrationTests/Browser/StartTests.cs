/// <summary>
/// The staff app before there is one: a browser with the page and none of the .NET it is to run, on
/// a connection that drops.
/// </summary>
/// <remarks>
/// Each test has a browser context of its own and not one of <see cref="BrowserTests.Open"/>'s, which
/// hold what a browser logs against the test: a download made to fail is logged as an error.
/// </remarks>
[Category("Browser")]
public class StartTests :
    BrowserTests
{
    // The app's own assembly, whatever hash its name carries.
    const string assembly = "**/_framework/Brindle.Web*.wasm";

    // begin-snippet: brindleStartTests
    [Test]
    public async Task ADownloadThatFailsIsTriedAgain()
    {
        await using var context = await Browsers.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        // The runtime tries a file three times itself, within a tenth of a second, which a dropped
        // connection or a deployment half done outlasts.
        var attempts = 0;
        await page.RouteAsync(
            assembly,
            route => Interlocked.Increment(ref attempts) <= 3 ? route.AbortAsync() : route.ContinueAsync());

        await page.GotoAsync(Running.Url);

        await Assertions.Expect(page.Locator(".signin")).ToBeVisibleAsync(timeout: slow);
        await Assert.That(attempts).IsEqualTo(4);
    }

    [Test]
    public async Task AnAppThatCannotStartSaysWhy()
    {
        await using var context = await Browsers.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var refused = new ConcurrentQueue<string>();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.Ordinal))
            {
                refused.Enqueue(message.Text);
            }
        };
        await page.RouteAsync(assembly, route => route.AbortAsync());

        await page.GotoAsync($"{Running.Url}/claims/4321");

        // On the screen that was waiting, in place of a wait with no end.
        await Assertions.Expect(page.Locator(".blazor-boot-message")).ToHaveTextAsync("Brindle Claims could not start", timeout: slow);
        await Assertions.Expect(page.Locator(".blazor-boot-error")).ToContainTextAsync("Brindle.Web");
        await Assertions.Expect(page.Locator(".blazor-boot-spinner")).ToBeHiddenAsync();

        // An issue is public, so it names neither the server nor the claim that was being opened.
        var report = await page.Locator(".blazor-boot-report").GetAttributeAsync("href");
        await Assert.That(report!).StartsWith("https://github.com/WebScry/Scry/issues/new?title=Brindle+Claims+could+not+start");
        await Assert.That(report!).DoesNotContain(new Uri(Running.Url).Port.ToString());
        await Assert.That(report!).DoesNotContain("4321");

        // And all of it within the page's content policy.
        await Assert.That(refused).IsEmpty();
    }
    // end-snippet
}
