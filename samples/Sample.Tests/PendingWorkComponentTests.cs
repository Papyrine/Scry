/// <summary>
/// The pending-work panel over a scripted command server: nothing while there is nothing to show, open
/// as a command goes pending, and each command shown to its end — done, failed, or lost track of.
/// </summary>
[NotInParallel]
public class PendingWorkComponentTests
{
    static RenameThing Rename => new()
    {
        Id = 5,
        Name = "Renamed"
    };

    [Test]
    public async Task IdleShowsNothing()
    {
        await using var context = new BunitContext();
        var client = new CommandStub().Client();

        var component = context.Render<ScryPendingWork>(_ => _.Add(panel => panel.Store, client.PendingWork));

        using (Assert.Multiple())
        {
            await Assert.That(component.Find("link").GetAttribute("href")).IsEqualTo(ScryCommandStyles.DefaultHref);
            await Assert.That(component.FindAll("button, aside")).IsEmpty();

            // There before it has anything to say: a region that arrives with its words in it is not
            // spoken.
            await Assert.That(Said(component)).IsEmpty();
        }
    }

    [Test]
    public async Task ANullStylesheetLinksNone()
    {
        await using var context = new BunitContext();
        var client = new CommandStub().Client();

        var component = context.Render<ScryPendingWork>(
            _ => _
                .Add(panel => panel.Store, client.PendingWork)
                .Add(panel => panel.StylesHref, null));

        await Assert.That(component.FindAll("link")).IsEmpty();
    }

    // The panel opens by itself, so nothing the person did says to a screen reader that it has. The
    // status region does: once as the command goes pending and once as it ends, and not for each second
    // in between.
    [Test]
    public async Task SaysWhatBecomesOfACommand()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await Rendered(component, () => Said(component) == "RenameThing · Thing 5: pending.");

        await held.Send(CommandStub.Result(CommandStatus.Failed, error: "The manager still has reports."));
        await Rendered(component, () => Said(component) == "RenameThing · Thing 5: failed. The manager still has reports.");

