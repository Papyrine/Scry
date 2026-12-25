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
    [ClassDataSource<Topology>(Shared = SharedType.PerTestSession)]
    public required Topology Topology { get; init; }

    [ClassDataSource<Browsers>(Shared = SharedType.PerTestSession)]
    public required Browsers Browsers { get; init; }

    // Each test runs on an instance of its own, so these are only ever the one test's. Written from
    // Playwright's threads, hence the concurrent collections.
    readonly ConcurrentQueue<string> console = new();
    readonly ConcurrentQueue<string> refused = new();
    readonly ConcurrentBag<IBrowserContext> contexts = [];
    volatile bool refusing;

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
        contexts.Add(context);

        // The page's clock is the moment the seed was written at: a promise that was nine days away
        // then reads as nine days away on every run. Timers still run.
        await context.Clock.SetFixedTimeAsync(Seed.ReferenceTime.UtcDateTime);

        var page = await context.NewPageAsync();
        page.Console += (_, message) =>
        {
            // A Debug build of the staff app asks for hot-reload settings that only dotnet watch
            // serves. It is not the app's own request, and a Release build does not make it.
            if (message.Type != "error" ||
                message.Location.Contains("/_framework/dotnet-browser-tools/", StringComparison.Ordinal))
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

        await page.GotoAsync($"{Topology.Url}/{path}");

        await page.Locator(".signin, .shell").First.WaitForAsync(timeout: slow);
        return page;
    }
    // end-snippet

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

            return;
        }

        // An error in the console is a failure, whatever else the test saw: a refused script, a
        // missing file, an exception out of the app. Nothing here expects one.
        await Assert.That(console).IsEmpty();
    }
}
