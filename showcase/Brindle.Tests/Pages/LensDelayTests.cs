/// <summary>The Lens's switch for slow commands: where it is offered, and what choosing it has the tab send.</summary>
public class LensDelayTests
{
    [Test]
    public async Task ChoosingADelayHasThisTabsCommandsAskForItUntilTheLensIsOff()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        var lens = context.Services.GetRequiredService<LensState>();
        var asked = context.Services.GetRequiredService<CommandDelay>();
        var toggle = context.Render<LensToggle>();
        var panel = context.Render<LensInspector>();
        await panel.InvokeAsync(lens.ShowTimeline);

        await Assert.That(Chosen(panel)).IsEqualTo("Off");
        await Assert.That(toggle.FindAll("[data-testid='lens-held']")).IsEmpty();

        await panel.Find("[data-testid='lens-delay-5']").ClickAsync(new());

        await Assert.That(Chosen(panel)).IsEqualTo("5 seconds");
        await Assert.That(asked.Seconds).IsEqualTo(5);

        // Kept for the tab, and said beside the button that opens the panel, since it goes on with
        // the panel closed.
        var kept = context.JSInterop.Invocations["sessionStorage.setItem"][^1];
        await Assert.That(kept.Arguments).IsEquivalentTo(new object?[]
        {
            "brindle.delay",
            "5"
        }, CollectionOrdering.Matching);
        await Assert.That(toggle.Find("[data-testid='lens-held']").TextContent).IsEqualTo("commands held 5 s");

        // With the Lens off nothing is slow, and on again it is as it was.
        await panel.InvokeAsync(lens.Toggle);
        await Assert.That(asked.Seconds).IsEqualTo(0);
        await panel.InvokeAsync(lens.Toggle);
        await Assert.That(asked.Seconds).IsEqualTo(5);
    }

    [Test]
    public async Task ATabThatChoseADelayStillHasItAfterAReload()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        context.JSInterop
            .Setup<string?>("sessionStorage.getItem", "brindle.delay")
            .SetResult("15");

        await context.Services.GetRequiredService<LensState>().Load();

        await Assert.That(context.Services.GetRequiredService<CommandDelay>().Seconds).IsEqualTo(15);
    }

    [Test]
    public async Task OnlyACommandAsksToBeHeld()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus", lens: true);
        context.Services.GetRequiredService<CommandDelay>().Seconds = 5;
        var asking = new List<string>();
        context.Services.GetRequiredService<Traffic>().Before = request =>
        {
            if (request.Headers.Contains(CommandDelay.Header))
            {
                asking.Add(request.RequestUri!.AbsolutePath);
            }
        };

        // A page full of queries, and not one of them slowed.
        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, Stories.Kitchen(app)));
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='claim']").Count == 1, TimeSpan.FromSeconds(20));

        await Assert.That(asking).IsEmpty();
    }

    [Test]
    public async Task AServerThatHoldsNothingIsNotOfferedTheChoice()
    {
        await using var context = await PageHost.SignedIn("marcus", lens: true, app: await DelayedCommandTests.Prompt.Value);
        var panel = context.Render<LensInspector>();
        await panel.InvokeAsync(context.Services.GetRequiredService<LensState>().ShowTimeline);

        await Assert.That(panel.FindAll("[data-testid='lens-exchanges']").Count).IsEqualTo(1);
        await Assert.That(panel.FindAll("[data-testid='lens-delay']")).IsEmpty();
    }

    static string Chosen(IRenderedComponent<LensInspector> panel) =>
        panel.Find("[data-testid='lens-delay'] [aria-pressed='true']").TextContent.Trim();
}
