# Messaging

Work that takes longer than a request: who does it, how it gets there, and how the person who asked is told.

Three of Brindle's [commands](commands.md) are slow. Sending a payment waits on the bank, a fraud screening run reads a customer's whole history, and moving an adjuster's claims touches as many rows as they have. None of them is done by the API. The node that accepts one checks it as it checks any command, hands it to [Wolverine](https://wolverinefx.net), and answers; a worker process does the work; and what became of it is kept for the person who sent it.


## The path of a payment

1. Finance presses Issue. The browser sends `IssuePayment` to whichever API node the gateway picks.
1. That node asks everything it asks of any command: the freeze, whether this caller is finance, whether the payment is there and approved. A refusal ends here, and nothing is queued.
1. The command is recorded in the mailbox as accepted, and put on the `work` queue.
1. The node waits a second for the worker (`CommandSyncWindow`). The bank takes longer, so it answers `Pending`.
1. The worker takes the command, sends the payment, saves, and puts a report on the `done` queue.
1. Whichever API node reads the report finishes the command: the mailbox is told, the payment's row is announced as changed, and the audit gets its second entry.
1. Every window finance has open is told by its mailbox stream, and the page that sent it reads the claim again.

The same payment, with a second window whose stream the other node holds, and that node the first to read the report:

```mermaid
sequenceDiagram
    participant Page as The page finance<br/>pressed Issue on
    participant One as The node the<br/>gateway picked
    participant Messages as Messages database<br/>the queues, the mailbox
    participant Worker as The worker
    participant Two as The other node
    participant Other as Another window<br/>finance has open

    Page->>One: IssuePayment
    Note over One: checks the freeze,<br/>the caller and the payment
    alt refused
        One-->>Page: the refusal, and nothing is queued
    else accepted
        One->>Messages: kept in the mailbox,<br/>then put on the work queue
        Messages->>Worker: IssuePayment
        Note over Worker: sends the payment to the bank,<br/>which takes a few seconds
        One-->>Page: Pending, after one second
        Note over Worker: saves the payment as issued
        Worker->>Messages: a report, on<br/>the done queue
        Messages->>Two: the report
        Two->>Messages: finishes the command in the mailbox
        Note over Two: announces the payment's row,<br/>writes the audit's second entry
        Two-->>Other: Completed
        One->>Messages: asks the mailbox what changed
        One-->>Page: Completed
        Page->>One: reads the claim again
    end
```

<img src="../Brindle.IntegrationTests/Browser/CommandJourneyTests.APaymentIsApprovedAtOneDeskAndSentToTheBankFromAnother.verified.png" border="1" alt="A claim as finance, a moment after pressing Issue: a notice says twelve hundred pounds is on its way to the bank, and a panel at the foot of the page lists the payment as pending work">


## The worker

A host with the claims database, Wolverine, and nothing else. It has no sign-in and serves no queries: the API decided who may do what before it handed the work on.

<!-- snippet: brindleWorker -->
<a id='snippet-brindleWorker'></a>
```cs
var builder = WebApplication.CreateBuilder(args);

// The claims database, and nothing of who is asking: the API checked that before it handed the
// work on.
builder.AddBrindleData();
builder.AddBrindleMessaging(MessagingRole.Worker);
builder.AddBrindleHealth();
builder.AddBrindleTelemetry("brindle-worker");

var app = builder.Build();
app.MapBrindleHealth();

await app.RunAsync();
```
<sup><a href='/showcase/Brindle.Worker/Program.cs#L3-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A handler is a Wolverine handler, and knows nothing of Scry:

<!-- snippet: brindleIssueHandler -->
<a id='snippet-brindleIssueHandler'></a>
```cs
public static class IssuePaymentHandler
{
    public static async Task Handle(IssuePayment command, ClaimsContext data, IOptions<WorkOptions> work, DeskClock clock, Cancel cancel)
    {
        var payment = await data.Payments
            .IgnoreQueryFilters()
            .SingleAsync(_ => _.Id == command.Id, cancel);

        // A bus delivers at least once. A payment already issued is left as it is, so being handed
        // the same command again sends nothing to the bank twice.
        if (payment.Status != PaymentStatus.Approved)
        {
            return;
        }

        // The bank.
        await Task.Delay(work.Value.BankDelay, cancel);

        var now = clock.GetUtcNow();
        payment.Status = PaymentStatus.Issued;
        payment.IssuedAt = now;
        payment.Reference = $"BACS-{now:yyMMdd}-{payment.Id:000000}";
        await data.SaveChangesAsync(cancel);
    }
}
```
<sup><a href='/showcase/Brindle.Server/Messaging/CarriedHandlers.cs#L18-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleIssueHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A bus delivers at least once, so each handler is written to be handed the same command twice. A payment already issued is left alone.

