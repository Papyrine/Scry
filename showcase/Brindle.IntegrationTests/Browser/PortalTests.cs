/// <summary>
/// The customer portal, through the gateway, in a browser: a TypeScript front end over the same API
/// the staff app uses, signed in as a customer. The two pictures here are the ones its docs show.
/// </summary>
[Category("Browser")]
public class PortalTests :
    PortalBrowserTests
{
    [Test]
    public async Task ACustomerIsOfferedOnlyCustomersToSignInAs()
    {
        var page = await Portal();

        // The staff and the repair firms sign in at the desk, not here.
        await Assertions.Expect(page.Locator("[data-testid='customer']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-testid='customer']")).ToContainTextAsync("Harriet Lowe");
    }

    // begin-snippet: brindlePortalInTheBrowser
    [Test]
    public async Task PortalClaims()
    {
        var page = await Customer("harriet");
        await ListLoaded(page);

        // Her three claims and her two policies, out of every customer's: nothing the page asked
        // said whose it wanted.
        await Assertions.Expect(page.Locator("[data-testid='claim']")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator("[data-testid='policy']")).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("[data-testid='claims']")).ToContainTextAsync("Roof tiles lifted in overnight gale");

        await Verify(await Capture(page), "png");
    }
    // end-snippet

    [Test]
    public async Task PortalClaimWithTheLensOn()
    {
        var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
        var page = await Customer("harriet", $"?lens=1#/claims/{roof}");
        await FileLoaded(page);

        await Assertions.Expect(page.Locator("[data-testid='number']")).ToHaveTextAsync(new Regex("^BR-"));
        await Assertions.Expect(page.Locator("[data-testid='status']")).ToHaveTextAsync("Being assessed");
        await Assertions.Expect(page.Locator("[data-testid='handler']")).ToHaveTextAsync("Priya Nair");
        await Assertions.Expect(page.Locator("[data-testid='job']")).ToContainTextAsync("Strip and re-tile rear roof slope");

        // Two photos and a quote, the photos drawn from the bytes that came with their rows.
        await Assertions.Expect(page.Locator("[data-testid='file']")).ToHaveCountAsync(3);
        await Assertions.Expect(page.Locator("[data-testid='file'] img")).ToHaveCountAsync(2);

        // Everything the page asked, said in the panel beside it: one batch and one held query.
        var exchanges = page.Locator("[data-testid='exchange']");
        await Assertions.Expect(exchanges).ToHaveCountAsync(2);
        await Assertions.Expect(page.Locator("[data-testid='exchange'][data-kind='batch']")).ToContainTextAsync("5 queries in one round trip");
        await Assertions.Expect(page.Locator("[data-testid='exchange'][data-kind='batch']")).ToContainTextAsync("200");
        await Assertions.Expect(page.Locator("[data-testid='exchange'][data-kind='live']")).ToContainTextAsync("200");

        await Verify(await Capture(page, whole: true), "png");
    }

    [Test]
    public async Task EveryPageHasItsOwnTitleAndStartsAtItsHeading()
    {
        var page = await Customer("harriet");
        await ListLoaded(page);
        await Assertions.Expect(page).ToHaveTitleAsync("Your claims · Brindle Mutual");

        await page.Locator("[data-testid='claim']").First.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await FileLoaded(page);
        await Assertions.Expect(page).ToHaveTitleAsync(new Regex("^BR-.+ · Brindle Mutual$"));
        await Assertions.Expect(page.Locator("h1")).ToBeFocusedAsync();

        // From the bar above the page, which is there on every one of them.
        await page.Locator(".brand").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await ListLoaded(page);
        await Assertions.Expect(page.Locator("h1")).ToBeFocusedAsync();

        await page.Locator("[data-testid='lodge']").ClickAsync();
        await Assertions.Expect(page).ToHaveTitleAsync("Make a claim · Brindle Mutual");
        await Assertions.Expect(page.Locator("h1")).ToBeFocusedAsync();
    }

    // begin-snippet: brindlePortalRoundTrips
    [Test]
    public async Task AClaimsPageIsOneRoundTripAndOneHeldQuery()
    {
        var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
        var page = await Customer("harriet");
        await ListLoaded(page);
        var asked = Asked(page);

        // The page reads itself, and then holds the query that tells it when to read again.
        var held = page.WaitForRequestAsync(new Regex("/subscribe$"));
        await page.Locator("[data-testid='claim']", hasText: "Roof tiles lifted in overnight gale").ClickAsync();
        await FileLoaded(page);
        await held;
        await Assertions.Expect(page).ToHaveURLAsync(new Regex($"#/claims/{roof}$"));

        string[] expected = [$"GET {Routes.Query}/batch", $"POST {Routes.Query}/subscribe"];
        await Assert.That(asked.Order()).IsEquivalentTo(expected);
    }
    // end-snippet

    [Test]
    public async Task SomebodyElsesClaimIsNoClaimAtAll()
    {
        // Celia's kitchen, by its key in the address. The page asks exactly what it asks for one of
        // Harriet's own, and the server has no such row for her.
        var kitchen = await Claim("Kitchen fire from chip pan", 18500);
        var page = await Customer("harriet", $"#/claims/{kitchen}");
        await FileLoaded(page);

        await Assertions.Expect(page.Locator("[data-testid='no-claim']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-testid='number']")).ToHaveCountAsync(0);
    }

    // begin-snippet: brindlePortalDownloadTest
    [Test]
    public async Task AFileIsFetchedWhenItIsAskedFor()
    {
        var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
        var page = await Customer("harriet", $"#/claims/{roof}");
        await FileLoaded(page);
        var asked = Asked(page);

        var photo = page.Locator("[data-testid='file']").First;
        var saving = page.WaitForDownloadAsync();
        await photo.Locator("[data-testid='download']").ClickAsync();
        await Assertions.Expect(photo.Locator("[data-testid='download']")).ToHaveAttributeAsync("data-fetched", new Regex(@"^\d+$"));
        var download = await saving;

        // The bytes came in a request of their own, and are the file the row said it was.
        await Assert.That(download.SuggestedFilename).IsEqualTo(await photo.GetAttributeAsync("data-name"));
        await Assert.That(asked).Contains($"POST {Routes.Query}/attachment");
        var fetched = await photo.Locator("[data-testid='download']").GetAttributeAsync("data-fetched");
        await Assert.That(int.Parse(fetched!, CultureInfo.InvariantCulture)).IsGreaterThan(0);
        await Assert.That(new FileInfo(await download.PathAsync()).Length).IsEqualTo(long.Parse(fetched!, CultureInfo.InvariantCulture));
    }
    // end-snippet

    [Test]
    public async Task SomeoneFromTheDeskIsShownTheWayBack()
    {
        var page = await Portal();

        // Signed in at the desk, in the same browser: one origin, so one cookie.
        var signedIn = await page.APIRequest.PostAsync(
            $"{Running.Url}/api/session",
            dataObject: new
            {
                login = "priya"
            });
        await Assert.That(signedIn.Ok).IsTrue();
        await page.ReloadAsync();

        await Assertions.Expect(page.Locator("[data-testid='not-a-customer']")).ToContainTextAsync("Priya Nair", timeout: slow);
        await Assertions.Expect(page.Locator("[data-testid='claims']")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task TheSignInPageOpensThePortalBesideTheDesk()
    {
        var desk = await Open();
        var customer = await desk.Context.RunAndWaitForPageAsync(
            () => desk
                .Locator("[data-testid='portal-link']")
                .ClickAsync(timeout: slow));
        Watch(customer);
        await ListLoaded(customer);
        await Assertions.Expect(customer.Locator("[data-testid='who']")).ToHaveTextAsync("Harriet Lowe");

        // The page it was opened from is still nobody's, and somebody at the desk is chosen there.
        await desk.ReloadAsync();
        await desk.Locator("[data-persona='priya']").ClickAsync(timeout: slow);
        await Loaded(desk);
        await Assertions.Expect(desk.Locator(".persona-button")).ToContainTextAsync("Priya Nair");

        await customer.ReloadAsync();
        await ListLoaded(customer);
        await Assertions.Expect(customer.Locator("[data-testid='who']")).ToHaveTextAsync("Harriet Lowe");
    }

    // begin-snippet: brindlePortalTabTest
    [Test]
    public async Task ACustomerAndTheirAdjusterShareABrowser()
    {
        var adjuster = await SignedIn("priya");
        var customer = await Beside(adjuster, "portal/?as=harriet");
        await ListLoaded(customer);
        await Assertions.Expect(customer.Locator("[data-testid='who']")).ToHaveTextAsync("Harriet Lowe");

        await adjuster.ReloadAsync();
        await Loaded(adjuster);
        await Assertions.Expect(adjuster.Locator(".persona-button")).ToContainTextAsync("Priya Nair");

        // Her signing out is hers alone, and her tab is then nobody's.
        await customer.Locator("[data-testid='sign-out']").ClickAsync();
        await Assertions.Expect(customer.Locator("[data-testid='customers']")).ToBeVisibleAsync();
        await Assert.That(new Uri(customer.Url).Query).IsEmpty();
        await adjuster.ReloadAsync();
        await Loaded(adjuster);
        await Assertions.Expect(adjuster.Locator(".persona-button")).ToContainTextAsync("Priya Nair");
    }
    // end-snippet

    // begin-snippet: brindlePortalStaleTest
    [Test]
    public async Task APageBuiltAgainstAnOlderModelOffersToLoadTheNewOne()
    {
        var page = await Portal();

        // Every answer to a query sent as a URL, saying it came from a server on another model.
        await page.RouteAsync(
            new Regex($@"{Regex.Escape(Routes.Query)}(/batch)?\?q="),
            async route =>
            {
                var response = await route.FetchAsync();
                var headers = response.Headers.ToDictionary(_ => _.Key, _ => _.Value);
                headers["scry-schema-stamp"] = "AnotherModel0000";
                await route.FulfillAsync(response: response, headers: headers);
            });

        await page.Locator("[data-testid='customer'][data-login='harriet']").ClickAsync();
        await ListLoaded(page);

        // The answers were read all the same: an older page keeps working, and says it is older.
        await Assertions.Expect(page.Locator("[data-testid='stale']")).ToContainTextAsync("Load the new one");
        await Assertions.Expect(page.Locator("[data-testid='policy']")).ToHaveCountAsync(2);
    }
    // end-snippet

    [Test]
    public async Task SigningOutEndsThePagesQueries()
    {
        var page = await Customer("harriet");
        await ListLoaded(page);

        await page.Locator("[data-testid='sign-out']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='customers']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-testid='who']")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task TheClaimFormFitsAPhone()
    {
        // A line of the form is a description beside an amount, and the description once asked for
        // a field's full width whatever the screen's: the form was wider than the phone.
        var page = await Customer("harriet", "#/new");
        await page.Locator("form").WaitForAsync(timeout: slow);

        var (document, form) = await OnAPhone(page, "form");

        await Assert.That(document).IsLessThanOrEqualTo(PhoneWidth);
        await Assert.That(form).IsLessThanOrEqualTo(PhoneWidth);
    }
}
