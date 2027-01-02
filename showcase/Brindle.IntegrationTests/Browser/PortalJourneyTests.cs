/// <summary>
/// What a customer does at the portal, and what the desk does that reaches them there. A topology
/// of its own, since every test here writes, and one test at a time, since the freeze stops the
/// others' commands.
/// </summary>
[Category("Browser")]
[NotInParallel(nameof(PortalJourneyTests))]
public class PortalJourneyTests :
    PortalBrowserTests
{
    [ClassDataSource<ListedTopology>(Shared = SharedType.PerClass)]
    public required Topology Writing { get; init; }

    protected override Topology Running => Writing;

    // begin-snippet: brindlePortalLodgeTest
    [Test]
    public async Task PortalClaimRefused()
    {
        var page = await Customer("harriet", "#/new");
        await page.Locator("[data-testid='lodge-form'][data-ready='true']").WaitForAsync(timeout: slow);
        ExpectARefusedCommand();

        // A loss next week, and a line that says neither what it is nor what it cost.
        await page.Locator("#lossDate").FillAsync("2026-06-08");
        await page.Locator("#summary").FillAsync("Garden shed broken into overnight");
        await page.Locator("[data-testid='send']").ClickAsync();

        // Each thing wrong is beside what it is about, in the server's words: the form has no
        // rules of its own to have said them with.
        await Assertions.Expect(page.Locator("[data-member='lossDate'] .field-error")).ToContainTextAsync("The loss cannot be in the future.");
        await Assertions.Expect(page.Locator("[data-testid='line'] .field-error")).ToContainTextAsync("Say what this is.");
        await Assertions.Expect(page.Locator("[data-testid='line'] .field-error")).ToContainTextAsync("An amount is more than nothing.");

        // And each box is tied to what was said of it, with whoever sent the form put in the first.
        await Assertions.Expect(page.Locator("#lossDate")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("#lossDate")).ToHaveAccessibleDescriptionAsync("The loss cannot be in the future.");
        await Assertions.Expect(page.Locator("[data-testid='line'] [name='amount']")).ToHaveAttributeAsync("aria-invalid", "true");

        await Verify(await Capture(page, whole: true), "png");
    }
    // end-snippet

    [Test]
    [DependsOn(nameof(PortalClaimRefused))]
    public async Task AClaimIsMadeAndThenWithdrawn()
    {
        var page = await Customer("harriet", "#/new");
        await page.Locator("[data-testid='lodge-form'][data-ready='true']").WaitForAsync(timeout: slow);

        await page.Locator("#lossDate").FillAsync("2026-05-28");
        await page.Locator("#summary").FillAsync("Garden shed broken into overnight");
        await page.Locator("[data-testid='add-line']").ClickAsync();
        var lines = page.Locator("[data-testid='line']");
        await lines.Nth(0).Locator("[name='item']").FillAsync("Shed door and lock");
        await lines.Nth(0).Locator("[name='amount']").FillAsync("450");
        await lines.Nth(1).Locator("[name='item']").FillAsync("Lawnmower");
        await lines.Nth(1).Locator("[name='amount']").FillAsync("1,200.50");
        await page.Locator("[data-testid='send']").ClickAsync();

        // The command's answer was the new claim's key, and the page went to it.
        await Assertions.Expect(page).ToHaveURLAsync(new Regex(@"#/claims/\d+$"), timeout: slow);
        await FileLoaded(page);
        await Assertions.Expect(page.Locator("[data-testid='number']")).ToHaveTextAsync(new Regex(@"^BR-2026-\d{6}$"));
        await Assertions.Expect(page.Locator("[data-testid='status']")).ToHaveTextAsync("Received");
        await Assertions.Expect(page.Locator("[data-testid='handler']")).ToHaveTextAsync("Not yet given to an adjuster");
        await Assertions.Expect(page.Locator("[data-testid='claim-file']")).ToContainTextAsync("£1,650.50");

        // Too short a reason is an error about that one field, and nothing was withdrawn.
        ExpectARefusedCommand();
        var withdraw = page.Locator("[data-testid='withdraw']");
        await Assertions.Expect(withdraw).ToBeEnabledAsync();
        await page.Locator("#reason").FillAsync("no");
        await withdraw.ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='withdraw-error']")).Not.ToBeEmptyAsync();
        await Assertions.Expect(page.Locator("#reason")).ToBeFocusedAsync();
        await Assertions.Expect(page.Locator("[data-testid='status']")).ToHaveTextAsync("Received");

        await page.Locator("#reason").FillAsync("The lawnmower turned up next door.");
        await page.Locator("[data-testid='withdraw']").ClickAsync();

        // Closed, and the button that closed it is off with the reason the command's policy gives
        // for this row: the same words a refused command would have come back with.
        await Assertions.Expect(page.Locator("[data-testid='status']")).ToHaveTextAsync("Withdrawn", timeout: slow);
        await Assertions.Expect(page.Locator("[data-testid='withdraw']")).ToBeDisabledAsync();
        await Assertions.Expect(page.Locator("[data-testid='withdraw-note']")).ToHaveTextAsync("It is already closed.");
    }

    [Test]
    [DependsOn(nameof(AClaimIsMadeAndThenWithdrawn))]
    public async Task WhatSomebodyIsTypingOutlastsTheDeskMovingTheirClaimOn()
    {
        var roof = await Claim("Roof tiles lifted in overnight gale", 4800);
        var page = await Customer("harriet", $"#/claims/{roof}");
        await FileLoaded(page);
        var reason = page.Locator("#reason");
        await reason.FocusAsync();
        await page.Keyboard.TypeAsync("The landlord");

        // Her claim is given to somebody else at the desk, and her page is drawn again to say so.
        var supervisor = await Writing.As("marcus");
        var adjusters = await supervisor.Query.ReadAdjusters();
        var priya = adjusters.Single(_ => _.Name == "Priya Nair");
        var colleague = adjusters.First(_ => _.Region == priya.Region && _.Id != priya.Id);
        foreach (var adjuster in new[] {colleague, priya})
        {
            var sent = await supervisor.Query.Commands.AssignClaim(
                new()
                {
                    Id = roof,
                    AdjusterId = adjuster.Id
                });
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assertions.Expect(page.Locator("[data-testid='handler']")).ToHaveTextAsync(adjuster.Name, timeout: slow);

            // She is where she was, with what she had typed, and goes on from the end of it.
            await Assertions.Expect(reason).ToBeFocusedAsync();
            await page.Keyboard.TypeAsync(" is");
        }

        await Assertions.Expect(reason).ToHaveValueAsync("The landlord is is");
    }

    // begin-snippet: brindlePortalLiveTest
    [Test]
    [DependsOn(nameof(WhatSomebodyIsTypingOutlastsTheDeskMovingTheirClaimOn))]
    public async Task WhatTheDeskDoesReachesTheCustomersOpenPages()
    {
        var roof = await Claim("Roof tiles lifted in overnight gale", 4800);

        // Two windows: her list of claims, and the claim itself.
        var list = await Customer("harriet");
        await ListLoaded(list);
        var file = await Customer("harriet", $"#/claims/{roof}");
        await FileLoaded(file);
        var row = list.Locator("[data-testid='claim']", hasText: "Roof tiles lifted in overnight gale");
        await Assertions.Expect(row.Locator("[data-testid='status']")).ToHaveTextAsync("Being assessed");

        // Her adjuster, at the desk, closes the claim.
        var adjuster = await Writing.As("priya");
        var sent = await adjuster.Query.Commands.WithdrawClaim(
            new()
            {
                Id = roof,
                Reason = "Customer rang: the landlord is paying."
            });
        await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Completed);

        // Nothing was pressed in either window.
        await Assertions.Expect(row.Locator("[data-testid='status']")).ToHaveTextAsync("Withdrawn", timeout: slow);
        await Assertions.Expect(file.Locator("[data-testid='status']")).ToHaveTextAsync("Withdrawn", timeout: slow);
        await Assertions.Expect(file.Locator("[data-testid='tracker'] li")).ToHaveCountAsync(2);
    }
    // end-snippet

    [Test]
    [DependsOn(nameof(WhatTheDeskDoesReachesTheCustomersOpenPages))]
    public async Task WhileTheDeskIsFrozenThePortalTakesNoClaims()
    {
        var finance = await Writing.As("felix");
        var started = await finance.Query.Commands.StartFreeze(
            new()
            {
                Reason = "May's books are closing."
            });
        await Assert.That(started.Status).IsEqualTo(ScryCommandStatus.Completed);

        try
        {
            var page = await Customer("harriet", "#/new");
            await page.Locator("[data-testid='lodge-form'][data-ready='true']").WaitForAsync(timeout: slow);

            // The server's reason, across the page, and the form's button off.
            await Assertions.Expect(page.Locator("[data-testid='frozen']")).ToContainTextAsync("May's books are closing.");
            await Assertions.Expect(page.Locator("[data-testid='send']")).ToBeDisabledAsync();
        }
        finally
        {
            await finance.Query.Commands.EndFreeze(new());
        }
    }
}
