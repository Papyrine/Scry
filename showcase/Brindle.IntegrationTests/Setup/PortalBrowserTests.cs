/// <summary>
/// What every test that drives the customer portal shares. The portal is the one part of Brindle
/// built with Node, by this project's build; where that was left out the tests say so and are
/// skipped, except on a build server, where leaving it out is a mistake.
/// </summary>
public abstract class PortalBrowserTests :
    BrowserTests
{
    [Before(Test)]
    public void ThePortalWasBuilt()
    {
        if (Builds.PortalBuilt)
        {
            return;
        }

        var missing = $"The customer portal has not been built: {Builds.Portal} has no index.html. Build this project without -p:BrindlePortal=false.";
        if (Environment.GetEnvironmentVariable("CI") is not null)
        {
            throw new InvalidOperationException(missing);
        }

        Skip.Test(missing);
    }

    /// <summary>The portal, with nobody signed in.</summary>
    /// <param name="path">What follows <c>/portal/</c>: a query, a fragment, or both.</param>
    protected async Task<IPage> Portal(string path = "")
    {
        var page = await Open($"portal/{path}");
        await page.Locator("body[data-ready='true']").WaitForAsync(timeout: slow);
        return page;
    }

    /// <summary>The portal, signed in as that customer, at the page the address names.</summary>
    // begin-snippet: brindlePortalBrowserPage
    protected async Task<IPage> Customer(string login, string path = "")
    {
        var page = await Portal(path);
        await page.Locator($"[data-testid='customer'][data-login='{login}']").ClickAsync();
        await page.Locator("[data-testid='who']").WaitForAsync(timeout: slow);

        // Off the page: the pointer is where the customer's card was, and whatever is drawn there
        // next would be drawn as hovered over.
        await page.Mouse.MoveAsync(0, 0);
        return page;
    }
    // end-snippet

    /// <summary>Waits for a claim's page to have been answered and drawn.</summary>
    protected static Task FileLoaded(IPage page) =>
        page.Locator("[data-testid='claim-file'][data-ready='true']").WaitForAsync(timeout: slow);

    /// <summary>Waits for the list of claims and the policies under it.</summary>
    protected static async Task ListLoaded(IPage page)
    {
        await page.Locator("[data-testid='claims'][data-ready='true']").WaitForAsync(timeout: slow);
        await page.Locator("[data-testid='policies'][data-ready='true']").WaitForAsync(timeout: slow);
    }

    /// <summary>A story's claim, found in the database and not by asking the API for it.</summary>
    protected Task<int> Claim(string summary, int claimed) =>
        Running.Scalar<int>($"SELECT Id FROM Claims WHERE Summary = '{summary}' AND ClaimedAmount = {claimed}");

    /// <summary>Every request the page makes of Scry from here on, as its method and path.</summary>
    protected static List<string> Asked(IPage page)
    {
        var asked = new List<string>();
        page.Request += (_, request) =>
        {
            var address = new Uri(request.Url);
            if (address.AbsolutePath.StartsWith(Routes.Query, StringComparison.Ordinal))
            {
                lock (asked)
                {
                    asked.Add($"{request.Method} {address.AbsolutePath}");
                }
            }
        };
        return asked;
    }
}
