using Sample.WebClient.Pages;

/// <summary>
/// The real /commands page against the real pipeline and the sample's own handlers. The page sends and
/// never re-reads, so every change these wait for arrives as the live query's next answer — which is
/// what is being pinned, along with each command's outcome in the status line.
/// </summary>
/// <remarks>
/// A server of its own, since these write. Tests that delete work on rows they hired themselves, so
/// no test depends on another having left the seed alone. The client stops waiting after two seconds,
/// far longer than any handler here takes but the slow rename's four, so an answer these expect inline
/// stays inline on a loaded machine, and the pending path is still real.
/// </remarks>
[NotInParallel]
public class CommandsPageTests
{
    static ScryTestServer server = null!;

    static string[] seeded = ["Aaron", "Alice", "Bob", "Carol"];

    [Before(Class)]
    public static async Task StartServer() =>
        server = await ScryTestServer.StartAsync(liveQueries: true, commands: true, slowDelay: TimeSpan.FromSeconds(4));

    [After(Class)]
    public static async Task StopServer() =>
        await server.DisposeAsync();

    [Test]
    public async Task RendersEachRowWithItsButtons()
    {
        await using var context = Context(server);
        var page = await Ready(context);

        var row = Row(page, "Carol")!;
        using (Assert.Multiple())
        {
            await Assert.That(row.QuerySelector(".toggle")!.TextContent).IsEqualTo("Deactivate");
            await Assert.That(row.QuerySelector(".rename")!.HasAttribute("disabled")).IsFalse();
            await Assert.That(page.Find("#create-submit").HasAttribute("disabled")).IsFalse();
        }
    }

    // The Delete button is the row's CanDeleteEmployee: the policy's condition, decided in the database.
    [Test]
    public async Task OnlyAnInactiveRowCanBeDeleted()
    {
        await using var context = Context(server);
        var page = await Ready(context);

        var deletable = seeded.Where(_ => !Row(page, _)!.QuerySelector(".delete")!.HasAttribute("disabled"));

        await Assert.That(deletable).IsEquivalentTo(["Bob"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DeactivatingARowEnablesItsDeleteAsTheNextAnswer()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        var name = await Hire(page, "Deactivated");

        await Row(page, name)!.QuerySelector(".toggle")!.ClickAsync(new());

        await page.WaitForStateAsync(() => Row(page, name)?.QuerySelector(".delete")?.HasAttribute("disabled") == false, patience);
        await Assert.That(Row(page, name)!.QuerySelector(".active")!.TextContent).IsEqualTo("no");
    }

    [Test]
    public async Task DeletingARowRemovesItAsTheNextAnswer()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        var name = await Hire(page, "Deleted");
        await Row(page, name)!.QuerySelector(".toggle")!.ClickAsync(new());
        await page.WaitForStateAsync(() => Row(page, name)?.QuerySelector(".delete")?.HasAttribute("disabled") == false, patience);

        await Row(page, name)!.QuerySelector(".delete")!.ClickAsync(new());

        await page.WaitForStateAsync(() => Row(page, name) is null, patience);
        await Assert.That(Status(page)).IsEqualTo($"Deleted {name}.");
    }

    // Refused by the handler, which says why in words of its own: the one failure the sample shows.
    [Test]
    public async Task DeletingAManagerFailsWithTheHandlersMessage()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        var name = await Hire(page, "Manager");
        var id = int.Parse(Row(page, name)!.GetAttribute("data-id")!, CultureInfo.InvariantCulture);
        await using (var data = server.NewContext())
        {
            data.Employees.Add(
                new()
                {
                    Name = $"{name} report",
                    DepartmentId = 1,
                    ManagerId = id,
                    Active = true
                });
            await data.SaveChangesAsync();
        }

        await Row(page, name)!.QuerySelector(".toggle")!.ClickAsync(new());
        await page.WaitForStateAsync(() => Row(page, name)?.QuerySelector(".delete")?.HasAttribute("disabled") == false, patience);
        await Row(page, name)!.QuerySelector(".delete")!.ClickAsync(new());

        await page.WaitForStateAsync(() => Status(page).Contains("manages others"), patience);
        await Assert.That(Row(page, name)).IsNotNull();
    }

    // The typed outcome: the new row's id, read off the result the handler answered with.
    [Test]
    public async Task HiringAnswersWithTheNewRowsId()
    {
        await using var context = Context(server);
        var page = await Ready(context);

        var name = await Hire(page, "Hired");

        var id = Row(page, name)!.GetAttribute("data-id");
        await Assert.That(Status(page)).IsEqualTo($"Hired {name} as #{id}.");
    }

    // One file of rules, compiled into the page and into the server: what the page says of a hire it
    // does not send is what the server says of one sent past it.
    [Test]
    public async Task ThePageAndTheServerSayTheSameOfAHireTheRulesRefuse()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        await page.Find("#create-name")
            .ChangeAsync(
                new()
                {
                    Value = "   "
                });

        await page.Find("#create").SubmitAsync();
        var onPage = HireErrors(page);
        var outcome = await Send(context, "   ", departmentId: 1);

