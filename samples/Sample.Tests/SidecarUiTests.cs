/// <summary>
/// The debug sidecar over the running sample: toggled by its shortcut, populated by the page's own
/// queries, and linking into the explorer with the captured query pre-populated.
/// </summary>
[Category("Browser")]
public class SidecarUiTests :
    BrowserFixture
{
    [Test]
    public async Task TogglesWithTheShortcut()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(BaseUrl);
        await page.WaitForSelectorAsync("table tbody tr", 30);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await page.WaitForSelectorAsync("[data-testid='sidecar']", 10);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await Assertions.Expect(page.Locator("[data-testid='sidecar']")).ToHaveCountAsync(0);
    }

    // The clickable way in: the floating button opens the panel, and the panel's own Close button
    // brings the launcher back.
    [Test]
    public async Task TogglesWithTheButton()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(BaseUrl);
        await page.WaitForSelectorAsync("table tbody tr", 30);

        await page.Locator("[data-testid='sidecar-toggle']").ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='sidecar']", 10);
        await Assertions.Expect(page.Locator("[data-testid='sidecar-toggle']")).ToHaveCountAsync(0);

        await page.Locator("[data-testid='sidecar-close']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='sidecar']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='sidecar-toggle']")).ToHaveCountAsync(1);
    }

    // From opening it to reading an answer and leaving, with no mouse: the focus goes in with the
    // panel, and back to where it was on the page as the panel closes.
    [Test]
    public async Task IsWorkedFromTheKeyboard()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/live");
        await page.WaitForSelectorAsync("#orders tbody tr", 30);
        var field = page.Locator("#transport-sse");
        await field.FocusAsync();

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await Assertions.Expect(page.Locator("[data-testid='sidecar']")).ToBeFocusedAsync();
        await page.WaitForSelectorAsync("[data-testid='sidecar-session']", 10);

        // Past Clear and Close, to the first live query's connections.
        await Press(page, "Tab", "Tab", "Tab");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-expand']").First).ToBeFocusedAsync();
        await Press(page, "Enter", "Tab", "Tab", "Enter");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-connection'] button").First).ToHaveAttributeAsync("aria-current", "true");

        var answer = page.Locator("[data-testid='sidecar-events'] button").First;
        await answer.FocusAsync();
        await Press(page, "Enter");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-event-data']")).ToContainTextAsync("\"kind\"");

        await Press(page, "Escape");
        await Assertions.Expect(page.Locator("[data-testid='sidecar']")).ToHaveCountAsync(0);
        await Assertions.Expect(field).ToBeFocusedAsync();

        // Opened from its button, which goes as the panel comes, it goes back to the button.
        await page.Locator("[data-testid='sidecar-toggle']").FocusAsync();
        await Press(page, "Enter");
        await Assertions.Expect(page.Locator("[data-testid='sidecar']")).ToBeFocusedAsync();
        await Press(page, "Escape");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-toggle']")).ToBeFocusedAsync();
    }

    static async Task Press(IPage page, params string[] keys)
    {
        foreach (var key in keys)
        {
            await page.Keyboard.PressAsync(key);
        }
    }

    [Test]
    public async Task CapturesThePagesQueries()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(BaseUrl);
        await page.WaitForSelectorAsync("table tbody tr", 30);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await page.WaitForSelectorAsync("[data-testid='sidecar-entries'] .scry-sidecar-row", 10);

        // The home page fills four tables, each from its own query.
        var rows = page.Locator("[data-testid='sidecar-entries'] .scry-sidecar-row");
        await Assert.That(await rows.CountAsync()).IsGreaterThanOrEqualTo(4);
        await Assertions.Expect(rows.First).ToContainTextAsync("GET");
        await Assertions.Expect(rows.First).ToContainTextAsync("200");

        // Selecting an entry shows the decoded request — the GET URL's q parameter, made readable.
        await rows.First.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='sidecar-request']")).ToContainTextAsync("\"root\"");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-response']")).ToContainTextAsync("\"kind\"");
        // The browser's fetch reports header names lowercased.
        await Assertions.Expect(page.Locator("[data-testid='sidecar-response-headers']"))
            .ToContainTextAsync(WireFormat.SchemaStampHeader.ToLowerInvariant());
    }

    // A live query is a session rather than an exchange, so its row goes on changing for as long as
    // the page holds it: what state it is in, how much has arrived, and the connections underneath.
    [Test]
    public async Task ShowsALiveQueryAsASession()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/live");
        await page.WaitForSelectorAsync("#orders tbody tr", 30);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await page.WaitForSelectorAsync("[data-testid='sidecar-session']", 10);

        // The badge is uppercased by the stylesheet rather than by the markup.
        var session = page.Locator("[data-testid='sidecar-session']").First;
        await Assertions.Expect(session).ToContainTextAsync("Subscription");
        await Assertions.Expect(page.Locator("[data-testid='sidecar-session-state']").First).ToHaveTextAsync("live");

        // The connection it is being held open by, and the events that came back over it.
        await page.Locator("[data-testid='sidecar-expand']").First.ClickAsync();
        await page.WaitForSelectorAsync("[data-testid='sidecar-connection']", 10);
        await page.Locator("[data-testid='sidecar-connection']").First.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='sidecar-events']")).ToContainTextAsync(ScryLive.Result);
    }

    // A hub carries every live query on one socket, which never reaches the capture handler. They are
    // listed anyway because the app handed the client to the store — and the panel says that is what
    // it is going on, rather than showing connections it never saw.
    [Test]
    public async Task ShowsALiveQueryCarriedOnAHub()
    {
        var page = await NewPageAsync();
        await page.GotoAsync($"{BaseUrl}/live");
        await page.WaitForSelectorAsync("#orders tbody tr", 30);

        await page.Locator("#transport-signalr").CheckAsync();
        await page.WaitForSelectorAsync("[data-transport='signalr']", 30);
        await page.WaitForSelectorAsync("#orders tbody tr", 30);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await page.WaitForSelectorAsync("[data-testid='sidecar-session']", 10);
        await page.Locator("[data-testid='sidecar-session']").Last.ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='sidecar-session-summary']"))
            .ToContainTextAsync("cannot watch");
    }

    // The deep link is the explorer's own share format: the wire request rendered back into C#,
    // base64url in the fragment. Opening it lands in the explorer with the editor pre-populated.
    [Test]
    public async Task ExplorerLinkPrepopulatesTheQuery()
    {
        var page = await NewPageAsync();
        await page.GotoAsync(BaseUrl);
        await page.WaitForSelectorAsync("table tbody tr", 30);

        await page.Keyboard.PressAsync("Alt+KeyQ");
        await page.WaitForSelectorAsync("[data-testid='sidecar-entries'] .scry-sidecar-row", 10);
        await page.Locator("[data-testid='sidecar-entries'] .scry-sidecar-row").First.ClickAsync();

        var href = await page.Locator("[data-testid='sidecar-explorer-link']").GetAttributeAsync("href");
        await Assert.That(href).StartsWith("/scry/#q=");

        var encoded = href!["/scry/#q=".Length..];
        var snippet = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(encoded));
        await Assert.That(snippet).StartsWith("Query.");

        // The link is the explorer's tested entry point: opening it fills the editor with the snippet.
        await page.GotoAsync($"{BaseUrl}{href}");
        await page.WaitForSelectorAsync(".monaco-editor", 90);
        await page.WaitForSelectorAsync("main[data-ready]", 90);
        var value = await page.EvaluateAsync<string>("() => monaco.editor.getEditors()[0].getValue()");
        await Assert.That(value).IsEqualTo(snippet);
    }
}