A handler with something to say back sets it as the command's result, and the person who sent the command reads it as the value of their outcome:

<!-- snippet: brindleReassignHandler -->
<a id='snippet-brindleReassignHandler'></a>
```cs
public static class ReassignClaimsHandler
{
    public static async Task Handle(MoveCaseload command, ClaimsContext data, IMessageContext context, Cancel cancel)
    {
        // One statement, however many claims. Run twice, the second moves none.
        var moved = await data.Claims
            .Where(_ => _.AdjusterId == command.FromAdjusterId)
            .Where(_ => _.Status == ClaimStatus.Lodged || _.Status == ClaimStatus.Assessing || _.Status == ClaimStatus.Approved)
            .ExecuteUpdateAsync(_ => _.SetProperty(claim => claim.AdjusterId, command.ToAdjusterId), cancel);

        // What a handler returns, Wolverine sends on as another message. So the command's result
        // is handed over this way, and reaches whoever sent the command as its outcome.
        context.SetScryResult(
            new ClaimsReassigned
            {
                Count = moved
            });
    }
}
```
<sup><a href='/showcase/Brindle.Server/Messaging/CarriedHandlers.cs#L95-L115' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReassignHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## One setup, three shapes

Every host calls the same method and says which role it has. Which transport carries the messages is configuration, so the same handlers run in one process under test and across several when deployed:

<!-- snippet: brindleMessaging -->
<a id='snippet-brindleMessaging'></a>
```cs
public static IHostApplicationBuilder AddBrindleMessaging(this IHostApplicationBuilder builder, MessagingRole role)
{
    var configuration = builder.Configuration;
    var inMemory = InMemory(configuration);

    // In one process the API does the worker's job as well.
    var sends = role == MessagingRole.Api;
    var handles = role == MessagingRole.Worker || inMemory;

    builder.Services.AddDeskClock();
    builder.Services.Configure<WorkOptions>(configuration.GetSection("Brindle:Work"));

    // Outside Development, Wolverine expects the code it runs each handler with to have been
    // written out at build time, and will not start without it. Dynamic compiles it on first
    // use instead, as in Development. (Auto would too, and would also write that code into
    // the project's folder, to be compiled into the next build and go stale there.)
    builder.Services.CritterStackDefaults(_ => _.Production.GeneratedCodeMode = JasperFx.CodeGeneration.TypeLoadMode.Dynamic);

    builder.UseWolverine(
        _ =>
        {
            // Named, not found: a host handles exactly what is listed here.
            _.Discovery.DisableConventionalDiscovery();

            // A handler is handed the claims context, which the container builds through a
            // factory Wolverine cannot write out as code. Allowed, since refusing is the default.
            _.ServiceLocationPolicy = JasperFx.CodeGeneration.Model.ServiceLocationPolicy.AlwaysAllowed;

            // A message on a queue is known by its class's name, and this class had another
            // when the release before put its messages there. Still read under that one.
            _.RegisterMessageType(typeof(MoveCaseload), "Brindle.Model.ReassignClaims");

            if (sends)
            {
                // Hears how each command ended, and finishes it for whoever sent it.
                _.AddScryCommandCompletions();
            }

            if (DelayedCommands.Offered(configuration, builder.Environment))
            {
                // Work as slow as its sender asked for, to watch what the app does meanwhile.
                _.DelayCommands();
            }

            if (handles)
            {
                _.Discovery.IncludeType(typeof(IssuePaymentHandler));
                _.Discovery.IncludeType(typeof(ScreenClaimHandler));
                _.Discovery.IncludeType(typeof(ReassignClaimsHandler));

                // Reports each command's end once its handler returns, and its failure once
                // its retries have run out.
                _.UseScryCommands();
                _.Policies.OnAnyException()
                    .RetryWithCooldown(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1))
                    .Then.MoveToErrorQueue()
                    .AndScryFailure();
            }

            if (inMemory)
            {
                _.PublishMessage<IssuePayment>().ToLocalQueue(WorkQueue);
                _.PublishMessage<ScreenClaim>().ToLocalQueue(WorkQueue);
                _.PublishMessage<MoveCaseload>().ToLocalQueue(WorkQueue);
                return;
            }

            if (Transport(configuration) == MessageTransport.AzureServiceBus)
            {
                ServiceBus(_, configuration, sends, handles);
                return;
            }

            // Queues that are tables. Nothing to install, and what is waiting survives any
            // process stopping.
            _.UseSqlServerPersistenceAndTransport(Connection(configuration), MessageStore.WolverineSchema);

            if (sends)
            {
                _.PublishMessage<IssuePayment>().ToSqlServerQueue(WorkQueue);
                _.PublishMessage<ScreenClaim>().ToSqlServerQueue(WorkQueue);
                _.PublishMessage<MoveCaseload>().ToSqlServerQueue(WorkQueue);

                // Any node may take a report: the mailbox is in a database they share, so
                // whichever does can finish a command another node accepted.
                _.ListenToSqlServerQueue(DoneQueue);
            }

            if (handles)
            {
                _.ListenToSqlServerQueue(WorkQueue);
                _.PublishMessage<WolverineCommandCompleted>().ToSqlServerQueue(DoneQueue);
            }
        });

    return builder;
}
```
<sup><a href='/showcase/Brindle.Server/Messaging/BrindleMessaging.cs#L71-L171' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMessaging' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

