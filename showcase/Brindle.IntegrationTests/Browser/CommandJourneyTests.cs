/// <summary>
/// Things changed from the staff app, in a browser, against the whole topology: a form told what is
/// wrong with it, a payment approved by one person and sent to the bank by another, and the desk
/// frozen under someone who has a claim open. A topology of its own, since every test here writes,
/// and one test at a time, since the freeze stops the others' commands.
/// </summary>
[Category("Browser")]
[NotInParallel(nameof(CommandJourneyTests))]
public class CommandJourneyTests :
    BrowserTests
{
    [ClassDataSource<SlowBankTopology>(Shared = SharedType.PerClass)]
    public required SlowBankTopology Writing { get; init; }

    protected override Topology Running => Writing;

    // begin-snippet: brindleRefusedInTheBrowser
    [Test]
    public async Task APaymentPastTheReserveIsRefusedAtItsField()
    {
        // The kitchen fire has £16,000 set aside and £15,650 of it already proposed, so another
        // £9,000 is more than the reserve covers.
        ExpectARefusedCommand();
        var page = await SignedIn("marcus");
        await OpenClaim(page, "Kitchen fire from chip pan");
        await page.Locator("[data-testid='do-propose']").ClickAsync();
        await page.Locator("[data-testid='propose-amount']").FillAsync("9000");
        await page.Locator("[data-testid='propose-payee']").FillAsync("Edwin Marlow");
        await page.Locator("[data-testid='submit-propose']").ClickAsync();

        // The server's sentence, under the field it is about. Nothing was written.
        await Assertions.Expect(page.Locator("[data-testid='form-propose'] [data-testid='error-amount']"))
            .ToContainTextAsync("past the reserve");
        await Assertions.Expect(page.Locator("[data-testid='payments'] tbody tr")).ToHaveCountAsync(1);

        // And the person is put in that field, to put it right.
        await Assertions.Expect(page.Locator("[data-testid='propose-amount']")).ToBeFocusedAsync();

        await ClearWork(page);
        await Verify(await Capture(page, whole: true), "png");
    }
    // end-snippet

    [Test]
    public async Task ARefusalThatComesLateIsStillShownAtItsField()
    {
        var page = await RefusedLate();

        // Told no after all, it opens the form again as it was sent, with what was wrong.
        await Assertions.Expect(page.Locator("[data-testid='form-propose'] [data-testid='error-amount']"))
            .ToContainTextAsync("past the reserve");
        await Assertions.Expect(page.Locator("[data-testid='propose-amount']")).ToHaveValueAsync("9000");
        await Assertions.Expect(page.Locator("[data-testid='propose-payee']")).ToHaveValueAsync("Edwin Marlow");

        // And puts the person in the field, as an answer in good time would have: where they are is
        // where the page left them when the form closed.
        await Assertions.Expect(page.Locator("[data-testid='propose-amount']")).ToBeFocusedAsync();
    }

    [Test]
    public async Task ARefusalThatComesLateLeavesTheFocusWithSomebodyWhoHasGoneOn()
    {
        var page = await RefusedLate();

        // On to a note while the payment is still to be answered.
        var note = page.Locator("[data-testid='note-text']");
        await note.FillAsync("Rang Mr Marlow about the kitchen.");

        await Assertions.Expect(page.Locator("[data-testid='form-propose'] [data-testid='error-amount']"))
            .ToContainTextAsync("past the reserve");
        await Assertions.Expect(page.Locator("[data-testid='propose-amount']")).ToHaveAttributeAsync("aria-invalid", "true");

        // Long enough for the page to have asked for the focus, which it does as it is drawn.
        await page.EvaluateAsync("() => new Promise(_ => requestAnimationFrame(() => setTimeout(_, 250)))");
        await Assertions.Expect(note).ToBeFocusedAsync();
        await Assertions.Expect(note).ToHaveValueAsync("Rang Mr Marlow about the kitchen.");
    }

    // A payment that will be refused, sent to a server slower than the three seconds a page keeps its
    // button waiting. Handed back once the page has carried on, as it does for work that was handed
    // to somebody else, and before the answer is in.
    async Task<IPage> RefusedLate()
    {
        ExpectARefusedCommand();
        var page = await SignedIn("marcus");
        await OpenClaim(page, "Kitchen fire from chip pan");
        await page.RouteAsync(
            "**/api/query/command",
            async route =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                await route.ContinueAsync();
            });
        await page.Locator("[data-testid='do-propose']").ClickAsync();
        await page.Locator("[data-testid='propose-amount']").FillAsync("9000");
        await page.Locator("[data-testid='propose-payee']").FillAsync("Edwin Marlow");
        await page.Locator("[data-testid='submit-propose']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='form-propose']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='do-propose']")).ToBeFocusedAsync();
        return page;
    }

    // begin-snippet: brindleHeldInTheBrowser
    [Test]
    public async Task TheLensHoldsThisTabsCommandsAndNoOthers()
    {
        var page = await SignedIn("marcus", "?lens=1");
        await page.Locator("[data-testid='lens-timeline']").ClickAsync();
        await page.Locator("[data-testid='lens-delay-5']").ClickAsync();
        await page.Locator("[data-testid='lens-close']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='lens-held']")).ToHaveTextAsync("commands held 5 s");

        // A claim no test here takes a picture of, since this one is written on.
        await page.Locator("[data-testid='workboard'] .row", hasText: "Jewellery and laptop stolen while away").First.Locator("a").ClickAsync();
        await ClaimLoaded(page);

        // Another tab of the same browser, so of the same person, and with the same Lens on.
        var other = await page.Context.NewPageAsync();
        await other.GotoAsync(page.Url);
        await ClaimLoaded(other);
        await Assertions.Expect(other.Locator("[data-testid='lens-timeline']")).ToBeVisibleAsync();
        await Assertions.Expect(other.Locator("[data-testid='lens-held']")).ToHaveCountAsync(0);

        // A note is handled in its request, so it is nobody's pending work unless the server is
        // slow. Here it is, for this tab: the note is listed as on its way, and then it is written.
        await page.Locator("[data-testid='note-text']").FillAsync("Insurer has accepted the receipts for the laptop.");
        await page.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='pending-work-items'] li[data-status='pending']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("[data-testid='notes']")).ToContainTextAsync("has accepted the receipts", timeout: slow);

        // A reload is the same tab, and still slow.
        await page.ReloadAsync();
        await ClaimLoaded(page);
        await Assertions.Expect(page.Locator("[data-testid='lens-held']")).ToHaveTextAsync("commands held 5 s");
    }
    // end-snippet

    // begin-snippet: brindlePaymentInTheBrowser
    [Test]
    public async Task APaymentIsApprovedAtOneDeskAndSentToTheBankFromAnother()
    {
        var supervisor = await SignedIn("marcus");
        await OpenClaim(supervisor, "Roof tiles lifted in overnight gale");

        // The claim's address without the part that says whose tab it is on, which would open it as him.
        var claim = new Uri(supervisor.Url).GetLeftPart(UriPartial.Path);

        // Proposed and approved by the supervisor, whose authority covers it.
        await supervisor.Locator("[data-testid='do-propose']").ClickAsync();
        await supervisor.Locator("[data-testid='propose-amount']").FillAsync("1200");
        await supervisor.Locator("[data-testid='propose-payee']").FillAsync("Harriet Lowe");
        await supervisor.Locator("[data-testid='submit-propose']").ClickAsync();
        await supervisor.Locator("[data-testid='do-approve']").ClickAsync();
        await Assertions.Expect(supervisor.Locator("[data-testid='payments'] .pill")).ToHaveTextAsync("Approved");

        // Finance has the claim open in two windows.
        var finance = await SignedIn("felix");
        await finance.GotoAsync(claim);
        await ClaimLoaded(finance);
        var other = await finance.Context.NewPageAsync();
        await other.GotoAsync(claim);
        await ClaimLoaded(other);

        // Sent to the bank from the first. The bank takes longer than the page waits, so the page
        // says the payment is on its way and lists it as pending work.
        await finance.Locator("[data-testid='do-issue']").ClickAsync();
        var pending = finance.Locator("[data-testid='pending-work-items'] li[data-status='pending']");
        await Assertions.Expect(pending).ToHaveCountAsync(1, timeout: slow);
        await Assertions.Expect(pending).ToContainTextAsync("to the bank");

        // The other window sent nothing, and lists it all the same: the server keeps a mailbox for
        // this person, and every window of theirs reads it.
        await Assertions.Expect(other.Locator("[data-testid='pending-work-count']")).ToHaveTextAsync("1", timeout: slow);

        await Waited(finance);
        await Verify(await Capture(finance, whole: true), "png");

        // The worker finishes, the mailbox says so, and the page reads the claim again.
        await Assertions.Expect(finance.Locator("[data-testid='payments'] .pill")).ToHaveTextAsync("Issued", timeout: slow);
    }
    // end-snippet

    // begin-snippet: brindleLodgeInTheBrowser
    [Test]
    public async Task AClaimIsLodgedOnceEveryLineOfTheFormIsRight()
    {
        ExpectARefusedCommand();
        var page = await SignedIn("priya");
        await page.Locator("[data-testid='nav-lodge']").ClickAsync();
        await page.Locator("[data-testid='lodge-region'] option").First.WaitForAsync(state: WaitForSelectorState.Attached);

        await page.Locator("[data-testid='lodge-policy']").FillAsync("POL-NOPE");
        await page.Locator("[data-testid='lodge-summary']").FillAsync("Shed broken into and tools taken");
        await page.Locator("[data-testid='lodge-add-line']").ClickAsync();
        await page.Locator("[data-testid='line-item']").First.FillAsync("Cordless drill");
        await page.Locator("[data-testid='line-amount']").First.FillAsync("180");
        await page.Locator("[data-testid='line-amount']").Nth(1).FillAsync("95");
        await page.Locator("[data-testid='lodge-submit']").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='error-policy']")).ToHaveTextAsync("No policy is numbered 'POL-NOPE'.");
        await Assertions.Expect(page.Locator("[data-testid='lodge-line']").Nth(1).Locator("[data-testid='error-line-item']"))
            .ToHaveTextAsync("Say what this is.");

        await ClearWork(page);
        await Verify(await Capture(page), "png");

        // Put right, the claim is opened and the page goes to it.
        await page.Locator("[data-testid='lodge-policy']").FillAsync("POL-0000001");
        await page.Locator("[data-testid='line-item']").Nth(1).FillAsync("Lawnmower");
        await page.Locator("[data-testid='lodge-submit']").ClickAsync();
        await ClaimLoaded(page);
        await Assertions.Expect(page.Locator("[data-testid='claim'] h1")).ToHaveTextAsync("Shed broken into and tools taken");
    }
    // end-snippet

    // begin-snippet: brindleFreezeInTheBrowser
    // After the test that takes a picture of the same claim's file: this one adds a note to it.
    [Test]
    [DependsOn(nameof(APaymentPastTheReserveIsRefusedAtItsField))]
    public async Task TheDeskIsFrozenAndEveryButtonSaysSo()
    {
        var finance = await SignedIn("felix");
        await finance.Locator("[data-testid='nav-desk']").ClickAsync();
        await finance.Locator("[data-testid='freeze-reason']").FillAsync("May's books are closing.");
        await finance.Locator("[data-testid='start-freeze']").ClickAsync();
        await Assertions.Expect(finance.Locator("[data-testid='freeze-banner']")).ToContainTextAsync("May's books are closing.");

        try
        {
            // An adjuster who opens a claim now is told across the top of every page, and each
            // button that would change something is off, with the reason as its own.
            var page = await SignedIn("priya");
            await OpenClaim(page, "Kitchen fire from chip pan");
            await Assertions.Expect(page.Locator("[data-testid='freeze-banner']")).ToBeVisibleAsync();
            var reserve = page.Locator("[data-testid='do-reserve']");
            await Assertions.Expect(reserve).ToBeDisabledAsync();
            await Assertions.Expect(reserve).ToHaveAccessibleDescriptionAsync(new Regex("May's books are closing"));

            // A note is the one thing the freeze lets through.
            await page.Locator("[data-testid='note-text']").FillAsync("Customer rang; told them payments resume on the 2nd.");
            await page.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();
            await Assertions.Expect(page.Locator("[data-testid='notes'] .panel-count")).ToHaveTextAsync("3");

            await ClearWork(page);
            await Verify(await Capture(page, whole: true), "png");
        }
        finally
        {
            await finance.Locator("[data-testid='end-freeze']").ClickAsync();
            await Assertions.Expect(finance.Locator("[data-testid='freeze-banner']")).ToHaveCountAsync(0);
        }
    }
    // end-snippet

    // The first command sent to servers just started can be answered later than a page waits, and is
    // then listed under Work as well, where it stays until it is cleared. That is this run's speed
    // and not what the picture is of. Only what has finished is cleared, and a page can show what a
    // command did before it is answered, so the answer is waited for first. Pressed from script, since
    // a click takes the pointer and the focus with it, and both are in the picture.
    static async Task ClearWork(IPage page)
    {
        var clear = page.Locator("[data-testid='pending-work-clear']");
        if (await clear.CountAsync() == 0)
        {
            return;
        }

        await Assertions.Expect(page.Locator("[data-testid='pending-work-count']")).ToHaveTextAsync("0", timeout: slow);
        await clear.EvaluateAsync("_ => _.click()");
        await Assertions.Expect(clear).ToHaveCountAsync(0);
    }

    // How long a command has been waiting is true of one run only, so a picture is given the same
    // figure every time.
    static Task Waited(IPage page) =>
        page.EvaluateAsync(
            "() => document.querySelectorAll('.scry-commands-elapsed').forEach(_ => _.textContent = '3.0s')");
}
