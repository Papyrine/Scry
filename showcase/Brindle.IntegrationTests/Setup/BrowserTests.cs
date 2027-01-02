/// <summary>A headless Chromium, shared by every browser test in the run.</summary>
public sealed class Browsers :
    IAsyncInitializer,
    IAsyncDisposable
{
    IPlaywright playwright = null!;

    public IBrowser Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        playwright = await Playwright.CreateAsync();

        // How long an assertion about a page waits where it names no time of its own. Playwright's five
        // seconds suit a machine with little else to do. Several tests run at once here, each with a
        // browser and some with six hosts starting, and on an agent that busy a page that had just
        // written has waited more than five seconds to read itself back. One that never shows what it
        // should still fails, only later.
        Assertions.SetDefaultExpectTimeout(30_000);

        // Grayscale text in place of Chromium's LCD antialiasing, whose colour fringing is not the
        // same from one browser session to the next. Nobody reads a screenshot for subpixel fidelity,
        // and a baseline has to reproduce.
        Browser = await playwright.Chromium.LaunchAsync(
            args: ["--disable-lcd-text"]);
    }

    public async ValueTask DisposeAsync()
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        // ReSharper disable once ConditionalAccessQualifierIsNonNullableAccordingToAPIContract
        playwright?.Dispose();
    }
}