| `Messaging:Transport` | Queues | Mailbox | Who handles | Used by |
| --- | --- | --- | --- | --- |
| `InMemory` (the default) | Wolverine's local queues | In memory | The API itself | [Tests](scenario-tests.md) |
| `SqlServer` | Tables in the messages database | A table in the messages database | The worker | [Integration tests](scenario-integration-tests.md), [running locally](scenario-run-locally.md) |

Three things in that method were found by running it, and are worth knowing before changing it:

- **A handler is handed the claims context**, which the container builds through a factory. Wolverine writes each handler's plumbing as code and refuses, by default, a service it has to ask the container for at runtime. Without `ServiceLocationPolicy.AlwaysAllowed` every command went to the error queue and stayed pending.
- **Outside Development, Wolverine expects that code to exist already.** A host started as a deployment runs it (`DOTNET_ENVIRONMENT` unset, so Production) exited at once, since nothing had generated it. `TypeLoadMode.Dynamic` compiles it on first use in every environment. `Auto` also starts, and also writes the code into the project's folder, where the next build compiles it in and it goes stale.
- **Nor does it create its tables outside Development.** The migrator does, as below.

`WorkerTests.AWorkerStartsAsADeploymentRunsIt` starts a worker with no environment set, which is how the first two were caught:

<!-- snippet: brindleWorkerAsDeployed -->
<a id='snippet-brindleWorkerAsDeployed'></a>
```cs
[Test]
public async Task AWorkerStartsAsADeploymentRunsIt()
{
    // Every other host in these tests runs as Development. Wolverine behaves differently
    // outside it: by default it wants handler code written at build time and makes no tables.
    // A second worker, started as Production against the same databases, takes work like the
    // first.
    var settings = Topology.Settings("worker-as-deployed");
    settings["DOTNET_ENVIRONMENT"] = "Production";
    await using var worker = await HostProcess.Start("Brindle.Worker", "/health/ready", settings);
    await Topology.Worker.Stop();
    try
    {
        var desk = await Topology.As("dana");
        var claim = (await desk.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Skip(1).Select(_ => new {_.Id}).FirstAsync())!.Id;
        var sent = await desk.Query.Commands.ScreenClaim(new() {Id = claim});
        var ended = await sent.Completion.WaitAsync(patience);

        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed).Because(worker.Output);
    }
    finally
    {
        await Topology.Worker.Start();
    }
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/WorkerTests.cs#L137-L163' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkerAsDeployed' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The messages database

Queues and the mailbox are in a database of their own, named by the `messages` connection string, and not in the claims database. A queue that is a table is written to every few seconds whether or not there is work. Every host has [`UseDeltaFreshness`](queries.md) on, which answers a query `304` until the claims database's log moves; a queue in that database would cost every client every cached answer, all day. [What each release's clients send](contracts.md#4-removing) is written to every few minutes, so it is here for the same reason.

The migrator makes it, and everything in it:

<!-- snippet: brindleMessageStore -->
<a id='snippet-brindleMessageStore'></a>
```cs
public static async Task EnsureCreated(string connection, Cancel cancel = default)
{
    // The mailbox is one table, and its store knows how to make it.
    var mailbox = new ScrySqlServerCommandStore(
        new()
        {
            ConnectionString = connection
        });
    await mailbox.EnsureCreatedAsync(cancel);

    // And so does the one that keeps what clients send.
    await ClientReleases.EnsureCreated(connection, cancel);

    // Wolverine makes its own as it starts. So it is started, with both queues named and
    // nothing listening, and stopped again.
    var builder = Host.CreateApplicationBuilder();
    builder.Logging.SetMinimumLevel(LogLevel.Warning);

    // Making tables is this method's whole job, so it is asked for whatever the environment:
    // outside Development, Wolverine's own default is to make none.
    builder.Services.CritterStackDefaults(
        _ =>
        {
            _.Production.ResourceAutoCreate = AutoCreate.CreateOrUpdate;
            _.Production.GeneratedCodeMode = JasperFx.CodeGeneration.TypeLoadMode.Dynamic;
        });
    builder.UseWolverine(
        _ =>
        {
            _.Discovery.DisableConventionalDiscovery();
            _.Durability.Mode = DurabilityMode.Solo;
            _.UseSqlServerPersistenceAndTransport(connection, WolverineSchema);
            _.PublishMessage<IssuePayment>().ToSqlServerQueue(BrindleMessaging.WorkQueue);
            _.PublishMessage<WolverineCommandCompleted>().ToSqlServerQueue(BrindleMessaging.DoneQueue);
        });

    using var host = builder.Build();
    await host.StartAsync(cancel);
    await host.StopAsync(cancel);
}
```
<sup><a href='/showcase/Brindle.Server/Messaging/MessageStore.cs#L14-L55' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMessageStore' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: brindleMessagesMigrated -->
<a id='snippet-brindleMessagesMigrated'></a>
```cs
[Test]
public async Task ItMakesTheQueuesAndTheMailboxWhereItIsToldOfADatabaseForThem()
{
    var claims = await TestDatabase.Empty("MigratorClaims");
    var messages = await TestDatabase.Empty("MigratorMessages");
    var settings = new Dictionary<string, string?>
    {
        [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = claims,
        [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
        ["Brindle:Seed"] = "None",

        // As a deployment runs it. Wolverine makes no table of its own accord outside
        // Development, so this is the environment in which the migrator has to.
        ["DOTNET_ENVIRONMENT"] = "Production"
    };

    var first = await HostProcess.Run(project, settings);
    var second = await HostProcess.Run(project, settings);

    await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Output);
    await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Output);

    // Every table a host will use is there before any host starts: Wolverine's, each queue's,
    // and the mailbox. None of them is in the claims database.
    await Verify(await Tables(messages));
    await Assert.That(await Tables(claims)).DoesNotContain("wolverine.");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/MigratorTests.cs#L45-L73' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMessagesMigrated' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A node is told not to (`CreateTables = false`), and connects with rights to read and write rows and no more. [Database](database.md#the-messages-database) has what is in it.


## The mailbox

What became of a command is kept for whoever sent it. That is what lets the answer reach them somewhere other than the connection that sent the command: another window, another node, after a restart of any of them.

The staff app's layout has Scry's panel in it, following the mailbox:

```razor
<ScryPendingWork Mailbox="true" />
```

A window that sent nothing lists the work all the same:

<!-- snippet: brindleMailboxTest -->
<a id='snippet-brindleMailboxTest'></a>
```cs
[Test]
public async Task WorkSentFromOneWindowIsListedInAnother()
{
    var app = await carried.Value;
    var claim = Stories.Roof(app);

    // Dana, twice: two browser windows, or a laptop and a phone.
    var here = await app.As("dana");
    var there = await app.As("dana");
    here.Scry.CommandWait = TimeSpan.FromMilliseconds(50);
    var following = there.Scry.FollowMailboxAsync();

    var outcome = await here.Query.Commands.ScreenClaim(new() {Id = claim});
    var ended = await outcome.Completion;
    await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

    // The other window was told by the server, which keeps each caller's commands for them.
    var elsewhere = await Eventually(() => there.Scry.PendingWork.Items.SingleOrDefault(_ => _.Id == outcome.Id));
    await Assert.That(elsewhere.SentElsewhere).IsTrue();
    await Assert.That(elsewhere.Command).IsEqualTo(nameof(ScreenClaim));
    var seen = await elsewhere.Completion;
    await Assert.That(seen.Status).IsEqualTo(ScryCommandStatus.Completed);

    await using var data = app.NewContext();
    var score = await data.Claims.Where(_ => _.Id == claim).Select(_ => _.FraudScore).SingleAsync();
    await Assert.That(score).IsGreaterThan(0);
    _ = following;
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CarriedCommandTests.cs#L58-L87' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleMailboxTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Across two nodes, with no gateway between, so that each window is known to be on a different one:

<!-- snippet: brindleAcrossNodes -->
<a id='snippet-brindleAcrossNodes'></a>
```cs
[Test]
public async Task WorkAcceptedByOneNodeIsFollowedOnTheOther()
{
    // The same person at each node, with no gateway between: two windows that happen to have
    // been sent to different nodes.
    var cookies = new CookieContainer();
    var onFirst = await Topology.As("dana", Topology.Nodes[0].Url, cookies);
    var onSecond = await Topology.As("dana", Topology.Nodes[1].Url, cookies);
    onFirst.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
    _ = onSecond.Scry.FollowMailboxAsync();

    // Whether a row can be screened is a member of the row, so it can be asked for like any other.
    var claim = (await onFirst.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Select(_ => new {_.Id}).FirstAsync())!.Id;
    var sent = await onFirst.Query.Commands.ScreenClaim(new() {Id = claim});
    await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);

    // The second node accepted nothing. It knows of the command because the mailbox is a table
    // both nodes read, and it tells this caller how the command ended for the same reason.
    var elsewhere = await Eventually(() => onSecond.Scry.PendingWork.Items.SingleOrDefault(_ => _.Id == sent.Id));
    await Assert.That(elsewhere.SentElsewhere).IsTrue();
    var seen = await elsewhere.Completion.WaitAsync(patience);
    await Assert.That(seen.Status).IsEqualTo(ScryCommandStatus.Completed);

    var ended = await sent.Completion.WaitAsync(patience);
    await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/WorkerTests.cs#L45-L72' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAcrossNodes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each line in the panel is worded by the app, from the command that was sent (`Labels` in `Brindle.Client`, which the operations tool words its own list with too). A window that did not send the command is given its payload by the server, and words it the same way.

To have time to watch the panel, have [the Lens hold this tab's commands](lens.md#holding-commands).

Scry lets one caller read their mailbox from ten places at once and answers the eleventh `429`. Brindle raises that to two hundred (`MaxReadersPerCaller`), since its callers are eight personas that everybody trying it signs in as. An application whose callers are people would leave it alone.


## When the worker is down

Nothing is lost and nothing is refused. The API accepts the command and queues it; the queue is a table; the worker takes it when it is back.

<!-- snippet: brindleWorkerDown -->
<a id='snippet-brindleWorkerDown'></a>
```cs
[Test]
public async Task WorkWaitsForAWorkerThatIsDown()
{
    var desk = await Topology.As("dana");
    desk.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
    var claim = (await desk.Query.Claim.Where(_ => _.CanScreenClaim).OrderByDescending(_ => _.Id).Select(_ => new {_.Id}).FirstAsync())!.Id;

    await Topology.Worker.Stop();
    try
    {
        // Accepted all the same: the API checked it and put it on the queue, which is a table.
        var sent = await desk.Query.Commands.ScreenClaim(new() {Id = claim});
        await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);

        await Task.Delay(TimeSpan.FromSeconds(3));
        await Assert.That(sent.Completion.IsCompleted).IsFalse();

        // The worker comes back, finds it waiting, and does it.
        await Topology.Worker.Start();
        var ended = await sent.Completion.WaitAsync(patience);
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
    }
    finally
    {
        if (!Topology.Worker.Running)
        {
            await Topology.Worker.Start();
        }
    }
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/WorkerTests.cs#L104-L135' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkerDown' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A handler that throws is tried again twice, a little later each time. After that its message goes to Wolverine's error queue, and `AndScryFailure` reports the command as failed, so the person who sent it is told and it does not stay pending.


## Tests

In one process, the API is its own worker and the queues are in memory, so a carried command is tested like any other, with short stand-ins for the bank:

<!-- snippet: brindleCarriedTest -->
<a id='snippet-brindleCarriedTest'></a>
```cs
[Test]
public async Task APaymentGoesToTheBankAfterTheRequestThatSentItHasEnded()
{
    var app = await carried.Value;
    var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));
    var supervisor = await app.As("marcus");
    await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});

    // Finance, with a client that waits no time at all for slow work.
    var finance = await app.As("felix");
    finance.Scry.CommandWait = TimeSpan.FromMilliseconds(50);

    var outcome = await finance.Query.Commands.IssuePayment(new() {Id = payment});

    // Accepted, which is every check passed, and not yet done. It is listed as work in hand.
    await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);
    var listed = finance.Scry.PendingWork.Items.Single();
    await Assert.That(listed.Command).IsEqualTo(nameof(IssuePayment));

    // The same outcome object says how it ended, whenever that is.
    var ended = await outcome.Completion;
    await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

    await using var data = app.NewContext();
    var stored = await data.Payments.SingleAsync(_ => _.Id == payment);
    await Assert.That(stored.Status).IsEqualTo(PaymentStatus.Issued);
    await Assert.That(stored.Reference).IsEqualTo($"BACS-260601-{payment:000000}");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CarriedCommandTests.cs#L13-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCarriedTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Across processes, the journey a payment makes, with a real queue between an API node and the worker:

