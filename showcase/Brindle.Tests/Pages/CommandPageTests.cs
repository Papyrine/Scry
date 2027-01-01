/// <summary>
/// The pages that change something, rendered against the real API and clicked. A server of their
/// own, since they write.
/// </summary>
public class CommandPageTests
{
    static readonly Lazy<Task<BrindleApp>> writing = new(async () => Stories.Remember(await BrindleApp.Start("PageCommands")));

    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    // begin-snippet: brindleButtonTest
    // After the test that finds the same payment waiting: this one approves it.
    [Test]
    [DependsOn(nameof(AButtonThatIsOffIsReachedByTheKeyboardSaysWhyAndSendsNothing))]
    public async Task AButtonIsOffWithTheServersReasonAndOnForSomeoneWithTheAuthority()
    {
        var app = await writing.Value;
        var kitchen = Stories.Kitchen(app);

        // £15,650 is waiting on the kitchen fire. To an adjuster the button is there, off, and
        // says why: all of it read from the payment's row, with the page.
        await using var adjuster = await PageHost.SignedIn("priya", app: app);
        var hers = await Open(adjuster, kitchen);
        await Assert.That(PageHost.Off(hers.Find("[data-testid='do-approve']"))).IsTrue();
        await Assert.That(hers.Find("[data-testid='why-not-approve']").TextContent).IsEqualTo("It is over your authority of £5,000.");

        // To a supervisor it is on. Pressed, it is one command, and the page reads itself again.
        await using var supervisor = await PageHost.SignedIn("marcus", app: app);
        var traffic = supervisor.Services.GetRequiredService<Traffic>();
        var his = await Open(supervisor, kitchen);

        // The page holds a query open on the claim, and its first answer is on its way. Pressed
        // before it lands, the button's own write overtakes it: the page is then told what the
        // file was, finds that is not what it shows, and reads once more than this test counts.
        var live = supervisor.Services.GetRequiredService<Brindle.Web.Live.LiveDesk>();
        for (var attempt = 0; attempt < 400 && live.State != Brindle.Web.Live.LiveState.Live; attempt++)
        {
            await Task.Delay(25);
        }

        var approve = his.Find("[data-testid='do-approve']");
        await Assert.That(PageHost.Off(approve)).IsFalse();

        await approve.ClickAsync(new());
        await his.WaitForStateAsync(() => his.FindAll("[data-testid='do-approve']").Count == 0, patience);

        await Assert.That(his.Find("[data-testid='payments'] .pill").TextContent).IsEqualTo("Approved");

        // The page, the command, a word to the server that its outcome was seen here (so that the
        // mailbox need not offer it to this person's other windows), and the page again.
        await Assert.That(traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(
            [
                ApiHost.QueryRoute,
                $"{ApiHost.QueryRoute}/batch",
                $"{ApiHost.QueryRoute}/command",
                $"{ApiHost.QueryRoute}/command/mailbox/ack",
                ApiHost.QueryRoute,
                $"{ApiHost.QueryRoute}/batch"
            ]);
    }
    // end-snippet

    [Test]
    public async Task AButtonThatIsOffIsReachedByTheKeyboardSaysWhyAndSendsNothing()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();
        var page = await Open(context, Stories.Kitchen(app));

        // Not disabled, which would take it out of the keyboard's reach and its reason with it. What
        // it points at for a description is on the page, and is the reason.
        var approve = page.Find("[data-testid='do-approve']");
        await Assert.That(approve.HasAttribute("disabled")).IsFalse();
        await Assert.That(page.Find($"#{approve.GetAttribute("aria-describedby")}").TextContent).IsEqualTo("It is over your authority of £5,000.");

        var before = traffic.Requests.Count;
        await approve.ClickAsync(new());
        await Assert.That(traffic.Requests.Skip(before).Where(_ => _.Path.EndsWith("/command", StringComparison.Ordinal))).IsEmpty();
    }

