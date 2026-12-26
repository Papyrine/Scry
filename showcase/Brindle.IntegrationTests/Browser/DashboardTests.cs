/// <summary>
/// The dashboard in a real browser, through the gateway and under its content policy: reached the
/// way a person reaches it, and counted the way the network sees it.
/// </summary>
[Category("Browser")]
public class DashboardTests :
    BrowserTests
{
    // begin-snippet: brindleDashboardJourney
    [Test]
    public async Task TheDashboardIsOneRequestAndItsFiguresAreTheBoards()
    {
        var page = await SignedIn("marcus");
        var board = await page.Locator("[data-testid='board-count']").InnerTextAsync();
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            var path = new Uri(request.Url).AbsolutePath;
            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                asked.Enqueue($"{request.Method} {path}");
            }
        };

        await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
        await DashboardLoaded(page);

        // Four figures, three breakdowns, a feed that is not a table and a list made of two
        // sources. The network saw one request.
        string[] expected = [$"POST {Routes.Query}/batch"];
        await Assert.That(asked).IsEquivalentTo(expected);

        // And the headline is the workboard's own count, reached another way.
        var open = await page.Locator("[data-testid='total-open']").InnerTextAsync();
        await Assert.That(board).IsEqualTo($"{open.Trim()} open");
        await Assertions.Expect(page.Locator("[data-testid='regions'] tbody tr")).ToHaveCountAsync(4);
        await Assertions.Expect(page.Locator("[data-testid='catastrophes'] .feed-item")).ToHaveCountAsync(4);
    }
    // end-snippet

    [Test]
    public async Task AnAdjustersDashboardIsTheirRegionsAndNoOther()
    {
        var page = await SignedIn("priya", "dashboard");
        await DashboardLoaded(page);

        // The same page and the same request as a supervisor's. The view has a line for each
        // region, and the policy on it leaves an adjuster theirs.
        await Assertions.Expect(page.Locator("[data-testid='total-open']")).ToHaveTextAsync("5");
        var regions = page.Locator("[data-testid='regions'] tbody tr");
        await Assertions.Expect(regions).ToHaveCountAsync(1);
        await Assertions.Expect(regions).ToContainTextAsync("North");
    }

    [Test]
    public async Task ABarIsDrawnAsLongAsItsFigureUnderTheContentPolicy()
    {
        // No inline style is allowed through, and a console error would fail this test. The bars
        // are drawn all the same, and the longest is the widest.
        var page = await SignedIn("marcus", "dashboard");
        await DashboardLoaded(page);

        var widths = await page
            .Locator("[data-testid='losses'] .bar-fill")
            .EvaluateAllAsync<double[]>("bars => bars.map(bar => bar.getBoundingClientRect().width)");

        await Assert.That(widths.Length).IsGreaterThan(2);
        await Assert.That(widths[0]).IsEqualTo(140);
        await Assert.That(widths[^1]).IsGreaterThan(0);
        await Assert.That(widths[^1]).IsLessThan(140);
    }

    [Test]
    public async Task SomethingOnTheFeedOpensItsClaim()
    {
        var page = await SignedIn("marcus", "dashboard");
        await DashboardLoaded(page);

        var first = page.Locator("[data-testid='latest'] .feed-item a").First;
        var number = await first.InnerTextAsync();
        await first.ClickAsync();
        await ClaimLoaded(page);

        await Assertions.Expect(page.Locator("[data-testid='claim'] .mono").First).ToHaveTextAsync(number);
    }

    [Test]
    public async Task ACustomerIsNotShownTheWayAndIsToldWhatThePageIsFor()
    {
        var page = await SignedIn("harriet");
        await Assertions.Expect(page.Locator("[data-testid='nav-dashboard']")).ToHaveCountAsync(0);

        var asked = 0;
        page.Request += (_, request) =>
        {
            if (new Uri(request.Url).AbsolutePath.StartsWith(Routes.Query, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref asked);
            }
        };

        // The address is no secret. Typed in, it opens a page that asks the server nothing.
        await page.EvaluateAsync("() => { history.pushState(null, '', 'dashboard'); dispatchEvent(new PopStateEvent('popstate')); }");

        await Assertions.Expect(page.Locator("[data-testid='staff-only']")).ToBeVisibleAsync(timeout: slow);
        await Assert.That(asked).IsEqualTo(0);
    }
}