<!-- snippet: brindleWorkerJourney -->
<a id='snippet-brindleWorkerJourney'></a>
```cs
[Test]
public async Task APaymentIsApprovedByOnePersonAndIssuedByAnotherThroughTheWorker()
{
    var supervisor = await Topology.As("marcus");
    var waiting = await supervisor.Query.Payment
        .Where(_ => _.Status == PaymentStatus.Proposed)
        .OrderBy(_ => _.Id)
        .Select(_ => new {_.Id, _.CanApprovePayment})
        .ToListAsync();
    var payment = waiting.First(_ => _.CanApprovePayment).Id;

    var sent = DateTimeOffset.UtcNow;
    var approved = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
    await Assert.That(approved.Status).IsEqualTo(ScryCommandStatus.Completed).Because(await Timing(approved, sent));

    // Finance sends it to the bank, which takes two seconds here. The answer to the request is
    // that it was accepted; how it ended arrives afterwards.
    var finance = await Topology.As("felix");
    finance.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
    var issued = await finance.Query.Commands.IssuePayment(new() {Id = payment});
    await Assert.That(issued.Status).IsEqualTo(ScryCommandStatus.Pending);

    var ended = await issued.Completion.WaitAsync(patience);
    await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

    var reference = await Topology.Scalar<string>($"select Reference from Payments where Id = {payment}");
    await Assert.That(reference).StartsWith("BACS-");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/WorkerTests.cs#L14-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkerJourney' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And in a browser, with two desks and two windows:

<!-- snippet: brindlePaymentInTheBrowser -->
<a id='snippet-brindlePaymentInTheBrowser'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/CommandJourneyTests.cs#L139-L182' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePaymentInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The browser tests that write have a topology of their own (`SlowBankTopology`): a database the reading tests do not share, and a bank slow enough that a page is seen waiting. Its hosts are told the time (`Brindle:Clock`), so that what a test writes is dated the seed's moment on every run. That is a clock of the desk's own, and not the host's replaced:

<!-- snippet: brindleDeskClock -->
<a id='snippet-brindleDeskClock'></a>
```cs
public sealed class DeskClock(TimeProvider host, DateTimeOffset? pinned = null) :
    TimeProvider
{
    public override DateTimeOffset GetUtcNow() =>
        pinned ?? host.GetUtcNow();
}
```
<sup><a href='/showcase/Brindle.Server/DeskClock.cs#L12-L19' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeskClock' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Moving to a broker

The SQL Server transport is the one that needs nothing installed, which is why the first three scenarios use it. It polls, so a worker on it is never idle, and a database on it never rests. Where that matters, the transport is the only thing to change: publish and listen on the broker's queues in `AddBrindleMessaging`, in place of `ToSqlServerQueue` and `ListenToSqlServerQueue`. The handlers, the commands, the checks and the mailbox stay as they are. [The Azure scenario](scenario-azure.md#why-the-queues-move) is on Service Bus for that reason: `Messaging:Transport` set to `AzureServiceBus` is the third choice, beside `InMemory` and `SqlServer`.