/// <summary>
/// What every test that drives the staff app shares: the running topology, a browser, pages whose
/// clock is the seed's, and the rule that a page which logged an error has failed whatever else it did.
/// </summary>
public abstract class BrowserTests
{
    // Its nodes answer only what Brindle's clients were recorded asking, so a page with a query
    // nobody recorded fails its test.
    [ClassDataSource<ListedTopology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    /// <summary>The topology this class drives: the one every reading test shares, unless it writes.</summary>
    protected virtual Topology Running => Topology;

    [ClassDataSource<Browsers>(Shared = SharedType.PerTestSession)]
    public required Browsers Browsers { get; init; }

    // Each test runs on an instance of its own, so these are only ever the one test's. Written from
    // Playwright's threads, hence the concurrent collections.
    readonly ConcurrentQueue<string> console = new();
    readonly ConcurrentQueue<string> refused = new();
    readonly ConcurrentBag<IBrowserContext> contexts = [];
    readonly DateTimeOffset began = DateTimeOffset.UtcNow;
    volatile bool refusing;
    volatile bool refusedCommands;

    /// <summary>
    /// How long, in milliseconds, to wait for anything that follows the app starting: downloading
    /// and starting the WebAssembly runtime is the slow part of a cold load.
    /// </summary>
    protected const int slow = 90_000;

    /// <summary>The size a desk's screen is taken to be. Layout is what a screenshot is of, so it is fixed.</summary>
    protected static ViewportSize Desktop { get; } = new()
    {
        Width = 1280,
        Height = 800
    };

    /// <summary>The size a phone's screen is taken to be, held upright.</summary>
    protected const int PhoneWidth = 375;

    /// <summary>
    /// Turns a page into a phone's and says how wide the document then is and how wide the page's
    /// own content is: a page that fits has a document no wider than the phone.
    /// </summary>
    protected static async Task<(int Document, int Content)> OnAPhone(IPage page, string content)
    {
        await page.SetViewportSizeAsync(PhoneWidth, 812);
        var document = await page.EvaluateAsync<int>("document.documentElement.scrollWidth");
        var width = await page.Locator(content).First.EvaluateAsync<double>("_ => _.getBoundingClientRect().width");
        return (document, (int) width);
    }

    /// <summary>
    /// For the one test that asks a browser to refuse something. From here on, what the page's
    /// content policy refuses is kept here and is not held against the test.
    /// </summary>
    protected ConcurrentQueue<string> Refusals()
    {
        refusing = true;
        return refused;
    }

    /// <summary>
    /// For a test that sends a command the server will refuse. The browser's own line about that
    /// response is then not held against the test; anything else it logs still is.
    /// </summary>
    protected void ExpectARefusedCommand() =>
        refusedCommands = true;

    /// <summary>
    /// A page with storage of its own, nobody signed in, at the app's first screen.
    /// </summary>
    /// <param name="path">Where to open it, relative to the gateway.</param>
    // begin-snippet: brindleBrowserPage
    protected async Task<IPage> Open(string path = "")
    {
        var context = await Browsers.Browser.NewContextAsync(
            viewportSize: Desktop,
            locale: "en-GB",
            timezoneId: "UTC");
        var page = await Watched(context);
        await page.GotoAsync($"{Running.Url}/{path}");

        await page.Locator(".signin, .shell").First.WaitForAsync(timeout: slow);
        return page;
    }
    // end-snippet

    /// <summary>
    /// A page in that context whose clock is the seed's, and whose console is held against the test.
    /// </summary>
    protected async Task<IPage> Watched(IBrowserContext context)
    {
        contexts.Add(context);

        // The page's clock is the moment the seed was written at: a promise that was nine days away
        // then reads as nine days away on every run. Timers still run.
        //
        // Pinning it puts a stand-in where the browser says what it has fetched, and the stand-in says
        // that was nothing. The app reads that record to say how large it is, so the browser's own is
        // kept from before and put back after.
        await context.AddInitScriptAsync("window.unpinned = performance;");
        await context.Clock.SetFixedTimeAsync(Seed.ReferenceTime.UtcDateTime);
        await context.AddInitScriptAsync("performance.getEntriesByType = type => unpinned.getEntriesByType(type);");

        var page = await context.NewPageAsync();
        Watch(page);
        return page;
    }

    /// <summary>Another tab of the same browser, with the same sign-ins and storage, at that address.</summary>
    protected async Task<IPage> Beside(IPage page, string path)
    {
        var tab = await page.Context.NewPageAsync();
        Watch(tab);
        await tab.GotoAsync($"{Running.Url}/{path}");
        return tab;
    }

    /// <summary>Holds what a page logs against the test, for a page the browser opened by itself too.</summary>
    protected void Watch(IPage page)
    {
        page.Console += (_, message) =>
        {
            // A Debug build of the staff app asks for hot-reload settings that only dotnet watch
            // serves. It is not the app's own request, and a Release build does not make it.
            if (message.Type != "error" ||
                message.Location.Contains("/_framework/dotnet-browser-tools/", StringComparison.Ordinal))
            {
                return;
            }

            // A command the server refuses is answered with a 400 or a 409, which a browser logs
            // as an error whatever the page then does with it.
            if (refusedCommands &&
                message.Location.Contains("/api/query/command:", StringComparison.Ordinal))
            {
                return;
            }

            if (refusing &&
                message.Text.Contains("Content Security Policy", StringComparison.Ordinal))
            {
                refused.Enqueue(message.Text);
                return;
            }

            console.Enqueue($"{message.Text} ({message.Location})");
        };
        page.PageError += (_, error) => console.Enqueue(error);
    }

    /// <summary>A page signed in as that persona, with their first screen loaded.</summary>
    protected async Task<IPage> SignedIn(string login, string path = "")
    {
        var page = await Open(path);
        await page.Locator($"[data-persona='{login}']").ClickAsync();

        // Whichever page the address is for, answered and drawn.
        await page
            .Locator("[data-testid='workboard'] .row, [data-testid='board-empty'], [data-testid='totals'], [data-testid='staff-only']")
            .First
            .WaitForAsync(timeout: slow);
        return page;
    }

    /// <summary>
    /// Waits for the workboard to have been answered and drawn, with rows or with none. The count
    /// beside the heading arrives with the answer, and the list draws its rows a moment after.
    /// </summary>
    protected static Task Loaded(IPage page) =>
        page
            .Locator("[data-testid='workboard'] .row, [data-testid='board-empty']")
            .First
            .WaitForAsync(timeout: slow);

    /// <summary>
    /// Opens a claim the way a person does, from its row on the workboard, and waits for its page.
    /// </summary>
    /// <param name="summary">What happened, which is how a story in the seed is known.</param>
    protected static async Task OpenClaim(IPage page, string summary)
    {
        await page.Locator("[data-testid='workboard'] .row", hasText: summary).Locator("a").ClickAsync();
        await ClaimLoaded(page);
    }

    /// <summary>Waits for a claim's page to have been answered with a claim.</summary>
    protected static Task ClaimLoaded(IPage page) =>
        page.Locator("[data-testid='claim']").WaitForAsync(timeout: slow);

    /// <summary>Waits for the dashboard to have been answered and drawn.</summary>
    protected static Task DashboardLoaded(IPage page) =>
        page.Locator("[data-testid='totals']").WaitForAsync(timeout: slow);

    /// <summary>Signs in as someone else from the menu, which starts the page again where it is.</summary>
    protected static async Task SwitchTo(IPage page, string name)
    {
        await page.Locator(".persona-button").ClickAsync();
        await page.Locator(".persona-item", hasText: name).ClickAsync();
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync(name, timeout: slow);
    }

    /// <param name="whole">
    /// The page from top to bottom, for one whose point is how much is on it, and not only what a
    /// screen shows of it.
    /// </param>
    /// <param name="wider">How much wider than the usual screen, for a page with the Lens's panel beside it.</param>
    /// <param name="masked">What to paint over: something on the page that no two databases agree on.</param>
    protected static async Task<byte[]> Capture(IPage page, bool whole = false, int? wider = null, string? masked = null)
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

        // Every query the page holds open answered, so that the chip which says so reads the same
        // in every picture. Nobody signed in holds none, and a page that is not the staff app's
        // has no such chip.
        if (await page.Locator("[data-testid='live']").CountAsync() > 0)
        {
            await Assertions.Expect(page.Locator("[data-testid='live'][data-state='Live']")).ToBeVisibleAsync(timeout: slow);
        }

        // The sidecar's button, which is there with the Lens on, comes a moment after the page and is
        // put in its corner by a stylesheet that comes after that.
        if (await page.Locator(".shell.lens-on").CountAsync() > 0)
        {
            await Assertions.Expect(page.Locator("[data-testid='sidecar-toggle']")).ToHaveCSSAsync("position", "fixed", timeout: slow);
        }

        // What the app is and what it costs, at the foot of the rail, are true of one build and one run,
        // so a picture is given the same words for them every time. Once they are all there: a line that
        // came later would move the rest.
        if (await page.Locator("[data-testid='app-figures']").CountAsync() > 0)
        {
            await Assertions.Expect(page.Locator("[data-testid='app-payload']")).ToBeVisibleAsync(timeout: slow);
            await page.EvaluateAsync(
                """
                () => {
                    const say = (name, text) => document.querySelector(`[data-testid='${name}']`).textContent = text;
                    say('app-version', 'v1.0.0+1a2b3c4');
                    say('app-memory', '4.8 MB RAM (69.7 MB peak)');
                    say('app-payload', '3.0 MB zipped · 8.7 MB unzipped');
                }
                """);
        }

        // Nothing moving, and no caret: a capture taken mid-transition is a different picture each time.
        await page.EvaluateAsync("() => document.fonts.ready");
        return await page.ScreenshotAsync(
            animations: ScreenshotAnimations.Disabled,
            caret: ScreenshotCaret.Hide,
            mask: masked is null ? null : [page.Locator(masked)],
            maskColor: "#8a8f98");
    }