        await component.Find("[data-testid=pending-work-clear]").ClickAsync(new());
        await Rendered(component, () => Said(component).Length == 0);
    }

    // Opening by itself takes the focus from nobody. Opened and closed by hand, it takes away the
    // button that was pressed, so the focus goes to what replaced it.
    [Test]
    public async Task MovesTheFocusOnlyWhenOpenedOrClosedByHand()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await Rendered(component, () => Status(component) == "pending");
        context.JSInterop.VerifyNotInvoke(focus);

        await component.Find("[data-testid=pending-work]").KeyDownAsync(Key.Escape);
        var launcher = component.Find("[data-testid=pending-work-toggle]");
        await Assert.That(launcher.GetAttribute("aria-label")).IsEqualTo("Work 1, show pending work");
        context.JSInterop.VerifyInvoke(focus, 1);

        await launcher.ClickAsync(new());
        await Assert.That(component.FindAll("[data-testid=pending-work]")).Count().IsEqualTo(1);
        context.JSInterop.VerifyInvoke(focus, 2);
    }

    // What ElementReference.FocusAsync calls.
    const string focus = "Blazor._internal.domWrapper.focus";

    [Test]
    public async Task OpensWhenACommandGoesPending()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;

        await Rendered(component, () => Status(component) == "pending");

        var item = component.Find("[data-testid=pending-work] li");
        using (Assert.Multiple())
        {
            await Assert.That(item.GetAttribute("data-command")).IsEqualTo("RenameThing");
            await Assert.That(item.TextContent).Contains("RenameThing · Thing 5");
            await Assert.That(component.Find("[data-testid=pending-work-count]").TextContent).IsEqualTo("1");
        }
    }

    [Test]
    public async Task StaysShutWhenNotToOpenByItself()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step(), autoOpen: false);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;

        await Rendered(component, () => component.FindAll("[data-testid=pending-work-toggle]").Count == 1);

        await Assert.That(component.FindAll("[data-testid=pending-work]")).IsEmpty();
    }

    // A linger longer than the test, so the done state is still drawn whenever the test looks: with a
    // short one, a test running late can find it already gone.
    [Test]
    public async Task ACompletedCommandIsShownDone()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());
        client.PendingWork.CompletedLinger = TimeSpan.FromMinutes(1);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await held.Send(CommandStub.Result(CommandStatus.Completed));

        await Rendered(component, () => Status(component) == "done");
    }

    // Unlike a failure, which waits to be read, a completed command leaves the panel by itself.
    [Test]
    public async Task ACompletedCommandLeavesByItself()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());
        client.PendingWork.CompletedLinger = TimeSpan.FromMilliseconds(50);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await Rendered(component, () => Status(component) == "pending");
        await held.Send(CommandStub.Result(CommandStatus.Completed));

        await Rendered(component, () => component.FindAll("aside, button").Count == 0);
    }

    [Test]
    public async Task AFailedCommandShowsWhy()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await held.Send(CommandStub.Result(CommandStatus.Failed, error: "The manager still has reports."));

        await Rendered(component, () => Status(component) == "failed");

        await Assert.That(component.Find("[data-testid=pending-work-error]").TextContent).IsEqualTo("The manager still has reports.");
    }

    // Cut, asked for again, and not found: the panel says so rather than leaving it pending for ever.
    [Test]
    public async Task ACommandLostTrackOfIsShownUnknown()
    {
        var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(
            context,
            held.Step(),
            CommandStub.Refusal(HttpStatusCode.NotFound, ScryErrorCode.NotFound, "The command is not one this server holds."));

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await held.DisposeAsync();

        await Rendered(component, () => Status(component) == "unknown");

        await Assert.That(component.Find("[data-testid=pending-work-error]").TextContent).Contains("may have run");
    }

    [Test]
    public async Task ClosesToItsLauncherAndClearsWhatFinished()
    {
        await using var held = new HeldReceipts();
        await using var context = new BunitContext();
        var (component, client, stub) = Panel(context, held.Step());

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;
        await held.Send(CommandStub.Result(CommandStatus.Failed, error: "No."));
        await Rendered(component, () => Status(component) == "failed");

        await component.Find("[data-testid=pending-work-close]").ClickAsync(new());
        await Assert.That(component.FindAll("[data-testid=pending-work]")).IsEmpty();

        await component.Find("[data-testid=pending-work-toggle]").ClickAsync(new());
        await component.Find("[data-testid=pending-work-clear]").ClickAsync(new());

        await Rendered(component, () => component.FindAll("aside, button").Count == 0);
    }

    // Registered beside the client, the panel needs nothing passed to it.
    [Test]
    public async Task FindsTheStoreRegisteredBesideTheClient()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        await using var context = new BunitContext();
        var services = context.Services;
        services.AddScoped(_ => new HttpClient(stub.Handler()) {BaseAddress = new("http://localhost")});
        services.AddScryClient("/api/query");
        var client = services.GetRequiredService<ScryClient>();
        client.CommandWait = TimeSpan.Zero;

        var component = context.Render<ScryPendingWork>();
        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;

        await Rendered(component, () => component.FindAll("[data-testid=pending-work] li").Count == 1);
    }

    // With the mailbox on, the panel lists what the caller sent from somewhere else, marked as that,
    // and shows it to its end as it does a command this page sent.
    [Test]
    public async Task WithTheMailboxOnListsWhatWasSentElsewhere()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub();
        stub.Hold(held);
        await using var context = new BunitContext();
        var services = context.Services;
        services.AddScoped(_ => new HttpClient(stub.Handler()) {BaseAddress = new("http://localhost")});
        services.AddScryClient("/api/query");
        var id = Guid.NewGuid();

        var component = context.Render<ScryPendingWork>(_ => _.Add(_ => _.Mailbox, true));
        await held.Send(CommandStub.Listing(CommandStub.Entry(id)));
        await Rendered(component, () => Status(component) == "pending");

        var item = component.Find("[data-testid=pending-work] li");
        using (Assert.Multiple())
        {
            await Assert.That(item.GetAttribute("data-command")).IsEqualTo("RenameThing");
            await Assert.That(item.QuerySelector(".scry-commands-elsewhere")).IsNotNull();
            await Assert.That(item.QuerySelector(".scry-commands-name")!.TextContent).Contains("Thing 5");
        }

        await held.Send(CommandStub.Listing(CommandStub.Entry(id, CommandStatus.Failed, "Out of stock.")));
        await Rendered(component, () => Status(component) == "failed");

        await Assert.That(component.Find("[data-testid=pending-work-error]").TextContent).IsEqualTo("Out of stock.");
        await Until(() => stub.Acknowledged.Contains(id));
    }

    // A server that keeps no mailbox leaves the panel what it is without one.
    [Test]
    public async Task WithTheMailboxOnAndNoneKeptStillListsItsOwnCommands()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        await using var context = new BunitContext();
        var services = context.Services;
        services.AddScoped(_ => new HttpClient(stub.Handler()) {BaseAddress = new("http://localhost")});
        services.AddScryClient("/api/query");
        var client = services.GetRequiredService<ScryClient>();
        client.CommandWait = TimeSpan.Zero;

        var component = context.Render<ScryPendingWork>(_ => _.Add(_ => _.Mailbox, true));
        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        await sending;

        await Rendered(component, () => component.FindAll("[data-testid=pending-work] li").Count == 1);
        await Assert.That(component.FindAll(".scry-commands-elsewhere")).IsEmpty();
    }

    static string Said(IRenderedComponent<ScryPendingWork> component) =>
        component.Find("[data-testid=pending-work-status]").TextContent.Trim();

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    // Waited for by predicate rather than by assertion: NUnit records a failed assertion as the test's
    // failure even where bUnit catches it to try again after the next render.
    static Task Rendered(IRenderedComponent<ScryPendingWork> component, Func<bool> reached) =>
        component.WaitForStateAsync(reached, patience);

    static string? Status(IRenderedComponent<ScryPendingWork> component)
    {
        var items = component.FindAll("[data-testid=pending-work] li");
        if (items.Count == 0)
        {
            return null;
        }

        return items[0].GetAttribute("data-status");
    }

    static (IRenderedComponent<ScryPendingWork> Component, ScryClient Client, CommandStub Stub) Panel(
        BunitContext context,
        Func<Guid, HttpResponseMessage> first,
        Func<Guid, HttpResponseMessage>? second = null,
        bool autoOpen = true)
    {
        var stub = second is null ? new CommandStub(first) : new CommandStub(first, second);
        var client = stub.Client(commandWait: TimeSpan.Zero);
        var component = context.Render<ScryPendingWork>(
            _ => _
                .Add(panel => panel.Store, client.PendingWork)
                .Add(panel => panel.AutoOpen, autoOpen));
        return (component, client, stub);
    }

    static async Task Until(Func<bool> reached)
    {
        var started = DateTime.UtcNow;
        while (!reached())
        {
            await Assert.That(DateTime.UtcNow - started).IsLessThan(patience).Because("Waited too long.");
            await Task.Delay(10);
        }
    }
}
