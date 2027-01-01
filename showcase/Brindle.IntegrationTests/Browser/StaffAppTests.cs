/// <summary>
/// The staff app in a real browser, through the gateway, against two nodes. What a person would do,
/// and what they would then see.
/// </summary>
[Category("Browser")]
public class StaffAppTests :
    BrowserTests
{
    [Test]
    public async Task ItOpensOnTheChoiceOfWhoToBe()
    {
        var page = await Open();

        await Assertions.Expect(page.Locator("[data-persona]")).ToHaveCountAsync(8);
        await Assertions.Expect(page.Locator(".shell")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task SigningInOpensThatPersonsDesk()
    {
        var page = await SignedIn("priya");

        // An adjuster in the North, so the North's open claims and no others.
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard");
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("5 open");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row")).ToHaveCountAsync(5);
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Priya Nair");
    }

    // begin-snippet: brindleBrowserTest
    [Test]
    public async Task TheSamePageIsADifferentDeskForSomeoneElse()
    {
        var page = await SignedIn("harriet");
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your claims");
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("2 open");

        // Switching is a sign-in as someone else, and the page starts again: nothing answered for
        // one caller is left on screen for the next.
        await page.Locator(".persona-button").ClickAsync();
        await page.Locator(".persona-item", hasText: "Reyes Roofing").ClickAsync();
        await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Your jobs", timeout: slow);

        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("1 open");

        // A firm is told whose roof it is, and never what was claimed for it: its desk has no
        // column for a value the server would not send.
        var board = page.Locator("[data-testid='workboard']");
        await Assertions.Expect(board.Locator(".row")).ToContainTextAsync("Harriet Lowe");
        await Assertions.Expect(board.Locator("thead")).Not.ToContainTextAsync("Claimed");
    }
    // end-snippet

    [Test]
    public async Task TheRailSaysWhichVersionItIsAndWhatItCostsTheBrowser()
    {
        var page = await SignedIn("priya");

        // The version the app reads off itself is the one its loading screen gave.
        var loading = await page.EvaluateAsync<string>("() => window.blazorBootVersion");
        await Assert.That(loading).Matches(@"^v\d+\.\d+\.\d+");
        await Assertions.Expect(page.Locator("[data-testid='app-version']")).ToHaveTextAsync(loading);

        // How much is the browser's to say, and differs by the build and by the run.
        await Assertions
            .Expect(page.Locator("[data-testid='app-memory']"))
            .ToHaveTextAsync(new Regex(@"^\d+\.\d MB RAM \(\d+\.\d MB peak\)$"), timeout: slow);
        await Assertions
            .Expect(page.Locator("[data-testid='app-payload']"))
            .ToHaveTextAsync(new Regex(@"^\d+\.\d MB zipped · \d+\.\d MB unzipped$"));
    }

    [Test]
    public async Task ASignInOutlivesTheTab()
    {
        var page = await SignedIn("marcus");

        await page.ReloadAsync();
        await Loaded(page);

        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Marcus Bell");
    }

    [Test]
    public async Task SigningOutReturnsToTheChoice()
    {
        var page = await SignedIn("felix");

        await page.Locator(".persona-button").ClickAsync();
        await page.Locator(".persona-signout").ClickAsync();

        await Assertions.Expect(page.Locator("[data-persona]")).ToHaveCountAsync(8, timeout: slow);
    }

    [Test]
    public async Task TheLensIsOffUntilAskedForAndThenRemembered()
    {
        var page = await SignedIn("priya");
        var regions = page.Locator("[data-lens-region]");
        await Assertions.Expect(regions).ToHaveCountAsync(0);

        await page.Locator(".lens-toggle").ClickAsync();

        await Assertions.Expect(regions).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-lens-region='Claims'] [data-lens-feature]")).ToHaveCountAsync(12);

        // Remembered by the browser, so it is still on after the page starts again.
        await page.ReloadAsync();
        await Loaded(page);
        await Assertions.Expect(regions).ToHaveCountAsync(1);

        await page.Locator(".lens-toggle").ClickAsync();
        await Assertions.Expect(regions).ToHaveCountAsync(0);
    }

    [Test]
    public async Task ALinkCanTurnTheLensOn()
    {
        var page = await SignedIn("priya", "?lens=1");

        await Assertions.Expect(page.Locator("[data-lens-region]")).ToHaveCountAsync(1);
    }

    // begin-snippet: brindleLensDocs
    [Test]
    public async Task AChipSaysWhatItIsAndOpensItsDocsInANewTab()
    {
        var page = await SignedIn("priya", "?lens=1");

        // Answered here: what is under test is where the link goes, and not the page that is there.
        await page.Context.RouteAsync("https://github.com/**", _ => _.FulfillAsync(status: 200, contentType: "text/html", body: "docs"));

        var chip = page.Locator("[data-lens-feature='typed-queries']");
        var about = page.Locator(".lens-feature", has: chip).Locator("[data-testid='lens-about']");
        await Assertions.Expect(about).ToBeHiddenAsync();

        // Pointed at, it says what the feature does here, and stays while the pointer goes to the link.
        await chip.HoverAsync();
        await Assertions.Expect(about).ToBeVisibleAsync();
        var docs = await page.Context.RunAndWaitForPageAsync(() => about.Locator("a").ClickAsync());

        await Assertions.Expect(docs).ToHaveURLAsync("https://github.com/WebScry/Scry/blob/main/docs/querying.md");
        await Assertions.Expect(page.Locator("[data-testid='workboard']")).ToBeVisibleAsync();
    }
    // end-snippet

    [Test]
    public async Task WhatAChipSaysIsReachedByTheKeyboard()
    {
        var page = await SignedIn("priya", "?lens=1");
        var about = page.Locator(".lens-feature").First.Locator("[data-testid='lens-about']");

        // From the last control before the region, so that the chip is reached as a person reaches it.
        await page.Locator(".persona-button").FocusAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(about).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(about.Locator("a")).ToBeFocusedAsync();
        await Assertions.Expect(about).ToBeVisibleAsync();
    }

    [Test]
    public async Task WhatTheAppAsksForIsNotWrittenToTheConsole()
    {
        var page = await Watched(await Browsers.Browser.NewContextAsync());
        var written = new ConcurrentQueue<string>();
        page.Console += (_, message) => written.Enqueue(message.Text);

        await page.GotoAsync($"{Running.Url}/?as=priya");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row").First).ToBeVisibleAsync(timeout: slow);

        await Assert.That(written.Where(_ => _.Contains("HttpClient"))).IsEmpty();
    }

    [Test]
    public async Task WhatIsDrawnBesideAControlIsPutAwayByEscape()
    {
        var page = await SignedIn("priya");
        var live = page.Locator("[data-testid='live']");
        var about = page.Locator("#live-about");
        await Assertions.Expect(about).ToBeHiddenAsync();

        // Reached with the keyboard, it says what it is without being pressed.
        await page.Locator("[data-testid='nav-desk']").FocusAsync();
        for (var i = 0; i < 10 && !await live.EvaluateAsync<bool>("_ => _ === document.activeElement"); i++)
        {
            await page.Keyboard.PressAsync("Tab");
        }

        await Assertions.Expect(about).ToBeVisibleAsync();

        // Put away without moving, and there again once the focus has been somewhere else.
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(about).ToBeHiddenAsync();
        await Assertions.Expect(live).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(about).ToBeVisibleAsync();
    }

    [Test]
    public async Task TheFirstThingTheKeyboardReachesSkipsToThePage()
    {
        var page = await SignedIn("priya");
        var skip = page.Locator("[data-testid='skip']");
        await Assertions.Expect(skip).Not.ToBeInViewportAsync();

        // From the top, where a page that has just been opened puts nobody, its heading having the focus.
        await page.EvaluateAsync("() => { document.activeElement.blur(); document.body.tabIndex = -1; document.body.focus(); }");
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(skip).ToBeFocusedAsync();
        await Assertions.Expect(skip).ToBeInViewportAsync();

        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("main.content")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.Locator("[data-testid='board-search']")).ToBeFocusedAsync();
    }

    [Test]
    public async Task ThePersonMenuOpensAndClosesFromTheKeyboardAndHasANameOnAPhone()
    {
        var page = await SignedIn("priya");
        var button = page.Locator(".persona-button");

        await button.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(button).ToHaveAttributeAsync("aria-expanded", "true");
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.Locator(".persona-item").First).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(page.Locator(".persona-menu")).ToHaveCountAsync(0);
        await Assertions.Expect(button).ToBeFocusedAsync();

        // Its words are not drawn on a phone, and it still says whose it is.
        await page.SetViewportSizeAsync(PhoneWidth, Desktop.Height);
        await Assertions.Expect(button).ToHaveAccessibleNameAsync(new Regex("^Priya Nair, "));
    }

    [Test]
    public async Task OpeningAClaimPutsTheFocusOnItsHeading()
    {
        var page = await SignedIn("priya");

        var claim = page.Locator("[data-testid='workboard'] .row a").First;
        await claim.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await ClaimLoaded(page);

        await Assertions.Expect(page.Locator("h1")).ToBeFocusedAsync();
    }

    [Test]
    public async Task TheLensPanelTakesTheFocusAndHandsItBack()
    {
        var page = await SignedIn("priya", "dashboard?lens=1");
        await DashboardLoaded(page);
        var inspect = page.Locator("[data-lens-region='Regions'] [data-testid='lens-inspect']");
        var panel = page.Locator("[data-testid='lens-panel']");

        await inspect.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(panel).ToBeFocusedAsync();

        // The button that asked is gone once it is answered, and the answer has the focus in its place.
        await page.Locator("[data-testid='lens-explain']").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#lens-answer-0")).ToBeFocusedAsync(timeout: slow);

        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(panel).ToHaveCountAsync(0);
        await Assertions.Expect(inspect).ToBeFocusedAsync();
    }

    [Test]
    public async Task WhatAChipSaysIsInsideTheWindowWhereverTheChipIs()
    {
        var page = await SignedIn("priya", "?lens=1");
        var chips = page.Locator(".lens-feature");
        var count = await chips.CountAsync();

        foreach (var width in new[] {Desktop.Width, PhoneWidth})
        {
            await page.SetViewportSizeAsync(width, Desktop.Height);

            // Hidden and still laid out, so every one of them can be measured where it would be shown.
            for (var i = 0; i < count; i++)
            {
                var box = await chips.Nth(i).Locator("[data-testid='lens-about']").BoundingBoxAsync();
                await Assert.That(box!.X).IsGreaterThanOrEqualTo(0);
                await Assert.That(box.X + box.Width).IsLessThanOrEqualTo(width);
            }

            // And none of them makes the page itself any wider.
            await Assert.That(await page.EvaluateAsync<int>("document.documentElement.scrollWidth")).IsLessThanOrEqualTo(width);
        }
    }

    // begin-snippet: brindleInspectorJourney
    [Test]
    public async Task APartOfThePageSaysWhatItAskedAndWhatTheServerRan()
    {
        var page = await SignedIn("priya", "dashboard?lens=1");
        await DashboardLoaded(page);

        await page.Locator("[data-lens-region='Regions'] [data-testid='lens-inspect']").ClickAsync();

        // Read back out of the request the browser sent, by code running in the browser.
        await Assertions.Expect(page.Locator("[data-testid='lens-travel']"))
            .ToHaveTextAsync("One request carried 10 queries. 1 was for this part.");
        await Assertions.Expect(page.Locator("[data-testid='lens-linq']")).ToContainTextAsync("Query.RegionWorkload");

        // Asked of the server, through the gateway, as the person signed in.
        await page.Locator("[data-testid='lens-explain']").ClickAsync();
        var sql = page.Locator("[data-testid='lens-sql']");
        await Assertions.Expect(sql).ToContainTextAsync("FROM [RegionWorkload]", timeout: slow);

        // Her query named no region. Her row policy did.
        await Assertions.Expect(sql).ToContainTextAsync("N'North'");
    }
    // end-snippet

    [Test]
    public async Task EverythingTheAppAskedIsListedWithThePartsItWasFor()
    {
        var page = await SignedIn("priya", "?lens=1");
        await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
        await DashboardLoaded(page);

        await page.Locator("[data-testid='lens-timeline']").ClickAsync();

        var newest = page.Locator("[data-testid='lens-exchanges'] .lens-exchange").First;
        await Assertions.Expect(newest.Locator("code")).ToHaveTextAsync($"GET {Routes.Query}/batch");
        await Assertions.Expect(newest.Locator(".lens-chip-part")).ToHaveTextAsync(
            ["Headline", "Regions", "Kinds of loss", "Payments", "Catastrophes", "Latest"]);

        await page.Locator("[data-testid='lens-close']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='lens-panel']")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task EveryPageFitsAPhone()
    {
        // Drawn for a desktop and rearranged for a phone: the rail lies across the top where it
        // stood down the side, so the page has the screen's width and nothing scrolls sideways but
        // a table inside its card.
        var page = await SignedIn("priya");
        await Fits(page);

        await page.Locator("[data-testid='workboard'] .row a").First.ClickAsync();
        await ClaimLoaded(page);
        await Fits(page);

        await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
        await DashboardLoaded(page);
        await Fits(page);

        await page.Locator("[data-testid='nav-lodge']").ClickAsync();
        await page.Locator("[data-testid='lodge']").WaitForAsync(timeout: slow);
        await Fits(page);

        await page.GotoAsync($"{Running.Url}/tour");
        await page.Locator("[data-testid='tour']").WaitForAsync(timeout: slow);
        await Fits(page);
    }

    static async Task Fits(IPage page)
    {
        var (document, content) = await OnAPhone(page, "main.content");
        var rail = await page.Locator(".rail").EvaluateAsync<double>("_ => _.getBoundingClientRect().height");

        await Assert.That(document).IsLessThanOrEqualTo(PhoneWidth);
        await Assert.That(content).IsEqualTo(PhoneWidth);
        await Assert.That(rail).IsLessThan(80);
        await page.SetViewportSizeAsync(Desktop.Width, Desktop.Height);
    }
}