    [After(Test)]
    public async Task EndTest()
    {
        while (contexts.TryTake(out var context))
        {
            try
            {
                await context.CloseAsync();
            }
            catch (PlaywrightException)
            {
                // A context whose browser is going away. Not a failure of the test that just ran.
            }
        }

        if (TestContext.Current?.Execution.Result?.State == TestState.Failed)
        {
            // Already failed, and for a reason of its own. What the page logged is usually why.
            foreach (var line in console)
            {
                TestContext.Current.Output.WriteLine($"Browser: {line}");
            }

            foreach (var line in Unlisted())
            {
                TestContext.Current.Output.WriteLine($"Node: {line}");
            }

            return;
        }

        // An error in the console is a failure, whatever else the test saw: a refused script, a
        // missing file, an exception out of the app. Nothing here expects one.
        await Assert.That(console).IsEmpty();

        await Assert.That(string.Join(Environment.NewLine, Unlisted())).IsEqualTo("");
    }

    // begin-snippet: brindleUnlistedInABrowser
    // What the nodes were asked since the test began that is not on their list. A query refused over
    // HTTP is an error in the browser's console too. One held open over the hub's socket is not, and
    // the page goes on without it, so the nodes are the only ones who can say. Tests that share a
    // topology run at once: what one of them asked for may be said by another.
    IReadOnlyList<string> Unlisted() =>
    [
        .. Running
            .Nodes
            .SelectMany(_ => _.OutputSince(began).Split(Environment.NewLine))
            .Where(_ => _.Contains("is not a trusted query", StringComparison.Ordinal))
            .Select(_ => _.Trim())
            .Distinct()
    ];
    // end-snippet
}