    [Test]
    public async Task AFieldIsNamedByItsLabelAndDescribedByWhatIsWrongWithIt()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("marcus", app: app);
        var page = await Open(context, Stories.Kitchen(app));

        var opens = page.Find("[data-testid='do-propose']");
        await Assert.That(opens.GetAttribute("aria-expanded")).IsEqualTo("false");
        await opens.ClickAsync(new());
        await Assert.That(page.Find("[data-testid='do-propose']").GetAttribute("aria-expanded")).IsEqualTo("true");

        var amount = page.Find("[data-testid='propose-amount']");
        await Assert.That(page.Find($"label[for='{amount.Id}']").TextContent).IsEqualTo("Amount, in pounds");
        await Assert.That(amount.HasAttribute("aria-invalid")).IsFalse();

        amount.Change("9000");
        page.Find("[data-testid='propose-payee']").Change("Marlow & Sons");
        await page.Find("[data-testid='form-propose']").SubmitAsync();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='error-amount']").Count == 1, patience);

        // The error is the field's description and no part of its name, and the page then asks the
        // browser to put whoever sent it there.
        amount = page.Find("[data-testid='propose-amount']");
        await Assert.That(amount.GetAttribute("aria-invalid")).IsEqualTo("true");
        await Assert.That(page.Find($"#{amount.GetAttribute("aria-describedby")}").TextContent).Contains("past the reserve");
        await Assert.That(page.Find("[data-testid='propose-payee']").HasAttribute("aria-invalid")).IsFalse();
        await Assert.That(context.JSInterop.Invocations["brindle.correct"]).Count().IsEqualTo(1);
    }

    [Test]
    public async Task ARefusalIsShownOnThePageInTheServersWords()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        var page = await Open(context, Stories.Roof(app));

        await page.Find("[data-testid='do-reserve']").ClickAsync(new());
        page.Find("[data-testid='reserve-amount']").Change("7500");
        await page.Find("[data-testid='form-reserve']").SubmitAsync();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='action-error']").Count == 1, patience);

        await Assert.That(page.Find("[data-testid='action-error']").TextContent)
            .IsEqualTo("£7,500 is over your authority of £5,000. A supervisor can set it.");

        // Within it, the form closes and the figure on the page is the new one.
        page.Find("[data-testid='reserve-amount']").Change("4300");
        await page.Find("[data-testid='form-reserve']").SubmitAsync();
        await page.WaitForStateAsync(() => page.Find("[data-testid='reserve']").TextContent.Contains("£4,300"), patience);

        await Assert.That(page.FindAll("[data-testid='form-reserve']")).IsEmpty();
        await Assert.That(page.FindAll("[data-testid='action-error']")).IsEmpty();
    }

    [Test]
    public async Task ANoteIsWrittenAndIsOnTheFile()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        var page = await Open(context, Stories.Roof(app));
        var before = page.FindAll("[data-testid='notes'] .note").Count;

        page.Find("[data-testid='note-text']").Change("Roofer rang: scaffolding goes up on Thursday.");
        await page.Find("[data-testid='form-note']").SubmitAsync();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='notes'] .note").Count == before + 1, patience);

        await Assert.That(page.Find("[data-testid='notes'] .note p").TextContent).IsEqualTo("Roofer rang: scaffolding goes up on Thursday.");
    }

    [Test]
    public async Task APageOffersOnlyWhatItsCallerMayEverDo()
    {
        var app = await writing.Value;
        var roof = Stories.Roof(app);

        // Her own claim: a customer may withdraw it, and nothing else on the desk's bar is hers.
        await using var customer = await PageHost.SignedIn("harriet", app: app);
        var hers = await Open(customer, roof);
        await Assert.That(hers.FindAll("[data-testid='actions'] button").Select(_ => _.GetAttribute("data-testid")!))
            .IsEquivalentTo(["do-withdraw"]);
        await Assert.That(hers.FindAll("[data-testid='form-note']")).IsEmpty();

        // The firm repairing the roof may change nothing, so its page has no bar at all.
        await using var firm = await PageHost.SignedIn("tomas", app: app);
        var theirs = await Open(firm, roof);
        await Assert.That(theirs.FindAll("[data-testid='actions']")).IsEmpty();
    }

    // begin-snippet: brindleLodgePageTest
    [Test]
    public async Task TheLodgeFormIsToldWhatIsWrongAtEachFieldAndEachLine()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        var page = context.Render<LodgePage>();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='lodge-region'] option").Count > 0, patience);

        page.Find("[data-testid='lodge-policy']").Change("POL-NOPE");
        page.Find("[data-testid='lodge-summary']").Change("Shed broken into and tools taken");
        await page.Find("[data-testid='lodge-add-line']").ClickAsync(new());
        page.FindAll("[data-testid='line-item']")[0].Change("Cordless drill");
        page.FindAll("[data-testid='line-amount']")[0].Change("180");
        page.FindAll("[data-testid='line-amount']")[1].Change("95");
        await page.Find("[data-testid='lodge']").SubmitAsync();
        await page.WaitForStateAsync(() => page.FindAll(".field-error").Count > 0, patience);

        // Two problems, found by the server in one go, each put where it belongs: one against the
        // policy number, the other against the second line's item.
        await Assert.That(page.Find("[data-testid='error-policy']").TextContent).IsEqualTo("No policy is numbered 'POL-NOPE'.");
        var lines = page.FindAll("[data-testid='lodge-line']");
        await Assert.That(lines[0].QuerySelectorAll(".field-error").Length).IsEqualTo(0);
        await Assert.That(lines[1].QuerySelector("[data-testid='error-line-item']")!.TextContent).IsEqualTo("Say what this is.");

        // Put right, the claim is opened, and the page goes to it.
        page.Find("[data-testid='lodge-policy']").Change(Seeded.PolicyOf(app, Stories.Roof(app)));
        page.FindAll("[data-testid='line-item']")[1].Change("Lawnmower");
        await page.Find("[data-testid='lodge']").SubmitAsync();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        await page.WaitForStateAsync(() => navigation.Uri.Contains("/claims/", StringComparison.Ordinal), patience);
    }
    // end-snippet

    // begin-snippet: brindleLateAnswerTest
    [Test]
    public async Task ARefusalThatComesLateOpensTheFormAgainAsItWasSent()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("marcus", app: app);
        WaitForNothing(context);
        var page = await Open(context, Stories.Kitchen(app));

        await page.Find("[data-testid='do-propose']").ClickAsync(new());
        page.Find("[data-testid='propose-amount']").Change("9000");
        page.Find("[data-testid='propose-payee']").Change("Marlow & Sons");
        await page.Find("[data-testid='form-propose']").SubmitAsync();

        // The person writes a note while they wait. On the page's dispatcher, since the answer may
        // draw the page again while bUnit is finding the field.
        await page.InvokeAsync(() => page.Find("[data-testid='note-text']").Change("Rang Mr Marlow about the kitchen."));
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='error-amount']").Count == 1, patience);

        await Assert.That(page.Find("[data-testid='form-propose'] [data-testid='error-amount']").TextContent).Contains("past the reserve");
        await Assert.That(page.Find("[data-testid='propose-amount']").GetAttribute("value")).IsEqualTo("9000");
        await Assert.That(page.Find("[data-testid='propose-payee']").GetAttribute("value")).IsEqualTo("Marlow & Sons");

        // It no longer says that it was sent and is being worked on, and the note is as it was.
        await Assert.That(page.FindAll("[data-testid='action-note']")).IsEmpty();
        await Assert.That(page.Find("[data-testid='note-text']").GetAttribute("value")).IsEqualTo("Rang Mr Marlow about the kitchen.");
    }
    // end-snippet

    [Test]
    public async Task ARefusalThatComesLateLeavesAloneWhatThePersonWentOnTo()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("marcus", app: app);
        WaitForNothing(context);
        var page = await Open(context, Stories.Kitchen(app));

        await page.Find("[data-testid='do-propose']").ClickAsync(new());
        page.Find("[data-testid='propose-amount']").Change("9000");
        page.Find("[data-testid='propose-payee']").Change("Marlow & Sons");
        await page.Find("[data-testid='form-propose']").SubmitAsync();

        // On to the reserve before the answer to the payment is in. The page draws itself again when
        // it is, and bUnit does not notice that while it is finding a field, whose handler is then
        // gone. So a field is found and changed on the page's dispatcher, where nothing is drawn
        // between the two.
        await page.Find("[data-testid='do-reserve']").ClickAsync(new());
        await page.InvokeAsync(() => page.Find("[data-testid='reserve-amount']").Change("25000"));

        // The payment was refused, and the page is reading itself again, which is the last it does
        // about it. Ticking a box draws whatever it has come to.
        var work = context.Services.GetRequiredService<ScryPendingWorkStore>();
        var traffic = context.Services.GetRequiredService<Traffic>();
        await page.WaitForStateAsync(
            () => work.Items is [{Status: ScryCommandStatus.Failed}] &&
                  traffic.Requests
                      .SkipWhile(_ => _.Path != $"{ApiHost.QueryRoute}/command")
                      .Any(_ => _.Path == $"{ApiHost.QueryRoute}/batch"),
            patience);
        await page.InvokeAsync(() => page.Find("[data-testid='note-privileged']").Change(true));

        await Assert.That(page.Find("[data-testid='reserve-amount']").GetAttribute("value")).IsEqualTo("25000");
        await Assert.That(page.FindAll("[data-testid='error-amount']")).IsEmpty();
        await Assert.That(page.FindAll("[data-testid='form-propose']")).IsEmpty();
    }

    [Test]
    public async Task TheLodgeFormIsToldTheSameByAServerThatIsSlow()
    {
        var app = await writing.Value;
        await using var context = await PageHost.SignedIn("priya", app: app);
        WaitForNothing(context);
        var page = context.Render<LodgePage>();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='lodge-region'] option").Count > 0, patience);

        page.Find("[data-testid='lodge-policy']").Change("POL-NOPE");
        page.Find("[data-testid='lodge-summary']").Change("Garage door forced");
        page.Find("[data-testid='line-item']").Change("Garage door");
        page.Find("[data-testid='line-amount']").Change("640");
        await page.Find("[data-testid='lodge']").SubmitAsync();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='error-policy']").Count == 1, patience);

        await Assert.That(page.Find("[data-testid='error-policy']").TextContent).IsEqualTo("No policy is numbered 'POL-NOPE'.");
        await Assert.That(PageHost.Off(page.Find("[data-testid='lodge-submit']"))).IsFalse();

        // Put right, the page goes to the claim once it hears which one was opened.
        page.Find("[data-testid='lodge-policy']").Change(Seeded.PolicyOf(app, Stories.Roof(app)));
        await page.Find("[data-testid='lodge']").SubmitAsync();
        var navigation = context.Services.GetRequiredService<NavigationManager>();
        await page.WaitForStateAsync(() => navigation.Uri.Contains("/claims/", StringComparison.Ordinal), patience);
    }

    // Every answer comes late to a client that waits no time for one.
    static void WaitForNothing(BunitContext context) =>
        context.Services.GetRequiredService<ScryClient>().CommandWait = TimeSpan.Zero;

    static async Task<IRenderedComponent<ClaimPage>> Open(BunitContext context, int id)
    {
        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, id));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='claim']").Count == 1,
            patience);
        return page;
    }
}

