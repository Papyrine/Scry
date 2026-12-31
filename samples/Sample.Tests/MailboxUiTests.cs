/// <summary>
/// The /mailbox page in a real browser, against the real server: a command payroll carries is answered
/// pending, and the command mailbox tells every tab signed in under the sender's name how it ended,
/// including the sender's own page after a reload.
/// </summary>
/// <remarks>
/// A fixture of its own, since these write. Each test changes a row of its own, and reads which status
/// the row moves to off the button before pressing it. Payroll takes the sample's five seconds, past the
/// server's one-second window, so the command is pending on the server. A finished command stays listed
/// in the panel for eight seconds, so a test that looks for a listed command looks for it whatever its
/// status, and then for it to be done.
/// </remarks>
[Category("Browser")]
[ParallelGroup(BrowserFixture.Writing)]
[NotInParallel(nameof(MailboxUiTests))]
public class MailboxUiTests :
    BrowserFixture
{
    // Two tabs of one browser share its cookie, so both are the caller who signed in.
    [Test]
    public async Task AChangeSentInOneTabIsListedInAnotherOfTheSameName()
    {
        var context = await NewContextAsync();
        var sending = await NewPageInAsync(context);
        await Open(sending);
        await SignIn(sending, "ann");
        var watching = await NewPageInAsync(context);
        await Open(watching);
        await Assertions.Expect(watching.Locator("[data-testid=signed-in-name]")).ToHaveTextAsync("ann");

        var moved = await Change(sending, 1);

        var listed = Elsewhere(watching);
        await Assertions.Expect(listed).ToHaveCountAsync(1, timeout: 15_000);

        // Both call it by the client's label: the sender from what it sent, the other tab from the
        // payload the mailbox kept.
        await Assertions.Expect(Label(listed)).ToContainTextAsync(Labelled(1, moved));
        await Assertions.Expect(Label(Listed(sending))).ToContainTextAsync(Labelled(1, moved), timeout: 15_000);

        await Assertions.Expect(listed).ToHaveAttributeAsync("data-status", "done", timeout: 15_000);
        await Assertions.Expect(Status(watching, 1)).ToHaveTextAsync(moved);
        await Assertions.Expect(Status(sending, 1)).ToHaveTextAsync(moved);

        // The sender's own page follows it as its own, and does not list it a second time as another's.
        await Assertions.Expect(Elsewhere(sending)).ToHaveCountAsync(0);
    }

    // The page that sent the change goes, and the server has the outcome for the next one.
    [Test]
    public async Task AChangeOutlivesAReloadOfThePageThatSentIt()
    {
        var page = await NewPageInAsync(await NewContextAsync());
        await Open(page);
        await SignIn(page, "bea");

        var moved = await Change(page, 2);
        await Assertions.Expect(page.Locator("[data-testid=command-status]")).ToContainTextAsync("in pending work", timeout: 15_000);
        await page.ReloadAsync();
        await page.WaitForSelectorAsync("#statuses[data-ready='true']");

        var listed = Elsewhere(page);
        await Assertions.Expect(listed).ToHaveCountAsync(1, timeout: 15_000);
        await Assertions.Expect(Label(listed)).ToContainTextAsync(Labelled(2, moved));
        await Assertions.Expect(listed).ToHaveAttributeAsync("data-status", "done", timeout: 15_000);
        await Assertions.Expect(Status(page, 2)).ToHaveTextAsync(moved);
    }

    // Nobody is kept a mailbox: the change still goes to payroll, and only the page that sent it hears
    // how it ended. Another tab sees what payroll wrote, through its live query, and nothing more.
    [Test]
    public async Task SignedOutAChangeIsTheSendersAlone()
    {
        var context = await NewContextAsync();
        var sending = await NewPageInAsync(context);
        await Open(sending);
        var watching = await NewPageInAsync(context);
        await Open(watching);

        var moved = await Change(sending, 3);

        await Assertions.Expect(Listed(sending)).ToHaveAttributeAsync("data-status", "done", timeout: 15_000);
        await Assertions.Expect(Status(watching, 3)).ToHaveTextAsync(moved);
        await Assertions.Expect(Listed(watching)).ToHaveCountAsync(0);
    }

    // The cookie that names the visitor is secure. A browser takes one over plain http from this
    // machine's own address, so the visitor still has a name, and signing out still takes it away.
    [Test]
    public async Task TheSignInCookieIsSecure()
    {
        var page = await NewPageAsync();
        await Open(page);
        await SignIn(page, "cat");
        var cookie = (await page.Context.CookiesAsync()).Single(_ => _.Name == "scry-demo-user");
        await Assert.That(cookie.Secure).IsTrue();

        await page.ClickAsync("#sign-out");
        await Assertions.Expect(page.Locator("#sign-in")).ToHaveCountAsync(1);
        await Assert.That((await page.Context.CookiesAsync()).Any(_ => _.Name == "scry-demo-user")).IsFalse();
    }

    [Test]
    public async Task ANameTheServerRefusesIsShown()
    {
        var page = await NewPageAsync();
        await Open(page);

        await page.FillAsync("#sign-in-name", "not a name!");
        await page.ClickAsync("#sign-in-submit");

        await Assertions.Expect(page.Locator(".error")).ToHaveTextAsync("A demo name is a few letters, digits, dots or dashes.");
        await Assertions.Expect(page.Locator("#sign-in")).ToHaveCountAsync(1);
    }

    // Waits for the table and the visitor's name both, which is what the page marks as ready.
    async Task Open(IPage page)
    {
        await page.GotoAsync($"{BaseUrl}/mailbox");
        await page.WaitForSelectorAsync("#statuses[data-ready='true']");
    }

    // Signing in reloads the page as the new name.
    static async Task SignIn(IPage page, string name)
    {
        await page.FillAsync("#sign-in-name", name);
        await page.ClickAsync("#sign-in-submit");
        await Assertions.Expect(page.Locator("[data-testid=signed-in-name]")).ToHaveTextAsync(name);
        await page.WaitForSelectorAsync("#statuses[data-ready='true']");
    }

    // Presses a row's button, and returns the status it says the row moves to: "Make part-time" moves
    // it to "Part-time".
    static async Task<string> Change(IPage page, int id)
    {
        var button = page.Locator($"#statuses tbody tr[data-id='{id}'] button.change");
        var label = await button.InnerTextAsync();
        var moved = label["Make ".Length..];
        await button.ClickAsync();
        return char.ToUpperInvariant(moved[0]) + moved[1..];
    }

    static ILocator Status(IPage page, int id) =>
        page.Locator($"#statuses tbody tr[data-id='{id}'] .status");

    // The label the sample's client gives SetEmployeeStatus.
    static string Labelled(int id, string moved) =>
        $"Set 'Employee {id}' status to {moved.ToLowerInvariant()}";

    // What the panel calls a listed command, followed by its "elsewhere" mark where it has one.
    static ILocator Label(ILocator listed) =>
        listed.Locator(".scry-commands-name");

    static ILocator Listed(IPage page) =>
        page.Locator("[data-testid=pending-work] li[data-command=SetEmployeeStatus]");

    // Listed as sent from another tab, another browser, or this page before it was reloaded.
    static ILocator Elsewhere(IPage page) =>
        page.Locator("[data-testid=pending-work] li[data-command=SetEmployeeStatus][data-elsewhere]");
}
