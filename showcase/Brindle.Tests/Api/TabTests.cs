using Scry.Linq;

/// <summary>
/// Several people signed in to one browser. A <see cref="CookieJar"/> is the browser, and each client
/// over it is a tab.
/// </summary>
public class TabTests
{
    // begin-snippet: brindleTabsTest
    [Test]
    public async Task TwoTabsOfOneBrowserAreTwoPeople()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        await new SessionClient(Tab(browser)).SignIn("priya");
        await new SessionClient(Tab(browser)).SignIn("marcus");

        // Every cookie goes with every request. Which of them it is made with is what the tab says.
        var adjuster = await Claims(Tab(browser, "priya"));
        var supervisor = await Claims(Tab(browser, "marcus"));

        await Assert.That(adjuster).IsEqualTo(await Claims((await app.As("priya")).Http));
        await Assert.That(supervisor).IsEqualTo(await Claims((await app.As("marcus")).Http));
        await Assert.That(adjuster).IsLessThan(supervisor);
    }

    [Test]
    public async Task NamingSomeoneWhoHasNotSignedInIsRefused()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        await new SessionClient(Tab(browser)).SignIn("marcus");

        // The name chooses a sign-in and is not one. Nor is it answered as whoever else is here.
        var tab = Tab(browser, "olive");
        await Assert.That(await new SessionClient(tab).Current()).IsNull();
        var refused = await Assert.ThrowsAsync<ScryRequestException>(() => Claims(tab));
        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }
    // end-snippet

    [Test]
    public async Task ARequestThatNamesNobodyIsWhoeverLastChoseWhoToBe()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        var plain = new SessionClient(Tab(browser));
        await plain.SignIn("priya");

        // A link that names somebody signs in a tab, and the browser is still who it was.
        await plain.SignInToTab("dana");
        await Assert.That((await plain.Current())!.Login).IsEqualTo("priya");
        await Assert.That((await new SessionClient(Tab(browser, "dana")).Current())!.Login).IsEqualTo("dana");

        // Choosing somebody is the browser's sign-in as well as the tab's.
        await plain.SignIn("felix");
        await Assert.That((await plain.Current())!.Login).IsEqualTo("felix");
    }

    [Test]
    public async Task ATabToldWhoItIsCanNameThemFromThenOn()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        var plain = new SessionClient(Tab(browser));
        await plain.SignIn("priya");

        // Her own cookie gone and the browser's still good, as where hers ran out first.
        browser.Held.GetCookies(new("http://localhost/"))[$"{Brindle.Server.BrindleServer.SessionCookie}-priya"]!.Expired = true;
        await Assert.That(await new SessionClient(Tab(browser, "priya")).Current()).IsNull();

        await Assert.That((await plain.Current())!.Login).IsEqualTo("priya");

        await Assert.That((await new SessionClient(Tab(browser, "priya")).Current())!.Login).IsEqualTo("priya");
    }

    [Test]
    public async Task AnAgentIsGivenNoCookie()
    {
        var app = await SharedApp.Instance;
        using var http = app.Agent();

        using var response = await http.GetAsync("api/session");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Headers.Contains("Set-Cookie")).IsFalse();
    }

    [Test]
    public async Task ATabIsNotSignedInAsANameNobodyHas()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());

        await Assert.That(await new SessionClient(Tab(browser)).SignInToTab("mallory")).IsNull();

        // A name no header could hold as it is, and no cookie could be called.
        await Assert.That(await new SessionClient(Tab(browser, "zoë; x=1")).Current()).IsNull();
    }

    [Test]
    public async Task SigningOutIsOnePersons()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        await new SessionClient(Tab(browser)).SignIn("priya");
        await new SessionClient(Tab(browser)).SignIn("marcus");

        await new SessionClient(Tab(browser, "marcus")).SignOut();

        await Assert.That(await new SessionClient(Tab(browser, "marcus")).Current()).IsNull();
        await Assert.That((await new SessionClient(Tab(browser, "priya")).Current())!.Login).IsEqualTo("priya");

        // And the browser is nobody's, so that an address naming nobody offers the choice, and does
        // not open as whoever is left.
        await Assert.That(await new SessionClient(Tab(browser)).Current()).IsNull();
    }

    [Test]
    public async Task EverybodyAtOnceIsNotTooMuchToSend()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        var client = new SessionClient(Tab(browser));
        foreach (var persona in await client.Personas())
        {
            await client.SignIn(persona.Login);
        }

        // Every request carries every one of them. A node refuses a request with more than 32 KB of headers.
        await Assert.That(browser.Held.GetCookieHeader(new("http://localhost/")).Length).IsLessThan(8 * 1024);
    }

    [Test]
    public async Task ASignInIsReadFromAnAddressWhereThereIsNoHeaderToReadItFrom()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        await new SessionClient(Tab(browser)).SignIn("priya");
        await new SessionClient(Tab(browser)).SignIn("marcus");

        // As a socket's opening request says it.
        var address = new TabCaller {Login = "priya"}.Address("api/session");
        var session = await Tab(browser).GetFromJsonAsync<Session>(address);

        await Assert.That(session!.Login).IsEqualTo("priya");
    }

    [Test]
    public async Task ALinkToTheExplorerMakesTheBrowserThePersonItNames()
    {
        var app = await SharedApp.Instance;
        var browser = new CookieJar(app.Handler());
        var plain = Tab(browser);
        await new SessionClient(plain).SignIn("harriet");

        using var handed = await plain.GetAsync($"{ApiHost.ExplorerRoute}/?as=marcus&other=1");

        // Sent on to the page itself, whose own requests name nobody and are now his.
        await Assert.That(handed.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(handed.Headers.Location!.ToString()).IsEqualTo($"{ApiHost.ExplorerRoute}/?other=1");
        using var page = await plain.GetAsync(handed.Headers.Location);
        await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.OK);

        // A name nobody has is no way in, and leaves the browser as it was.
        using var refused = await plain.GetAsync($"{ApiHost.ExplorerRoute}/?as=mallory");
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That((await new SessionClient(plain).Current())!.Login).IsEqualTo("marcus");
    }

    // Every path is under the root, "//elsewhere.example/" with the rest, and a browser takes that one
    // for another site's address.
    [Test]
    public async Task ALinkIsNeverSentOnToAnotherSite()
    {
        var shared = await SharedApp.Instance;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration[$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] =
            shared.Services.GetRequiredService<IConfiguration>().GetConnectionString(BrindleDatabase.ConnectionName);
        Brindle.Server.BrindleServer.AddBrindleSignIn(builder);
        await using var app = builder.Build();
        Brindle.Server.HandOver.UseHandOver(app, "/");
        await app.StartAsync();
        using var http = app.GetTestClient();

        using var handed = await http.GetAsync("http://localhost/?as=marcus&other=1");
        await Assert.That(handed.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(handed.Headers.Location!.ToString()).IsEqualTo("/?other=1");

        // Nor does it sign anybody in.
        using var away = await http.GetAsync("http://localhost//elsewhere.example/?as=marcus&other=1");
        await Assert.That(away.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(away.Headers.Contains("Set-Cookie")).IsFalse();
    }

    // The client's names are constants of its own, since no client references the server.
    [Test]
    public async Task BothSidesCallItTheSame()
    {
        await Assert.That(TabCaller.Header).IsEqualTo(Brindle.Server.TabSignIn.Header);
        await Assert.That(TabCaller.Parameter).IsEqualTo(Brindle.Server.TabSignIn.Parameter);
    }

    static HttpClient Tab(CookieJar browser, string? login = null) =>
        new(
            new TabCallerHandler(new() {Login = login})
            {
                InnerHandler = browser
            })
        {
            BaseAddress = new("http://localhost/")
        };

    static Task<int> Claims(HttpClient http) =>
        new ScryQuery(ScryClient.ForHttp(http, ApiHost.QueryRoute)).Claim.CountAsync();
}
