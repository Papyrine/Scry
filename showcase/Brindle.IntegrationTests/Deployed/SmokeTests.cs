/// <summary>
/// A deployment, asked the first things a person would ask of it. Skipped unless
/// <c>BRINDLE_SMOKE_URL</c> names a gateway, which is what the deployment workflow does once it has
/// deployed: nothing here starts a host, and nothing here writes.
/// </summary>
/// <remarks>
/// A deployment that nobody has used for a while has stopped its containers and paused its
/// databases, so the first request waits for both to start. That is why every wait here is long.
/// </remarks>
[Category("Deployed")]
public class SmokeTests
{
    // A container starting and a database resuming, one after the other, with room to spare.
    const int waking = 240_000;

    [ClassDataSource<Browsers>(Shared = SharedType.PerTestSession)]
    public required Browsers Browsers { get; init; }

    static string Url()
    {
        if (Environment.GetEnvironmentVariable("BRINDLE_SMOKE_URL") is {Length: > 0} url)
        {
            return url.TrimEnd('/');
        }

        Skip.Test("BRINDLE_SMOKE_URL names no deployment to ask");
        return "";
    }

    [Test]
    public async Task TheGatewayIsUpAndANodeBehindItAnswers()
    {
        var url = Url();
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(waking)
        };

        using var live = await client.GetAsync($"{url}/health/live");
        await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);

        // Who may sign in is read from the claims database by a node, so an answer here is the
        // gateway, a node, its identity and the database all working.
        using var personas = await client.GetAsync($"{url}/api/personas");
        await Assert.That(personas.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(personas.Headers.Contains("Brindle-Node")).IsTrue();
    }

    // begin-snippet: brindleSmokeTest
    [Test]
    public async Task AnAdjusterSignsInAndIsShownTheirBoard()
    {
        var url = Url();
        var context = await Browsers.Browser.NewContextAsync(
            locale: "en-GB",
            timezoneId: "UTC");
        await using var closing = context;
        var page = await context.NewPageAsync();
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);

        await page.GotoAsync(url, timeout: waking);

        // A deployment is a desk anyone can reach, and its sign-in page says that it is shared.
        await Assertions.Expect(page.Locator("[data-testid='shared-notice']")).ToBeVisibleAsync(timeout: waking);
        await page.Locator("[data-persona='priya']").ClickAsync(timeout: waking);

        // The seed's own claims, dated from the day the migrator ran. How many are still open
        // depends on what has been done to the deployment since, so one is enough.
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard", timeout: waking);
        await page.Locator("[data-testid='workboard'] .row").First.WaitForAsync(timeout: waking);
        await Assert.That(errors).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task TheCustomerPortalIsServedBesideTheStaffApp()
    {
        var url = Url();
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromMilliseconds(waking)
        };

        using var portal = await client.GetAsync($"{url}/portal/");
        await Assert.That(portal.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(portal.Content.Headers.ContentType?.MediaType).IsEqualTo("text/html");
    }
}
