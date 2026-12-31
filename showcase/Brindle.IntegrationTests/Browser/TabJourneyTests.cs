/// <summary>
/// One browser with several people signed in to it, each in a tab of their own, through the gateway
/// and against two nodes.
/// </summary>
[Category("Browser")]
public class TabJourneyTests :
    BrowserTests
{
    // begin-snippet: brindleTabsInTheBrowser
    [Test]
    public async Task ASecondPersonIsOpenedInATabOfTheirOwn()
    {
        var adjuster = await SignedIn("priya");
        await Assertions.Expect(adjuster.Locator("[data-testid='board-count']")).ToHaveTextAsync("5 open");

        // The menu's people are links, so a browser asked for a new tab opens one.
        await adjuster.Locator(".persona-button").ClickAsync();
        var supervisor = await adjuster.Context.RunAndWaitForPageAsync(
            () => adjuster
                .Locator(".persona-item", hasText: "Marcus Bell")
                .ClickAsync(modifiers: [KeyboardModifier.ControlOrMeta]));
        Watch(supervisor);
        await Is(supervisor, "Marcus Bell", "marcus");
        await Assertions.Expect(supervisor.Locator("[data-testid='board-count']")).Not.ToHaveTextAsync("5 open");

        // Each is still who they were when it starts again, and holds its queries open as them.
        foreach (var (page, name, login) in new[] {(adjuster, "Priya Nair", "priya"), (supervisor, "Marcus Bell", "marcus")})
        {
            await page.ReloadAsync();
            await Is(page, name, login);
            await Assertions.Expect(page.Locator("[data-testid='live'][data-state='Live']")).ToBeVisibleAsync(timeout: slow);
        }

        await Assertions.Expect(adjuster.Locator("[data-testid='board-count']")).ToHaveTextAsync("5 open");

        // An address that names nobody is whoever last chose who to be, and is given their name.
        await Is(await Beside(adjuster, ""), "Priya Nair", "priya");
    }
    // end-snippet

    [Test]
    public async Task ALinkThatNamesSomebodyOpensAsThem()
    {
        var kitchen = await Running.Scalar<int>("SELECT Id FROM Claims WHERE Summary = 'Kitchen fire from chip pan'");
        var page = await Open($"claims/{kitchen}?as=marcus");
        await ClaimLoaded(page);
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Marcus Bell");

        // It signed in that tab and not the browser, which is still nobody's.
        var plain = await Beside(page, $"claims/{kitchen}");
        await plain.Locator("[data-persona='dana']").ClickAsync(timeout: slow);

        // Chosen there, she is shown what the address was for.
        await ClaimLoaded(plain);
        await Assertions.Expect(plain).ToHaveURLAsync($"{Running.Url}/claims/{kitchen}?as=dana");
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync("Marcus Bell");
    }

    [Test]
    public async Task GoingBackIsGoingBackToWhoeverItWas()
    {
        var page = await SignedIn("priya");
        await SwitchTo(page, "Marcus Bell");
        await Assertions.Expect(page).ToHaveURLAsync($"{Running.Url}/?as=marcus");

        await page.GoBackAsync();

        await Is(page, "Priya Nair", "priya");
    }

    [Test]
    public async Task SigningOutLeavesTheOtherTabsSignedIn()
    {
        var adjuster = await SignedIn("priya");
        var supervisor = await Beside(adjuster, "?as=marcus");
        await Is(supervisor, "Marcus Bell", "marcus");

        await supervisor.Locator(".persona-button").ClickAsync();
        await supervisor.Locator(".persona-signout").ClickAsync();
        await Assertions.Expect(supervisor.Locator("[data-persona]")).ToHaveCountAsync(8, timeout: slow);

        await adjuster.ReloadAsync();
        await Is(adjuster, "Priya Nair", "priya");
    }

    // The staff app, once it has started and its board is drawn, is that person's and says so.
    async Task Is(IPage page, string name, string login)
    {
        await Loaded(page);
        await Assertions.Expect(page.Locator(".persona-button")).ToContainTextAsync(name);
        await Assertions.Expect(page).ToHaveURLAsync($"{Running.Url}/?as={login}");
    }
}
