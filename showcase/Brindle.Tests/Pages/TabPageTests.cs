using Bunit.TestDoubles;

/// <summary>A tab of the staff app is one person's, and its address says whose.</summary>
public class TabPageTests
{
    [Test]
    public async Task AnAddressThatNamesNobodyIsGivenTheNameOfWhoeverIsSignedIn()
    {
        await using var context = await PageHost.SignedIn("priya");
        var navigation = context.Services.GetRequiredService<BunitNavigationManager>();

        await Assert.That(navigation.Uri).IsEqualTo("http://localhost/?as=priya");

        // In place of the entry it was: going back does not stop here on the way.
        await Assert.That(navigation.History.Single().Options.ReplaceHistoryEntry).IsTrue();

        // And again wherever the app is sent to without it.
        navigation.NavigateTo("dashboard?lens=1");
        await Assert.That(navigation.Uri).IsEqualTo("http://localhost/dashboard?lens=1&as=priya");
    }

    [Test]
    public async Task FollowingALinkToSomebodyElseStartsThePageAgainAsThem()
    {
        await using var context = await PageHost.SignedIn("priya");
        var navigation = context.Services.GetRequiredService<BunitNavigationManager>();
        var session = context.Services.GetRequiredService<SessionState>();

        navigation.NavigateTo(session.As("marcus"));

        await Wait(() => navigation.History.First().Options.ForceLoad);
        await Assert.That(navigation.Uri).IsEqualTo("http://localhost/?as=marcus");

        // Chosen on the page, so he is who the browser is as well.
        var plain = await context.Services.GetRequiredService<SessionClient>().Current();
        await Assert.That(plain!.Login).IsEqualTo("marcus");
    }

    // begin-snippet: brindleTabLinksTest
    [Test]
    public async Task EveryLinkSaysWhoseTabItIsOn()
    {
        // Read from the source, since a link that forgets works until it is opened in another tab,
        // and then opens as somebody else.
        var web = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Brindle.Web");
        var links = Directory
            .EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .SelectMany(_ => Regex.Matches(File.ReadAllText(_), "href=\"(.*)").Select(link => $"{Path.GetFileName(_)}: {link.Groups[1].Value}"))
            .ToList();

        await Assert.That(links).IsNotEmpty();
        await Assert.That(links.Where(_ => !Regex.IsMatch(_, @"^\S+: (@Session\.|@TabCaller\.Address\(|https://)"))).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task TheSignInPageOpensThePortalAsItsCustomer()
    {
        await using var context = await PageHost.SignedIn("priya");

        var link = context.Render<Brindle.Web.Pages.SignIn>().Find("[data-testid='portal-link']");

        // Hers and not the tab's, and in a tab of its own.
        await Assert.That(link.GetAttribute("href")).IsEqualTo("/portal/?as=harriet");
        await Assert.That(link.GetAttribute("target")).IsEqualTo("_blank");
        await Assert.That(link.TextContent).IsEqualTo("Open the customer portal as Harriet Lowe");
    }

    [Test]
    [Arguments("?as=priya", "")]
    [Arguments("?lens=1&as=priya", "")]
    [Arguments("dashboard?as=priya", "dashboard")]
    [Arguments("dashboard?lens=1&as=priya", "dashboard")]
    public async Task TheRailMarksThePageOnScreenWhateverElseItsAddressSays(string address, string marked)
    {
        await using var context = await PageHost.SignedIn("priya");
        context.Services.GetRequiredService<NavigationManager>().NavigateTo(address);

        var rail = context.Render<NavRail>();

        var active = rail.FindAll("a.rail-link.active").Select(_ => _.GetAttribute("href")!);
        await Assert.That(active).IsEquivalentTo([$"{marked}?as=priya"]);
    }

    [Test]
    [Arguments("claims/1?as=marcus", "marcus", "http://localhost/claims/1?as=marcus")]
    [Arguments("claims/1?as=MARCUS", "marcus", "http://localhost/claims/1?as=marcus")]
    [Arguments("claims/1", "priya", "http://localhost/claims/1?as=priya")]
    [Arguments("claims/1?as=mallory", null, "http://localhost/claims/1")]
    [Arguments("claims/1?as=zo%C3%AB", null, "http://localhost/claims/1")]
    public async Task ATabOpensAsWhoeverItsAddressNames(string address, string? login, string shown)
    {
        // A browser in which an adjuster has signed in, and nobody else.
        var browser = new CookieJar((await SharedApp.Instance).Handler());
        var tab = new TabCaller();
        using var http = new HttpClient(new TabCallerHandler(tab) {InnerHandler = browser});
        http.BaseAddress = new("http://localhost/");
        var client = new SessionClient(http);
        await client.SignIn("priya");
        await using var context = new BunitContext();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(address);
        var scry = ScryClient.ForHttp(http, ApiHost.QueryRoute);

        var session = new SessionState(client, scry, new(new(scry)), navigation, tab);
        await session.Load();

        await Assert.That(session.Current?.Login).IsEqualTo(login);
        await Assert.That(navigation.Uri).IsEqualTo(shown);

        // Whoever the tab is, the browser is still the adjuster's.
        tab.Login = null;
        await Assert.That((await client.Current())!.Login).IsEqualTo("priya");
    }

    static async Task Wait(Func<bool> until)
    {
        for (var tries = 0; !until() && tries < 200; tries++)
        {
            await Task.Delay(25);
        }

        await Assert.That(until()).IsTrue();
    }
}
