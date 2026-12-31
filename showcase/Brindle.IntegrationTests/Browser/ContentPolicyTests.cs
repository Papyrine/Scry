/// <summary>
/// The gateway's content policy, seen from the one place it means anything: a browser that was sent
/// it. Every other browser test is the first half of the proof, that the app fits its own policy,
/// since a page that logs a refusal fails. This is the second half: that the policy refuses what
/// the app does not do.
/// </summary>
[Category("Browser")]
public class ContentPolicyTests :
    BrowserTests
{
    // begin-snippet: brindlePolicyBites
    [Test]
    public async Task AStyleOrAScriptWrittenIntoThePageIsRefused()
    {
        var page = await SignedIn("priya");
        var refusals = Refusals();

        // What text that got past the encoder would try: a style element and a style attribute to
        // hide the page, and a script of its own.
        var outcome = await page.EvaluateAsync<string[]>(
            """
            () => {
                const shell = document.querySelector('.shell');

                const style = document.createElement('style');
                style.textContent = '.shell { display: none }';
                document.head.append(style);

                shell.setAttribute('style', 'display: none');

                const script = document.createElement('script');
                script.textContent = 'window.planted = true';
                document.head.append(script);

                return [getComputedStyle(shell).display, String(window.planted === true)];
            }
            """);

        // The page is still there, the script did not run, and the browser said so three times.
        await Assert.That(outcome[0]).IsNotEqualTo("none");
        await Assert.That(outcome[1]).IsEqualTo("false");
        await Assertions.Expect(page.Locator(".shell")).ToBeVisibleAsync();

        var patience = Stopwatch.StartNew();
        while (refusals.Count < 3 &&
               patience.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50);
        }

        await Assert.That(refusals.Count(_ => _.Contains("style-src", StringComparison.Ordinal))).IsEqualTo(2);
        await Assert.That(refusals.Count(_ => _.Contains("script-src", StringComparison.Ordinal))).IsEqualTo(1);
    }
    // end-snippet
}
