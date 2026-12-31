/// <summary>
/// Scry's debug sidecar in the staff app: a button or a shortcut away while the Lens is on, under the
/// gateway's content policy, and told of what travels by the socket as well as of what does not.
/// </summary>
[Category("Browser")]
public class SidecarTests :
    BrowserTests
{
    // begin-snippet: brindleSidecarTest
    [Test]
    public async Task WithTheLensOnTheShortcutListsWhatTheAppHasAsked()
    {
        var page = await SignedIn("priya", "?lens=1");

        await OpenSidecar(page);

        // The board, as the one request it was.
        var sidecar = Sidecar(page);
        await sidecar.Locator(".scry-sidecar-row", hasText: "Batch").First.ClickAsync();
        await Assertions.Expect(sidecar.Locator("[data-testid='sidecar-request']")).ToContainTextAsync("\"Claim\"");

        // The queries this window holds open share a socket, which no HTTP handler sees.
        await Assertions.Expect(sidecar.Locator("[data-testid='sidecar-session']").First).ToBeVisibleAsync();
    }
    // end-snippet

    [Test]
    public async Task TheButtonInTheCornerOpensIt()
    {
        var page = await SignedIn("priya", "?lens=1");
        var button = page.Locator("[data-testid='sidecar-toggle']");

        await button.ClickAsync();
        await Assertions.Expect(Sidecar(page)).ToBeVisibleAsync();

        // In the panel's place and not over it, and back once the panel is closed.
        await Assertions.Expect(button).ToHaveCountAsync(0);
        await Sidecar(page).Locator("[data-testid='sidecar-close']").ClickAsync();
        await Assertions.Expect(Sidecar(page)).ToHaveCountAsync(0);
        await Assertions.Expect(button).ToBeVisibleAsync();

        await page.Locator(".lens-toggle").ClickAsync();
        await Assertions.Expect(button).ToHaveCountAsync(0);
    }

    // Its stylesheet is one it adds to the page itself, which a policy that refused it would leave as an
    // unstyled list at the foot of the page.
    [Test]
    public async Task ItIsStyledUnderTheContentPolicy()
    {
        var page = await SignedIn("priya", "?lens=1");

        await OpenSidecar(page);

        await Assertions.Expect(Sidecar(page)).ToHaveCSSAsync("position", "fixed");
    }

    [Test]
    public async Task WithTheLensOffThereIsNoShortcut()
    {
        var page = await SignedIn("priya");

        await page.Keyboard.PressAsync("Alt+q");
        await Assertions.Expect(Sidecar(page)).ToHaveCountAsync(0);
        await Assert.That(await Fetched(page)).IsFalse();

        // Turned on where the page stands, and gone with the Lens even while it is open.
        await page.Locator(".lens-toggle").ClickAsync();
        await OpenSidecar(page);
        await page.Locator(".lens-toggle").ClickAsync();
        await Assertions.Expect(Sidecar(page)).ToHaveCountAsync(0);
    }

    static ILocator Sidecar(IPage page) =>
        page.Locator("[data-testid='sidecar']");

    // Whether the browser was ever asked for the sidecar's script, which is what listens for the shortcut.
    static Task<bool> Fetched(IPage page) =>
        page.EvaluateAsync<bool>(
            "() => performance.getEntriesByType('resource').some(_ => _.name.includes('ScrySidecar.razor.js'))");

    // The shortcut is heard once the sidecar's script has loaded, which nothing on the page says. A press
    // before that does nothing, so it is pressed again where nothing came of it.
    static async Task OpenSidecar(IPage page)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await page.Keyboard.PressAsync("Alt+q");
            try
            {
                await Sidecar(page).WaitForAsync(timeout: 5_000);
                return;
            }
            catch (TimeoutException)
            {
                // Not listening yet.
            }
        }

        await Assertions.Expect(Sidecar(page)).ToBeVisibleAsync();
    }
}