/// <summary>
/// The page the desk is run from: moving an adjuster's claims, and the month-end freeze. One story
/// in order, on a server of its own, since a freeze stops everything else.
/// </summary>
public class DeskPageTests
{
    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    // begin-snippet: brindleDeskPageTest
    [Test]
    public async Task ClaimsAreMovedAndThenTheDeskIsFrozen()
    {
        await using var app = Stories.Remember(await BrindleApp.Start("PageDesk"));
        var roof = Stories.Roof(app);

        // Operations moves Priya's claims to a colleague. The worker does it and says how many.
        await using (var operations = await PageHost.SignedIn("sam", app: app))
        {
            var desk = operations.Render<DeskPage>();
            await desk.WaitForStateAsync(() => desk.FindAll("[data-testid='reassign-from'] option").Count > 0, patience);
            desk.Find("[data-testid='reassign-from']").Change(Seeded.Staff(app, "priya").ToString());
            desk.Find("[data-testid='reassign-to']").Change(Seeded.ColleagueOf(app, "priya").ToString());
            await desk.Find("[data-testid='reassign-submit']").ClickAsync(new());
            await desk.WaitForStateAsync(() => desk.FindAll("[data-testid='reassign-done']").Count == 1, patience);
            await Assert.That(desk.Find("[data-testid='reassign-done']").TextContent).Matches(@"^\d+ claims? moved\.$");

            // Not his to freeze, and the page says whose it is.
            await Assert.That(PageHost.Off(desk.Find("[data-testid='start-freeze']"))).IsTrue();
            await Assert.That(desk.Find("[data-testid='why-not-start']").TextContent).IsEqualTo("The month-end freeze is finance's to start and end.");
        }

        // Finance freezes the desk.
        await using var finance = await PageHost.SignedIn("felix", app: app);
        var page = finance.Render<DeskPage>();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='freeze-reason']").Count == 1, patience);
        page.Find("[data-testid='freeze-reason']").Change("May's books are closing.");
        await page.Find("[data-testid='start-freeze']").ClickAsync(new());
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='end-freeze']").Count == 1, patience);
        const string frozen = "The desk is frozen for month end: May's books are closing.";
        await Assert.That(page.Find("[data-testid='freeze-state']").TextContent.Trim()).IsEqualTo(frozen);

        // An adjuster opening a claim now finds every button off, each with that reason, and can
        // still write a note.
        await using (var adjuster = await PageHost.SignedIn("priya", app: app))
        {
            var claim = adjuster.Render<ClaimPage>(_ => _.Add(opened => opened.Id, roof));
            await claim.WaitForStateAsync(() => claim.FindAll("[data-testid='claim']").Count == 1, patience);
            var buttons = claim.FindAll("[data-testid='actions'] button");
            await Assert.That(buttons).IsNotEmpty();
            await Assert.That(buttons.All(_ => PageHost.Off(_) && _.GetAttribute("data-why") == frozen)).IsTrue();
            await Assert.That(claim.FindAll("[data-testid='form-note']").Count).IsEqualTo(1);
        }

        // And finance ends it.
        await page.Find("[data-testid='end-freeze']").ClickAsync(new());
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='start-freeze']").Count == 1, patience);
        await Assert.That(page.Find("[data-testid='freeze-state']").TextContent).IsEqualTo("The desk is open.");

        // Which is the only way it ends here, so nothing on the page says otherwise.
        await Assert.That(page.FindAll("[data-testid='freeze-lasts']")).IsEmpty();
    }
    // end-snippet

    [Test]
    public async Task WhereAFreezeEndsByItselfThePageSaysWhen()
    {
        await using var app = await BrindleApp.Start("PageFreezeLasts", _ => _["Brindle:FreezeLasts"] = "00:05:00");
        await using var finance = await PageHost.SignedIn("felix", app: app);
        var page = finance.Render<DeskPage>();
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='freeze-reason']").Count == 1, patience);
        await Assert.That(page.Find("[data-testid='freeze-lasts']").TextContent).IsEqualTo("A freeze ends by itself after 5 minutes, or sooner if finance ends it.");

        page.Find("[data-testid='freeze-reason']").Change("May's books are closing.");
        await page.Find("[data-testid='start-freeze']").ClickAsync(new());
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='end-freeze']").Count == 1, patience);

        await Assert.That(page.Find("[data-testid='freeze-lasts']").TextContent).IsEqualTo("It ends by itself 5 minutes after it started, or sooner if finance ends it.");
    }
}