        using (Assert.Multiple())
        {
            await Assert.That(onPage).IsEquivalentTo(["Say who to hire."], CollectionOrdering.Matching);
            // Nothing was sent, so there is no outcome to say.
            await Assert.That(Status(page)).IsEmpty();
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Errors).IsEquivalentTo(
                [
                    new CommandError("Say who to hire.")
                    {
                        Member = "Name"
                    }
                ],
                CollectionOrdering.Matching);
        }
    }

    // The server's validator includes the shared rules and adds one of its own, and the sender hears
    // from both at once.
    [Test]
    public async Task TheServerAddsTheRuleOnlyItCanAsk()
    {
        await using var context = Context(server);

        var outcome = await Send(context, "   ", departmentId: 999);

        await Assert.That(outcome.Errors).IsEquivalentTo(
            [
                new CommandError("Say who to hire.")
                {
                    Member = "Name"
                },
                new CommandError("There is no such department.")
                {
                    Member = "DepartmentId"
                }
            ],
            CollectionOrdering.Matching);
    }

    // A hire the page was told off for is put right and sent, and the page stops saying it was wrong.
    [Test]
    public async Task APutRightHireClearsWhatThePageSaid()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        await page.Find("#create").SubmitAsync();
        await Assert.That(HireErrors(page)).HasSingleItem();

        await Hire(page, "Corrected");

        await Assert.That(HireErrors(page)).IsEmpty();
    }

    // Past the client's wait the rename is the pending-work panel's, which follows it until it lands —
    // and the table shows it landing, as the next answer.
    [Test]
    public async Task ASlowRenameWaitsInThePanelAndThenLands()
    {
        await using var context = Context(server);
        var page = await Ready(context);
        var panel = context.Render<ScryPendingWork>();
        var name = await Hire(page, "Renamed");
        var renamed = $"{name} slowly";
        await page.Find("#rename-to")
            .ChangeAsync(
                new()
                {
                    Value = renamed
                });

        await Row(page, name)!.QuerySelector(".rename")!.ClickAsync(new());

        await page.WaitForStateAsync(() => Status(page).Contains("taking a while"), patience);
        await panel.WaitForStateAsync(() => PanelStatus(panel) == "pending", patience);
        await page.WaitForStateAsync(() => Row(page, renamed) is not null, patience);
        await panel.WaitForStateAsync(() => PanelStatus(panel) == "done", patience);
    }

    // A caller the create policy refuses is shown a disabled Hire, from the capabilities the page
    // waited for rather than from a refusal.
    [Test]
    public async Task HiringIsDisabledWhereThePolicyRefusesIt()
    {
        await using var refusing = await ScryTestServer.StartAsync(liveQueries: true, commands: true, allowCreate: false, databaseSuffix: "NoCreate");
        await using var context = Context(refusing);
        var page = await Ready(context);

        await Assert.That(page.Find("#create-submit").HasAttribute("disabled")).IsTrue();
    }

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static int hires;

    // Hires through the page's own form and waits for the row to arrive as the next answer.
    static async Task<string> Hire(IRenderedComponent<Commands> page, string prefix)
    {
        var name = $"{prefix} {Interlocked.Increment(ref hires)}";
        await page.Find("#create-name")
            .ChangeAsync(
                new()
                {
                    Value = name
                });
        await page.Find("#create").SubmitAsync();
        await page.WaitForStateAsync(() => Row(page, name) is not null, patience);
        return name;
    }

    // Straight to the server, as a client that never ran the rules would.
    static async Task<ScryCommandOutcome> Send(BunitContext context, string name, int departmentId) =>
        await context.Services
            .GetRequiredService<ScryQuery>()
            .Commands
            .CreateEmployee(
                new()
                {
                    Name = name,
                    DepartmentId = departmentId,
                    Status = Scry.Generated.Status.FullTime
                });

    static IReadOnlyList<string> HireErrors(IRenderedComponent<Commands> page) =>
        [.. page.FindAll(".hire-error").Select(_ => _.TextContent)];

    static async Task<IRenderedComponent<Commands>> Ready(BunitContext context)
    {
        var page = context.Render<Commands>();
        await page.WaitForStateAsync(() => page.Find("#employees").GetAttribute("data-ready") == "true", patience);
        return page;
    }

    static AngleSharp.Dom.IElement? Row(IRenderedComponent<Commands> page, string name) =>
        page.FindAll("#employees tbody tr")
            .FirstOrDefault(_ => _.QuerySelector(".name")?.TextContent == name);

    static string Status(IRenderedComponent<Commands> page) =>
        page.Find("[data-testid=command-status]").TextContent;

    static string? PanelStatus(IRenderedComponent<ScryPendingWork> panel)
    {
        var items = panel.FindAll("[data-testid=pending-work] li");
        if (items.Count == 0)
        {
            return null;
        }

        return items[^1].GetAttribute("data-status");
    }

    static BunitContext Context(ScryTestServer server)
    {
        var context = new BunitContext();
        var services = context.Services;
        var client = server.CreateScryClient();
        client.CommandWait = TimeSpan.FromSeconds(2);
        client.PendingWork.CompletedLinger = TimeSpan.FromMinutes(1);
        services.AddSingleton(client);
        services.AddSingleton(client.PendingWork);
        services.AddSingleton<ScryQuery>();
        return context;
    }
}
