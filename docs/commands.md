# Commands

A command is a write, in the service-bus sense: a message class that the client sends and the server validates, authorizes and passes on to whatever handles it. Scry queries are read-only by design, so an application built on them writes through commands.

<img src="../samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" border="1" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">

A command is handled in one of two places. An in-process [handler](#handling-one) runs in the request that sent the command, and the command is answered with its outcome when the handler returns. A [dispatcher](#over-a-message-bus) hands the command to a message bus instead, and one that outlasts the server's sync window is answered `Pending`, with its outcome following on the same response. Nothing runs in the server after the request that started it has ended, so work longer than a request should be goes to a bus. Either way, a client that has waited long enough hands the command to a pending-work panel and lets the screen carry on ([A command that takes longer](#a-command-that-takes-longer)). What a command wrote reaches every screen, the sender's and everyone else's, through the [live queries](live-queries.md) that read it. Nothing about the command is pushed to those screens: their live queries run again because the rows they read changed.

The hostile-client model applies to commands as it does to queries. The server binds every command into its own class, through only the properties it allows, and checks it against its own policies, however the client produced it.


## Declaring a command

A command is a class in the model assembly marked with `[Command]`. Its public read-write properties are its payload.

<!-- snippet: commandMessages -->
<a id='snippet-commandMessages'></a>
```cs
/// <summary>Deletes one employee — an inactive one, by the sample's policy.</summary>
[Command(typeof(Employee))]
public class DeleteEmployee
{
    public int Id { get; set; }
}

/// <summary>Renames one employee. A name containing "slow" takes a while, to show a command going pending.</summary>
[Command(typeof(Employee))]
public class RenameEmployee
{
    public int Id { get; set; }

    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";
}

/// <summary>Deactivates or reactivates one employee: what makes a row deletable, and deletable again.</summary>
[Command(typeof(Employee))]
public class SetEmployeeActive
{
    public int Id { get; set; }
    public bool Active { get; set; }
}

/// <summary>Hires an employee, answering with the new row's id.</summary>
[Command(Result = typeof(EmployeeCreated))]
public class CreateEmployee
{
    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public int DepartmentId { get; set; }
    public Status Status { get; set; }
}

public class EmployeeCreated
{
    public int Id { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L3-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandMessages' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- `[Command(typeof(Employee))]` targets a row: the command acts on one `Employee`, and carries its key in a property named after the key member (`Id`) or as `{Target}{Key}` (`EmployeeId`). The command's policy decides row by row against the target, and the server reports the target as changed when the command completes.
- `[Command]` alone is untargeted: `CreateEmployee` acts on no existing row.
- `Result` names the class the command returns. The client reads it as that type.
- `Name` sets the command's name on the wire, the same way `[Queryable(Name = ...)]` renames a source. A renamed command keeps answering to its old name where its class lists it in `[PreviousNames]`, as a renamed source does. See [Renaming](annotations.md#renaming).
- `IgnoreQueryFilters = true` finds a targeted command's row past the model's query filters, for a restore whose row a soft-delete filter hides. Only the filters the host lets queries lift are lifted. See [Restoring a row](query-filters.md#restoring-a-row).
- `[CommandIgnore]` excludes a property from the payload, so the server can fill it.
- A payload property can be a scalar, an enum declared in the model, one of the [BCL enums](annotations.md#scalars) every client has, `byte[]`, a nullable of any of these, or a list of any of these. [DataAnnotations](command-policies.md#dataannotations), on a property or on the class, and the class's own `IValidatableObject` are checked before anything runs.
- A property of the type `ScryFile` is a file, sent after the command rather than inside it. See [Files](#files).
- The payload includes properties inherited from a base class in the model assembly, including a generic one. A property inherited from a base class in another assembly is rejected at startup, as it is for a source ([Inheritance](annotations.md#inheritance)).

An existing message class becomes a command when it is annotated. The sample's `RepriceOrder` was already a message shared by two [NServiceBus](commands-nservicebus.md) endpoints, and adding `[Command(typeof(Order))]` was the only change it needed. The model still references nothing but `Scry.Annotations`.

The generator reads `[Command]` from the model DLL the same way it reads `[Queryable]`. It emits one class per command, one per result, and a `ScryCommands` facade, exposed on the generated `ScryQuery` as `Query.Commands`. The client never references the server's own class.

A generated command class has `init` properties, each with the nullability the model declares. A `string?` or `List<string>?` on the server is nullable on the client too, and can be left unset. A `string` is required, and initialized to `null!`. The nullable annotation on a reference type is not part of the schema stamp, so changing it leaves the stamp as it was, but the server enforces it: an explicit null is refused where the model declares a value.


## Turning commands on

Commands are off until the server sets how many it will have in flight at once, with `MaxPendingCommands`. As with live queries, off means the routes are absent, not guarded: with `MaxPendingCommands` at zero no command route is mapped, every command's `Can*` reads `false`, and the host needs no handlers. A host that turns commands on must route every command the model declares, to an in-process [handler](#handling-one) or to a [dispatcher](#over-a-message-bus) that claims it, or it refuses to start.

The sample registers its handlers on the service collection and turns commands on in the Scry options:

<!-- snippet: commandRegistration -->
<a id='snippet-commandRegistration'></a>
```cs
/// <summary>The handlers every sample command needs, and the options they read.</summary>
public static IServiceCollection AddSampleCommandHandlers(this IServiceCollection services, IConfiguration? configuration = null)
{
    var options = services.AddOptions<SampleCommandOptions>();
    if (configuration is not null)
    {
        options.Bind(configuration.GetSection("Sample:Commands"));
    }

    services.AddScoped<ICommandHandler<DeleteEmployee>, DeleteEmployeeHandler>();
    services.AddScoped<ICommandHandler<RenameEmployee>, RenameEmployeeHandler>();
    services.AddScoped<ICommandHandler<SetEmployeeActive>, SetEmployeeActiveHandler>();
    services.AddScoped<ICommandHandler<SetEmployeeStatus>, SetEmployeeStatusHandler>();
    services.AddScoped<ICommandHandler<SetEmployeePhoto>, SetEmployeePhotoHandler>();
    services.AddScoped<ICommandHandler<CreateEmployee, EmployeeCreated>, CreateEmployeeHandler>();
    services.AddScoped<ICommandHandler<RepriceOrder>, RepriceOrderHandler>();

    // A policy with dependencies is resolved rather than constructed, so it is registered.
    services.AddScoped<CreateEmployeePolicy>();
    return services;
}

/// <summary>Commands on, their policies, and a validator.</summary>
public static ScryOptions UseSampleCommands(this ScryOptions options)
{
    // Off until a server says how many it will have in flight at once, which is also what maps
    // the routes — as MaxSubscriptions is for live queries.
    options.MaxPendingCommands = 100;

    // For the hosts that hand a command to a bus: how long its outcome is waited for before the
    // command is answered as pending. One handled here is answered when its handler returns.
    options.CommandSyncWindow = TimeSpan.FromSeconds(1);
    options.AddCommandPolicy<DeleteEmployee, DeleteEmployeePolicy>();
    options.AddCommandPolicy<CreateEmployee, CreateEmployeePolicy>();
    options.AddCommandPolicy<SetEmployeePhoto, SetEmployeePhotoPolicy>();
    options.AddFluentValidator<CreateEmployee, CreateEmployeeValidator>();
    return options;
}
```
<sup><a href='/samples/Sample.CommandHandlers/SampleCommands.cs#L22-L61' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The policies and the validator it adds are described in [Command policies](command-policies.md).

The server answers a command with receipts. A receipt (`CommandReceipt`) is the server's report on one command: its id, its status (`Pending`, `Completed` or `Failed`), and, once the command has finished, its result or why it failed. The sync window (`CommandSyncWindow`) is how long the server waits for the outcome of a command a dispatcher carries before it answers `Pending` instead. A command with an in-process handler is never `Pending` on the wire: it is answered when its handler returns.

`MapScry` maps three routes alongside the query endpoints, under the same authorization as the endpoint:

| Route | Returns |
| --- | --- |
| `POST {pattern}/command` | The command's receipt as JSON if it was handled in the request or finished within the sync window, otherwise a stream of receipts |
| `GET {pattern}/command/{id}` | The same response again, for the caller that sent the command. A client re-attaches with it. |
| `GET {pattern}/capabilities` | The commands this caller may send and the capabilities it has. Also mapped with commands off where the model declares a [capability](capabilities.md#commands-off). |

The options, with their defaults:

<!-- snippet: scryOptionsCommands -->
<a id='snippet-scryOptionsCommands'></a>
```cs
/// <summary>
/// How many commands may be in flight at once — accepted and not yet finished. Default zero, which
/// maps no command route at all: a server serves writes because it said it would, and one that has
/// not says nothing about the commands its model declares — every capability reads false.
/// </summary>
/// <remarks>
/// One past the limit is answered <c>503</c> with a <c>Retry-After</c>, and nothing about it runs.
/// When this is set, every command the model declares has to be handled — by a handler in the
/// container or a dispatcher that claims it — or the server refuses to start.
/// </remarks>
public int MaxPendingCommands { get; set; }

/// <summary>
/// How many of those one caller may have in flight, where <see cref="Caller"/> can say who is
/// asking. Default 20. One past it is answered <c>429</c>.
/// </summary>
public int MaxPendingCommandsPerCaller { get; set; } = 20;

/// <summary>
/// What a refusal reads as where the policy that refused gave no reason: a plain
/// <see cref="ICommandPolicy{TCommand}"/>, a command that is not available, or one a query reads
/// with no policy context to ask. It is the message of the 403 a plain policy's caller-wide
/// refusal answers with, too. Default "Not permitted.".
/// </summary>
/// <remarks>
/// Keeps <c>WhyNot{Command}</c> null exactly where <c>Can{Command}</c> is true, whichever kind of
/// policy decided. A policy that says why, <see cref="ICommandReasons{TCommand}"/>, is shown as it
/// says.
/// </remarks>
public string DefaultRefusal { get; set; } = "Not permitted.";

/// <summary>
/// How long a command a dispatcher carries is waited for before it is answered as pending. Default
/// one second. A command finishing inside it is answered with its outcome in one response; one that
/// does not is answered with a stream: pending at once, then the outcome when it lands.
/// </summary>
/// <remarks>
/// A command with an in-process handler is handled in its request and answered with its outcome
/// once the handler returns, however long that takes: it is never pending, and this does not apply.
/// </remarks>
public TimeSpan CommandSyncWindow { get; set; } = TimeSpan.FromSeconds(1);

/// <summary>
/// How long a finished command's outcome is kept for a client asking for it again by its id.
/// Default five minutes. A command still pending after twelve times this is failed as having
/// received no completion — a handler that never answers must not hold its place for ever.
/// </summary>
public TimeSpan CommandRetention { get; set; } = TimeSpan.FromMinutes(5);

/// <summary>
/// The largest command body read, in bytes. Default 65,536 (64 KiB). One declaring more is refused
/// with a <c>413</c> before it is read, and one sending more is refused once it passes the limit.
/// </summary>
public int MaxCommandBytes { get; set; } = 64 * 1024;

/// <summary>
/// The most one command's files may come to together, in bytes, apart from the command itself, which
/// <see cref="MaxCommandBytes"/> bounds. Default 30,000,000, which is what a web server takes in one
/// request unless told otherwise. Each file is held to its own <see cref="CommandFileAttribute"/>, and
/// a model whose files could come to more than this is refused at startup.
/// </summary>
public long MaxCommandFileBytes { get; set; } = 30_000_000;
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L273-L336' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsCommands' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Handling one

A handler is an ordinary class registered in the container:

<!-- snippet: commandHandlerInterface -->
<a id='snippet-commandHandlerInterface'></a>
```cs
public interface ICommandHandler<in TCommand>
{
    Task Handle(TCommand command, ScryCommandContext context, Cancel cancel);
}

/// <summary>A handler for a command that answers with <typeparamref name="TResult"/>.</summary>
public interface ICommandHandler<in TCommand, TResult>
{
    Task<TResult> Handle(TCommand command, ScryCommandContext context, Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/ICommandHandler.cs#L23-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandHandlerInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: slowCommandHandler -->
<a id='snippet-slowCommandHandler'></a>
```cs
/// <summary>
/// Renames an employee. Saved by the pipeline once this returns, through the host's context — and so
/// through its change interceptor, which is what re-asks the live queries that read the name.
/// </summary>
public sealed class RenameEmployeeHandler(SampleContext data, IOptions<SampleCommandOptions> options) :
    ICommandHandler<RenameEmployee>
{
    public async Task Handle(RenameEmployee command, ScryCommandContext context, Cancel cancel)
    {
        // Stands in for a handler that is slow for once. It runs in the request, which stays open until
        // it returns, so a client that has waited long enough lists the command in its pending-work
        // panel and reads the outcome when the answer comes. Work that is always this long belongs on a
        // bus, where it survives the server restarting.
        if (command.Name.Contains("slow", StringComparison.OrdinalIgnoreCase))
        {
            await Task.Delay(options.Value.SlowDelay, cancel);
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Name = command.Name;
    }
}
```
<sup><a href='/samples/Sample.CommandHandlers/EmployeeHandlers.cs#L22-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-slowCommandHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- The handler runs in the request that sent the command, on the request's services and through the request's `DbContext`, so it can read anything the request can. The command is answered once the handler has returned, however long that takes.
- A handler is for work as short as a request should be: a write, and perhaps a message that hands anything longer to a worker. Work that outlasts a request goes to a [dispatcher](#over-a-message-bus), which hands it to something that survives a restart. A slow handler holds its request open with nothing written to it, so a proxy that ends quiet requests ends it, and the handler with it.
- The connection ending stops the handler, through its `cancel` token, and the command fails with `The caller left before the command finished.` A client cancelling its send does not end the connection (both clients go on reading the answer), so that stops only the waiting. Once the handler has returned, the connection ending stops nothing: the save of what it left unsaved, and the commit of a [transaction](#a-transaction-around-a-command), run to their end, so a command is never reported failed over changes that were kept.
- The application stopping does not stop a handler. A request in flight is drained as any other is, for as long as the host allows.
- When the handler returns, the pipeline saves the context if anything changed. Set `ScryCommandContext.SaveChanges` to `false` to save differently. A handler that has to save to learn a new row's key, such as a create that returns an id, saves the context itself.
- `ScryCommandException` carries a message that is shown to the client, and may carry errors naming the payload members they are about (see [Saying what was wrong](command-policies.md#saying-what-was-wrong)). Any other exception fails the command with the fixed message "Command execution failed.", and the real exception goes to the [audit trail](observability.md).
- The context comes from the host's own `AddDbContext` registration. So if the host added `ScryChangeInterceptor`, the save makes the live queries that read the written data run again.

Each command has one handler, registered as `ICommandHandler<TCommand>`, or `ICommandHandler<TCommand, TResult>` for a command with a result, as the sample's registration in [Turning commands on](#turning-commands-on) shows. The handler is handed a `ScryCommandContext` beside the command:

| Member | Holds |
| --- | --- |
| `Services` | The services of the request that sent the command, which the handler itself was resolved from. |
| `Db` | The request's context, saved after the handler returns. |
| `CommandId` | The id the client gave the command, which its outcome is reported under. |
| `Command` | The command's wire name. |
| `Caller` | Who sent the command, as `ScryOptions.Caller` said; `null` for an anonymous caller. |
| `TargetKeys` | For a targeted command, the key values of its row, already read through the target's policies and the command's own, in key order. Empty for an untargeted command. |
| `SaveChanges` | Whether the pipeline saves `Db` after the handler returns. `true` by default. |
| `Discloses(...)` | Names the rows a result holds anything of, for the [disclosure audit](disclosure-audit.md#what-host-code-sends). |
| `Disclosed` | The rows named with `Discloses` so far. |

### A transaction around a command

Each save a handler makes is its own, so a handler that saved and then failed, or whose caller left, has saved. A host that wants a command kept whole or not at all names a transaction for every command to run inside:

<!-- snippet: useCommandTransaction -->
<a id='snippet-useCommandTransaction'></a>
```cs
_.UseCommandTransaction<ContextTransaction>();
```
<sup><a href='/src/Scry.Tests/CommandInRequestTests.cs#L312-L314' title='Snippet source file'>snippet source</a> | <a href='#snippet-useCommandTransaction' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The transaction is the host's to write:

<!-- snippet: commandTransactionInterface -->
<a id='snippet-commandTransactionInterface'></a>
```cs
public interface ICommandTransaction :
    IAsyncDisposable
{
    Task Begin(Cancel cancel);

    Task Commit(Cancel cancel);
}
```
<sup><a href='/src/Scry.Server/ICommandTransaction.cs#L33-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandTransactionInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

One over the request's context:

<!-- snippet: contextTransaction -->
<a id='snippet-contextTransaction'></a>
```cs
/// <summary>
/// Runs each command in a transaction on the request's context: what the handler saves, and anything
/// else it does on the context's connection, commits together or not at all.
/// </summary>
sealed class ContextTransaction(TestContext data) :
    ICommandTransaction
{
    IDbContextTransaction? transaction;

    public async Task Begin(Cancel cancel) =>
        transaction = await data.Database.BeginTransactionAsync(cancel);

    public Task Commit(Cancel cancel) =>
        transaction!.CommitAsync(cancel);

    public ValueTask DisposeAsync()
    {
        if (transaction is not null)
        {
            return transaction.DisposeAsync();
        }

        return ValueTask.CompletedTask;
    }
}
```
<sup><a href='/src/Scry.Tests/CommandInRequestTests.cs#L489-L515' title='Snippet source file'>snippet source</a> | <a href='#snippet-contextTransaction' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

For each command sent, the server constructs one from the request's services, and then:

1. Begins it before it first resolves the request's context, so a session the context is built on (a message session whose sends commit with the data, say) can be opened first.
2. Runs every [check](command-policies.md#the-order-of-the-checks), then the handler, inside it, and saves the context.
3. Commits it once the handler has returned and its changes are saved, before the command is reported finished.
4. Disposes it before answering. Disposed without a commit, it undoes what it began: for a refused command, a handler that failed, or a caller that left.

A commit that fails fails the command with `Command execution failed.`, and the real exception goes to the [audit trail](observability.md). A command a dispatcher claims is committed once it has been handed on, so a dispatcher that sends through the transaction sends nothing unless it commits. A host whose commands all go to a dispatcher that sends on its own has nothing for a transaction to hold, and needs none.

It is constructed, never taken from the container, so the server alone disposes it, at the moment the answer depends on. A transaction that has to begin before the context exists takes what it opens by constructor, and opens it in `Begin`, rather than taking the context. The transports leave the context to the server for this reason; a host calling `ScryProcessor.SendCommand` itself does the same by passing its services and no context.

### Idempotent handlers

Nothing makes a command run exactly once. A handler can be asked to do the same thing twice, in two ways:

- **A person, or the app, sends the command again.** Some answers do not say whether the command ran, and one sent again after them may be running for the second time:

  | The sender was told | What may have happened |
  | --- | --- |
  | `Unknown`, with any of its [messages](#outcomes) | The command ran, and the connection ended before its outcome could be read. |
  | `ScryWireException`: the connection ended before the server answered | The command was accepted and handled, and the answer was lost on the way back. |
  | `Failed`: `Command dispatch failed.` | The bus took the message before the dispatcher failed, so a worker handles it anyway. |
  | `Failed`: `No completion was received.` | A worker is still handling the command, or handled it and its report never arrived. |

  Each send has an id of its own, which the client chooses. So the second send is a new command to the server, with nothing to connect it to the first.
- **A bus delivers a message again.** A bus delivers at least once: a worker that handled a command and stopped before acknowledging the message is handed it again, with the same `ScryCommandHeaders.CommandId`.

The server itself does little about either. It refuses a second command with an id it still holds, which stops a replayed request and nothing else, since that is one node's memory for `CommandRetention`, or the [mailbox](command-mailbox.md)'s store for as long as it keeps the command. A second report that a command finished changes nothing. The clients never send a command again on their own.

So a handler whose work must not be done twice has to see to it itself. Any one of these is enough:

- **Say which rows the command is for.** A command that moves a row from one state to another can only be sent against a row in the first state: give its policy a [`Rows`](command-policies.md#writing-a-policy) of `_ => _.Status == Status.Pending`, say. The second send finds the row already moved and is refused before the handler runs, as `404`, or as `409` with a reason where the policy [says why](command-policies.md#saying-why). The row's `Can{Command}` reads `false` too, so a screen showing the row has its button off.
- **Write a value, not a change to one.** A handler that sets a name, a quantity or a status to what the payload holds leaves the row the same however often it runs. One that adds to what is there does not.
- **Have the sender choose a new row's key.** A create whose payload carries the new row's id, a `Guid` made by the client, can be sent twice and insert once: the handler finds the row already there and returns it. Where the key is the database's, a unique index on what makes the row itself (an order's reference, an email address) refuses the second insert, and the handler answers as it would for the first.
- **Keep the ids of the commands handled.** On a worker, the command's id is the message's `ScryCommandHeaders.CommandId` header, and it is the same on every delivery. A handler that records it in the transaction its work commits in, and does nothing where it is already recorded, handles each command once. A bus's outbox does this by the message's own id. An in-process handler has the id as `ScryCommandContext.CommandId`, but is only handed one id twice if the server's own check has forgotten the first, so it gains nothing a person sending again would not get past.

A [transaction around the command](#a-transaction-around-a-command) is a different guarantee, and worth having beside this one: it keeps a command from being half done, where these keep it from being done twice.


## Sending one

<!-- snippet: sendCommandApi -->
<a id='snippet-sendCommandApi'></a>
```cs
/// <summary>
/// Sends a command, answering with its outcome where the server decides it within
/// <see cref="CommandWait"/> and otherwise as <see cref="ScryCommandStatus.Pending"/>, listed in
/// <see cref="PendingWork"/> until its outcome arrives on <see cref="ScryCommandOutcome.Completion"/>.
/// </summary>
/// <param name="command">A generated command class, which names the command it is.</param>
/// <param name="cancel">
/// Stops waiting, and never the command: its request goes on, and the server finishes what it
/// accepted. A command whose outcome had not arrived goes on being followed in
/// <see cref="PendingWork"/>, including one the server had not yet answered at all, which ends
/// there <see cref="ScryCommandStatus.Failed"/> if the server turns out to have refused it. Already
/// cancelled, nothing is sent. A command carrying files is different until the last has been sent:
/// cancelling stops the sending, and a command whose files did not all arrive fails.
/// </param>
/// <remarks>
/// <para>
/// Throws for a command the server would not accept because of the request or the caller —
/// malformed, denied outright, one too many, or sent by a stale client — as a query the server
/// refuses does: it never ran, so sending it again is safe where the refusal was about the moment
/// rather than the request.
/// </para>
/// <para>
/// A refusal a person can act on is a <see cref="ScryCommandStatus.Failed"/> outcome instead: a
/// target that is gone or a row the policy refuses, a read-only server, or an invalid payload, whose
/// problems are on <see cref="ScryCommandOutcome.Errors"/>. A connection that ends before the server
/// answers throws <see cref="ScryWireException"/>, and that command may or may not have been accepted.
/// </para>
/// </remarks>
public Task<ScryCommandOutcome> SendCommandAsync<TCommand>(TCommand command, Cancel cancel = default)
    where TCommand : class =>
    SendCommand(command, cancel);

/// <summary>
/// Sends a command that answers with a result, as <see cref="SendCommandAsync{TCommand}"/> does, with
/// the result typed on <see cref="ScryCommandOutcome{TResult}.Value"/>.
/// </summary>
public async Task<ScryCommandOutcome<TResult>> SendCommandAsync<TCommand, TResult>(TCommand command, Cancel cancel = default)
    where TCommand : class =>
    ScryCommandOutcome<TResult>.From(await SendCommand(command, cancel));
```
<sup><a href='/src/Scry.Client/ScryClient.Commands.cs#L265-L305' title='Snippet source file'>snippet source</a> | <a href='#snippet-sendCommandApi' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

With the generated facade, sending a command is a method call:

<!-- snippet: commandsPageSend -->
<a id='snippet-commandsPageSend'></a>
```cs
Task Delete(EmployeeRow row) =>
    Send(() => Query.Commands
            .DeleteEmployee(
                new()
                {
                    Id = row.Id
                }),
        $"Deleted {row.Name}.");

Task Rename(EmployeeRow row) =>
    Send(() => Query.Commands
            .RenameEmployee(
                new()
                {
                    Id = row.Id,
                    Name = renameTo
                }),
        $"Renamed {row.Name} to {renameTo}.");

Task SetActive(EmployeeRow row)
{
    var done = row.Active ? $"Deactivated {row.Name}." : $"Reactivated {row.Name}.";
    return Send(() => Query.Commands
            .SetEmployeeActive(
                new()
                {
                    Id = row.Id,
                    Active = !row.Active
                }),
        done);
}

// The typed outcome: the new row's id, read off the result the handler answered with.
Task Create()
{
    var hire = new CreateEmployee
    {
        Name = hireName,
        DepartmentId = 1,
        Status = Status.FullTime
    };
    if (!Passes(hire))
    {
        status = null;
        return Task.CompletedTask;
    }

    return Send(
        async () =>
        {
            var hired = await Query.Commands.CreateEmployee(hire);
            if (hired.Status == ScryCommandStatus.Completed)
            {
                status = $"Hired {hire.Name} as #{hired.Value.Id}.";
            }

            // What only the server could find goes where the page's own findings do.
            hireErrors = [.. hired.Errors.Select(_ => _.Message)];
            return hired;
        },
        done: null);
}

async Task Send(Func<Task<ScryCommandOutcome>> send, string? done)
{
    status = null;
    try
    {
        var outcome = await send();
        status = outcome.Status switch
        {
            ScryCommandStatus.Completed => done ?? status,

            // Still running when the client stopped waiting: the pending-work panel follows it to
            // its end, and the table shows what it wrote when it lands.
            ScryCommandStatus.Pending => $"{outcome.Command} is taking a while. It is in pending work.",
            _ => outcome.Error
        };
    }
    catch (Exception exception)
    {
        // Refused before it ran (malformed, denied, one too many), so nothing was written. Or no
        // answer could be read (the connection dropped, a body that was not Scry's), in which case
        // the server may still have accepted it, and the table shows what it wrote if it did.
        status = exception.Message;
    }
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L106-L194' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageSend' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### Outcomes

Sending a command returns a `ScryCommandOutcome`:

| Status | Means |
| --- | --- |
| `Completed` | Handled. `Result` holds the handler's result, typed on `ScryCommandOutcome<TResult>.Value`. |
| `Failed` | Not done. Either the handler refused or failed, or the server refused the command for a reason a person can act on: its target is gone or its row is refused (`404`, `409 Refused`), the server is read-only (`409 ReadOnly`), or the payload is invalid (`400 InvalidPayload`). A command the server refused was never accepted. The reason is on `Error`, and a payload's problems are on `Errors`. |
| `Pending` | Still being handled when the client stopped waiting. `Completion` completes with the outcome, and until then the command is listed in `PendingWork`. |
| `Unknown` | The connection carrying the command's response ended, and the client could not learn the outcome: the server no longer had it, the server refused to return it when the client asked again (for example, under an expired token), or the client stopped asking (`Reconnect` gave up, or the client was disposed). The command may have run. |

`Error` holds host text where there is some: the reason a policy or the read-only switch gave, or a `ScryCommandException`'s message, cut to 1,024 characters. Otherwise it holds one of these fixed texts, which both clients show alike unless marked:

| `Error` | Status | When |
| --- | --- | --- |
| `The command's target was not found.` | `Failed` | The target row is absent, hidden by the source's row policies, or refused by a plain `ICommandPolicy` (`404`). |
| `The payload of command '{name}' is not valid:` and every error's message, joined by spaces, one that repeats said once | `Failed` | DataAnnotations or a validator found errors (`400 InvalidPayload`). `Errors` lists every one. |
| `Command execution failed.` | `Failed` | The handler threw an exception other than `ScryCommandException`, or its errors named a member the sender did not set. On a bus, the message ran out of retries. |
| `Command dispatch failed.` | `Failed` | The dispatcher threw while handing the command on. |
| `The caller left before the command finished.` | `Failed` | The connection ended while the command's in-process handler was running. |
| `The server stopped before the command finished.` | `Failed` | The same, while the application was stopping: the host ended a request it had waited on for as long as it allows. |
| `No completion was received.` | `Failed` | No outcome arrived within twelve times `CommandRetention`. |
| `The command was not accepted.` | `Failed` | The [mailbox](command-mailbox.md)'s store kept the command and the server could not tell, so the send was refused and the command never handed on. Told only to a sender that asks again by id. |
| `The server no longer holds this command's outcome. It may have run.` | `Unknown` | Asking again by id was answered `404`. |
| `Its outcome was read by another of this caller's clients.` | `Unknown` | A command listed from [the mailbox](command-mailbox.md) left it before this client was told how it ended. |
| `The server would not say what became of this command (…). It may have run.` | `Unknown` | Asking again was refused. The parentheses hold the refusal's message, or its status. |
| `The command's connection ended before its outcome, and the retry policy declined to ask for it again.` | `Unknown` | `Reconnect` gave up. |
| `The command's connection ended before its outcome, and this client's transport cannot ask for it again.` | `Unknown` | The client was given no `receiptTransport`. |
| `The command's connection ended before the server answered it, so whether it was accepted is unknown.` | `Unknown` | The sender had stopped waiting, because it cancelled or `CommandWait` ran out, and the connection ended before the server's first answer. A sender still waiting is thrown `ScryWireException` with this message instead. |
| `The client was disposed before the command's outcome arrived.` | `Unknown` | C# only. TypeScript reads `The commands were closed before the command's outcome arrived.` once `close()` is called. |

Any other refusal is not an outcome. A command the server does not accept because the request is wrong (an unknown command, or a body that is not valid JSON), because the caller may not send it at all, because there is no room for it, or because the client is stale, never ran. Sending it throws, as a refused query does: `ScryRequestException` with a code, `ScryPermissionException`, or `ScryStaleClientException`. If the refusal was only about the current moment (`CommandLimit`), it is safe to send the command again. [The order of the checks](command-policies.md#the-order-of-the-checks) lists every refusal, its status, and which of the two each is.

A connection that ends before the server's first answer throws `ScryWireException` with the message `The command's connection ended before the server answered it, so whether it was accepted is unknown.` That command may or may not have been accepted.

Cancelling the token passed to `SendCommandAsync` stops the waiting, never the command: the client goes on reading the answer, so the request goes on, and the server finishes the command. (What stops an in-process handler is its connection ending, which a cancelled send does not do.) The send throws `OperationCanceledException`, and a command whose outcome has not arrived is listed in `PendingWork` and followed to it, whether or not the server had answered yet. One the server turns out to have refused ends there `Failed`, with the server's reason. One whose connection ends before any answer ends `Unknown`, with the message above. A token that is already cancelled sends nothing.

The diagram shows every way `SendCommandAsync` can end, and how a `Pending` outcome ends on its `Completion`. `CommandWait` and asking again under `Reconnect` are covered in [A command that takes longer](#a-command-that-takes-longer).

```mermaid
stateDiagram-v2
    direction TB
    state "Throws" as Thrown
    [*] --> Sending: SendCommandAsync
    Sending --> Thrown: refused for the request or the caller, the connection ended before an answer, or cancelled
    Sending --> Failed: 404, 409 or 400 InvalidPayload, or the handler failed
    Sending --> Completed: handled within CommandWait
    Sending --> Pending: still running when CommandWait ran out
    Sending --> Unknown: the stream was lost and the command with it, within CommandWait
    Pending --> Completed: handled, on Completion
    Pending --> Failed: the handler failed, on Completion
    Pending --> Unknown: asking again by id found nothing or was refused, Reconnect gave up, or the client was disposed
    Thrown --> [*]
    Failed --> [*]
    Completed --> [*]
    Unknown --> [*]
```

`EnsureCompleted()` throws for any status other than `Completed`. It suits code whose only response to a failure is to report it.

### A command that takes longer

How long the server takes to answer depends on where the command is handled:

- **An in-process handler** runs in the request, and the server answers once it has returned: the receipt with the outcome, as JSON, in one response. The sync window does not apply, and the command is never `Pending` on the wire.
- **A command a dispatcher carries** is waited for up to the sync window, `CommandSyncWindow` (one second by default). If its outcome arrives within it, the server returns the receipt as JSON in one response. Otherwise it returns `200 text/event-stream`: a `result` event carrying the `Pending` receipt at once, then another carrying the outcome when it is ready, then the end of the stream. This is the same framing a live query uses, with its heartbeat (`SubscriptionHeartbeat`) and its lifetime (`SubscriptionLifetime`).

The client has a wait of its own, and it is the same for both: `ScryClient.CommandWait`, three seconds by default, counted from the send. A command whose outcome arrives within it is returned as `Completed` or `Failed`, even if the server answered `Pending` first. So a dispatched command that takes two seconds is `Pending` on the wire, `Completed` in the app, and never appears in the pending-work panel. A command whose outcome has not arrived when `CommandWait` ends is returned as `Pending` and listed in `ScryClient.PendingWork`, whether the server had answered `Pending` or had not answered at all, and the same response later completes its `Completion`.

A refusal normally arrives long before `CommandWait` ends, and is thrown. One that arrives after it finds a command already returned as `Pending`, and ends it `Failed` with the server's reason. A client whose `CommandWait` is zero returns every command as `Pending` at once, and so hears every refusal that way.

A command the server has answered `Pending` can be asked for again. If the stream is cut, or the server ends it to limit its lifetime, the client requests it again by the command's id, under the `ScryClient.Reconnect` policy. This can happen before `CommandWait` ends or after. If that request does not find the command (it was pruned after `CommandRetention`, or the request went to a node that never had it), the outcome ends as `Unknown`. The same happens if the new request is refused, by a gateway's `401` or by a denial, or if `Reconnect` declines to ask again. The command was already accepted, so the refusal applies to the new request, not to the command, and only a receipt can say that the handler did not do the work.

A command with an in-process handler is not asked for again. Its connection ending stops its handler, and the server records the command as failed. The client was never answered, so a sender still waiting is thrown `ScryWireException`, and one already returned as `Pending` ends `Unknown`, both with the message for a connection that ended before the server answered.

The first sequence follows a command with an in-process handler. The only wait is the client's `CommandWait`.

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server
    participant Handler

    App->>Client: SendCommandAsync(command)
    Client->>Server: POST {pattern}/command
    Note over Server: begins the transaction, where there is one,<br/>checks the command and accepts it
    Server->>Handler: the command, in the request
    alt the handler returns within CommandWait, counted from the send
        Handler-->>Server: returns or throws
        Note over Server: saves, and commits the transaction
        Server-->>Client: 200 with the receipt as JSON
        Client-->>App: Completed or Failed
    else still running when CommandWait ends
        Client-->>App: Pending, listed in PendingWork
        Handler-->>Server: returns or throws
        Note over Server: saves, and commits the transaction
        Server-->>Client: 200 with the receipt as JSON
        Client-->>App: Completion completes with Completed or Failed
    end
```

The second follows a command a dispatcher carries, once the server has accepted it, through both waits: the server's `CommandSyncWindow`, then the client's `CommandWait`.

```mermaid
sequenceDiagram
    participant App
    participant Client as ScryClient
    participant Server
    participant Worker

    App->>Client: SendCommandAsync(command)
    Client->>Server: POST {pattern}/command
    Note over Server: checks the command,<br/>accepts it, then dispatches it
    Server->>Worker: the command, over the bus
    alt finished within CommandSyncWindow
        Worker-->>Server: outcome
        Server-->>Client: 200 with the receipt as JSON
        Client-->>App: Completed or Failed
    else still running
        Server-->>Client: 200 text/event-stream,<br/>a result event with the Pending receipt
        opt the stream is cut or ends before the outcome
            Client->>Server: GET {pattern}/command/{id}, under Reconnect
            Server-->>Client: the same stream again
            Note over Client,Server: a 404, a refusal, or Reconnect giving up<br/>makes the outcome Unknown instead
        end
        alt the outcome arrives within CommandWait, counted from the send
            Worker-->>Server: outcome
            Server-->>Client: a result event with the outcome,<br/>then the end of the stream
            Client-->>App: Completed or Failed
        else still running when CommandWait ends
            Client-->>App: Pending, listed in PendingWork
            Worker-->>Server: outcome
            Server-->>Client: a result event with the outcome,<br/>then the end of the stream
            Client-->>App: Completion completes with Completed or Failed
        end
    end
```

### Pending work

A Blazor app renders the pending-work panel once, next to the router. The sample sets `Mailbox` for a visitor who has signed in, so that the panel also lists what they sent from another tab or browser ([Following the mailbox from a client](command-mailbox.md#following-the-mailbox-from-a-client)):

<!-- snippet: pendingWorkMarkup -->
<a id='snippet-pendingWorkMarkup'></a>
```razor
<ScryPendingWork Mailbox="@SignedIn" />
```
<sup><a href='/samples/Sample.WebClient/App.razor#L5-L7' title='Snippet source file'>snippet source</a> | <a href='#snippet-pendingWorkMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<img src="../samples/Sample.Tests/CommandUiTests.SamplePendingWork.verified.png" border="1" alt="The pending-work panel: one rename, pending for 3.2 seconds, with Clear finished and Close">

The panel opens when a command goes pending and shows each command until it ends. It removes a completed command after the store's `CompletedLinger` (eight seconds by default). A failed or unknown command stays until it is cleared (`ClearFinished()` on the store), because it reports something somebody should read. The store raises `Changed` on the synchronization context the command was sent from, so a WPF or Windows Forms list bound to it redraws without marshalling.

The panel opens without taking the focus, so somebody typing goes on typing. A screen reader is told instead: the component keeps an invisible status region on the page, which says when a command goes pending and how it ended. Opening or closing the panel by hand moves the focus with it, and <kbd>Esc</kbd> closes it.

`ScryPendingWork` takes four parameters:

| Parameter | Default | Means |
| --- | --- | --- |
| `Store` | the client's `PendingWork`, registered by `AddScryClient` | The store to list. |
| `Mailbox` | `false` | Whether the panel also follows [the command mailbox](command-mailbox.md), and lists what the caller sent from somewhere else. |
| `AutoOpen` | `true` | Whether the panel opens by itself when a command goes pending. |
| `StylesHref` | the package's stylesheet | The stylesheet the panel is drawn with; `null` links none. An app that styles the panel itself also has to keep `.scry-commands-status`, the status region, out of sight: clip it, since `display: none` would silence it. |

Each pending command holds one response open, as a live query does, so it counts against the browser's connections per origin over HTTP/1.1 ([Over SignalR instead of HTTP](live-queries.md#over-signalr-instead-of-http)).

#### Labelling a command

Each pending command has a `Label`, which the panel shows. By default the label is the command's name and the row it acts on, such as `SetEmployeeStatus · Employee 3`. A client can give each command type a label of its own, made from the command, with `ScryCommandLabels`. A Blazor app registers labels in the container, and `AddScryClient` hands them to the client:

<!-- snippet: commandLabels -->
<a id='snippet-commandLabels'></a>
```cs
services.AddScryCommandLabels(_ => _.Add<SetEmployeeStatus>(_ => $"Set 'Employee {_.Id}' status to {Statuses.Text(_.Status).ToLowerInvariant()}"));
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L38-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandLabels' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A client created without a container adds labels to its `CommandLabels` property instead. For a command the client sent, the label is made from the command object it sent. For a command listed from [the mailbox](command-mailbox.md#following-the-mailbox-from-a-client), it is made from the payload the server kept, read into the generated class, so every tab shows the same label. A label that throws, or a payload the client cannot read, falls back to the default.


## Files

A command can carry files. Each is a property of the type `ScryFile`, with a `[CommandFile]` saying how large the file may be and which content types it may have:

<!-- snippet: commandFileMessage -->
<a id='snippet-commandFileMessage'></a>
```cs
/// <summary>Gives one employee a photo. Its bytes follow the command, and are never inside it.</summary>
[Command(typeof(Employee))]
public class SetEmployeePhoto
{
    public int Id { get; set; }

    [CommandFile(200_000, "image/svg+xml")]
    public ScryFile Photo { get; set; } = null!;
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L46-L56' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandFileMessage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

- The size is in bytes, and is required. A `ScryFile` with no `[CommandFile]` stops the server from starting.
- The content types are optional. With none named, any is taken, and `image/*` takes every image type.
- A `ScryFile` that is not nullable has to be sent. A `ScryFile?` may be left out.
- A command may carry several files, each as a property of its own. A list of files is refused at startup.

A small file can also be a `byte[]` property, which is part of the command's JSON. The two differ in what they cost and in what sees the bytes:

| | `byte[]` | `ScryFile` |
| --- | --- | --- |
| Sent | Inside the command's JSON, as base64 | After the command, as it is |
| Largest size | `MaxCommandBytes` (64 KB by default), shared with the rest of the command | Its own, from `[CommandFile]` |
| In the server's memory | Whole | 16 KB at a time |
| In [the mailbox](command-mailbox.md) and the [audit trail](observability.md) | The bytes | The file's name, content type and length |
| Seen by a payload policy, a validator or a rule on the command's class | The bytes | The file's name, content type and length |
| Over SignalR, MCP or a message bus | Yes | No. It is sent over HTTP and handled in the request. |

### Handling a file

`OpenAsync` gives the handler the file's bytes as a stream, read from the request as they arrive:

<!-- snippet: commandFileHandler -->
<a id='snippet-commandFileHandler'></a>
```cs
/// <summary>
/// Stores an employee's photo. The file is read from the request as this reads it, so it comes this far
/// only once the command has been accepted.
/// </summary>
public sealed class SetEmployeePhotoHandler(SampleContext data) :
    ICommandHandler<SetEmployeePhoto>
{
    public async Task Handle(SetEmployeePhoto command, ScryCommandContext context, Cancel cancel)
    {
        // Held whole because the column takes an array. A handler that writes to a disk or to blob
        // storage copies to there instead, and then a file is never in memory.
        using var content = new MemoryStream();
        await using (var photo = await command.Photo.OpenAsync(cancel))
        {
            await photo.CopyToAsync(content, cancel);
        }

        // The content type was the sender's word for it. This is what the file is.
        if (!IsDrawing(content))
        {
            var errors = new ScryCommandErrors<SetEmployeePhoto>();
            errors.Add(_ => _.Photo, "This is not an SVG image.");
            errors.ThrowIfAny();
        }

        var employee = await data.Employees.SingleAsync(_ => _.Id == command.Id, cancel);
        employee.Photo = content.ToArray();
    }

    static bool IsDrawing(MemoryStream content)
    {
        content.Position = 0;
        try
        {
            using var reader = XmlReader.Create(content);
            return reader.MoveToContent() == XmlNodeType.Element &&
                   reader is {LocalName: "svg", NamespaceURI: "http://www.w3.org/2000/svg"};
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
```
<sup><a href='/samples/Sample.CommandHandlers/EmployeeHandlers.cs#L71-L116' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandFileHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Everything a command can be refused for is decided before a file is read: a caller who may not send the command, a row that is gone, a file that says it is too large. For a refused command, Scry reads at most one 16 KB buffer of the file.

- **A file is read once, and only by the handler.** A second `OpenAsync` throws, and so does one in a policy, in a validator, or in a rule on the command's class. A handler that has to read a file twice copies it somewhere first.
- **Several files are read in the order of their properties' names.** Opening one passes over those before it, which can then not be opened.
- **The stream is asynchronous only.** A synchronous read throws, since it would hold a thread for as long as the sender takes.
- **A file the handler does not read is no fault.** What is left of it is read and dropped once the handler returns.

**A command completes only where every file arrived whole.** The stream ends where the file did, and throws where the sender stopped early, sent more or fewer bytes than it said, or passed the limit. The command then fails with an error on the file's property, even where the handler caught the exception or never read the file. What the handler left for the server to save is not saved, and [a transaction around the command](#a-transaction-around-a-command) is rolled back. Two things are left to the handler:

- **A save of its own.** A handler that calls `SaveChangesAsync` before it has read its files to the end has saved, unless the host has a transaction around every command.
- **Anything written outside the database.** Half a blob in a store is the handler's to remove, as it is for any other failure.

A handler is tested without a server by giving it a `ScryFile` of the test's making, whose constructor takes the name, the content type, the length and what opens the bytes.

### Sending a file

The generated command has a `ScryUpload` where the server's class has a `ScryFile`. It is made from a path, an array (`FromBytes`) or a stream (`FromStream`):

<!-- snippet: consoleCommandFile -->
<a id='snippet-consoleCommandFile'></a>
```cs
static async Task<int> SetPhoto(ScryQuery query, int id, string path)
{
    var outcome = await query.Commands
        .SetEmployeePhoto(
            new()
            {
                Id = id,
                Photo = ScryUpload.FromFile(path, "image/svg+xml")
            });
    if (outcome.Status == ScryCommandStatus.Completed)
    {
        Console.WriteLine($"Employee {id} has a new photo.");
        return 0;
    }

    // Too large, not an image, or not an image the handler could read: an error on the Photo property.
    await Console.Error.WriteLineAsync(outcome.Error);
    return 1;
}
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L167-L187' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleCommandFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A Blazor page gives it what the browser says of the chosen file, and what opens it:

<!-- snippet: commandFileSend -->
<a id='snippet-commandFileSend'></a>
```cs
async Task<string?> Send(IBrowserFile chosen)
{
    var outcome = await Query.Commands
        .SetEmployeePhoto(
            new()
            {
                Id = id,

                // Opened once the command is sent, so a file that would be refused is never read.
                Photo = new(
                    chosen.Name,
                    chosen.ContentType,
                    chosen.Size,
                    _ => new(chosen.OpenReadStream(chosen.Size, _)))
            });
    return outcome.Status switch
    {
        ScryCommandStatus.Completed => "The photo was saved.",
        ScryCommandStatus.Pending => "The photo is taking a while. It is in pending work.",
        _ => outcome.Error
    };
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Photo.razor.cs#L52-L75' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandFileSend' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A [TypeScript client](typescript.md#files) takes the browser's own `File`.

- **A file the server would refuse is refused before anything is sent.** The generated class holds each file's limits, so a file that is too large or of another type gives a `Failed` outcome at once, with an error on the property (`Errors`) as the server would have answered.
- **`CommandWait` is counted from when the files have been sent,** since a slow upload is not a slow server. The TypeScript client cannot tell when that is, and counts from the start.
- **Cancelling stops a file that is still being sent,** and the server then fails the command. That differs from a command with no file, which goes on once it has been sent. A stream given to `FromStream` is being read until the send returns, so it is disposed after that and not before.
- **Only a client over HTTP sends files.** One made by `ScrySignalRClient` throws a `NotSupportedException`. An app that holds its live queries over the hub sends its files with a second client, made by `ScryClient.ForHttp`.
- **In Blazor WebAssembly the browser's `HttpClient` holds the whole request in memory,** unless the app turns request streaming on (`SetBrowserRequestStreamingEnabled`), which needs HTTP/2 and a browser that supports it.

### What is said of a file

A file's name, content type and length are the sender's word, and the server treats them so:

- **The length** may be left out. One over the limit is refused, and any other is what the bytes are held to as they arrive.
- **The content type** is compared with the types the property takes. It says nothing of what the bytes are, so a handler that minds looks at them, as the one above does.
- **The name** is refused unless it is one name of at most 255 characters, with no `/` or `\`, no control character, and none of the characters that reverse the direction of text (which can make an `.exe` read as a `.jpg`). A name that passes is safe to show. It is not safe to store a file under, since names such as `CON` and `a:b` pass: give a stored file a name of the server's making.

An error about a file names the property, and never repeats what was sent.

The name is kept wherever the payload is, in the mailbox and the audit trail. A file's name can be personal, as any other value in a payload can.

### Limits on files

| What | Bounded by | Past it |
| --- | --- | --- |
| The command itself | `MaxCommandBytes`, as for any command | `413`, `PayloadTooLarge` |
| One file, by the length it says it has | Its `[CommandFile]` | `400`, `InvalidPayload`, with an error on the property |
| One file, as it arrives | The same number | A `Failed` outcome, with an error on the property |
| All of one command's files together | `MaxCommandFileBytes` (30,000,000 by default), against what the model's `[CommandFile]`s add up to | The server does not start |
| The whole request, by the length it says it has | The command of the model that could need the most | `413`, `PayloadTooLarge` |

`MaxCommandFileBytes` is the host's side of the limit: a model says what a file may be, and a host what it takes. Its default is Kestrel's own limit for a request. Where a host raises it, Scry raises Kestrel's limit for a command with files and for nothing else. A `RequestSizeLimit` the host put on Scry's endpoints is never raised, and a limit in IIS or a proxy is the host's to raise.

**Lowering a limit leaves older clients with the old one.** A client refuses a file by the limits it was generated with, and a `[CommandFile]` is no part of the schema stamp, so a client generated before the change goes on sending what the server now refuses. [Client usage](client-usage.md#risks) says which client versions that is.

**A slow upload holds a place.** A command counts against `MaxPendingCommands` from when it is accepted, and so while its files arrive, and a transaction around it is open for as long. A host that expects slow connections raises the first. A handler that copies the file out and then opens a transaction of its own holds one only briefly.

**A file waits while a check does.** A policy, a validator or a rule on the command's class may take its time, and nothing of the file is read until all of them have answered. What the sender has sent by then is in Kestrel's own buffer, which holds 1 MB for each connection (`MaxRequestBufferSize`), and the rest stays with the sender. The wait does not count as a slow upload, so Kestrel does not drop the connection for it. Two things follow for a check that waits for long:

- **It holds the connection, and the transaction around the command where there is one, and no place under `MaxPendingCommands`,** which a command takes only once it is accepted. A check that calls something slow needs a time limit of its own.
- **It may not hear that the sender has gone.** Its `CancellationToken` is cancelled where the whole request fits in that buffer. With more still to come, Kestrel finds out only when the file is read. The command then fails as one whose file was cut short, and nothing it left to be saved is kept.

**A refusal during a long upload can be lost.** Over HTTP/1.1 a client may go on sending a file after the server has refused the command. Kestrel reads on for about five seconds and then closes the connection, so a sender still busy by then sees a broken connection (`HttpRequestException` in .NET) in place of the reason. With .NET's `HttpClient` and a 20 MB file on one machine, an upload of one second was told the refusal and one of twelve seconds was not. The commonest refusals, a file's size and type, are made by the client before it sends, and `Can{Command}` says beforehand whether the caller is allowed.

**No bus carries a file yet.** A file is read from the request that sends it, which is over by the time a worker runs. So a command with a file that a [dispatcher](#over-a-message-bus) claims stops the server from starting. A handler can store the file and then send a message of its own naming where it is.


## Seeing what a command wrote

The screen that sent a command sees what it wrote the same way every other screen does: through a live query.

<!-- snippet: commandsPageQuery -->
<a id='snippet-commandsPageQuery'></a>
```cs
protected override async Task OnInitializedAsync()
{
    // The Delete button of each row is its CanDeleteEmployee: the command's policy, decided per
    // row in the database, and decided again on every answer — so deactivating a row enables its
    // Delete as the next answer arrives.
    employees = Query
        .Employee
        .OrderBy(_ => _.Id)
        .Select(_ => new EmployeeRow(_.Id, _.Name, _.Active, _.CanDeleteEmployee))
        .Live()
        .Subscribe(
            answer =>
            {
                rows = answer;
                answered = true;
                InvokeAsync(StateHasChanged);
            },
            exception =>
            {
                error = exception.Message;
                InvokeAsync(StateHasChanged);
            });

    // What this caller may send at all, for the buttons bound to Query.Commands.Can*. False until
    // the server has said, and said again whenever a denial shows it has moved.
    Client.CapabilitiesChanged += Redraw;
    await Client.Ready;
    capable = true;
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L61-L91' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The interceptor on the handler's context reports the handler's save. For a bulk write, the handler calls `ScryChanges.Notify`. The change probe or the poll catches anything else ([What tells a live query to run again](live-queries.md#what-tells-a-live-query-to-run-again)). A targeted command also reports its target as changed when it completes. That covers a handler that writes with `ExecuteUpdate` and a worker that reports nothing. Two reports that arrive close together usually cause one run, because a report marks a live query as due rather than queuing a run.

The outcome and the live answer can arrive in either order. Over HTTP the outcome usually arrives first, and the table updates within `SubscriptionThrottle`. Over a bus, either can come first. So a screen should take its status from the outcome and its rows from the live query. A screen that must show its own write as soon as `Completed` arrives should run the query once more.


## What a caller may do

Two values tell a screen whether to enable a button. Both are advisory: the server checks again on every command.

`Query.Commands.CanCreateEmployee` applies to the whole command: whether the command's policy allows this caller at all. It is `false` until the server has responded. The first read starts the request, `Client.Ready` completes when the response has arrived, and `CapabilitiesChanged` is raised when the value changes. A denial refreshes it, and `Client.RefreshCapabilitiesAsync()` asks the server again at any time.

`EmployeeQueryModel.CanDeleteEmployee` applies per row. Every targeted command adds a `bool` member to its target's query model, which the server computes in the database from the command's policy. It behaves like any other member: the default projection includes it, a query can filter, order and group by it, and inside a live query it is computed again on every run. So deactivating a row enables that row's Delete button when the next answer arrives.

Each value has a partner that says why not, for a tooltip beside a disabled button. `Query.Commands.WhyNotCreateEmployee` (`Client.WhyNot(name)`) is read from the same capabilities response. `EmployeeQueryModel.WhyNotDeleteEmployee` is a `string?` member that every targeted command also adds to its target, and it is computed in the same statement as `Can*`. Each is `null` exactly where its `Can*` is `true`. Otherwise it holds the reason the policy gave, or `ScryOptions.DefaultRefusal` (`"Not permitted."`) where the policy gives none. See [Saying why](command-policies.md#saying-why).

The same pair can be declared for something that is not a command, such as opening a screen or pinning a row, with `[Capability]`. See [Capabilities](capabilities.md).

<!-- snippet: commandsPageMarkup -->
<a id='snippet-commandsPageMarkup'></a>
```razor
<form id="create" @onsubmit="Create">
    <input id="create-name" @bind="hireName" placeholder="Name" aria-label="Name to hire"/>
    <button id="create-submit" type="submit" disabled="@(!Query.Commands.CanCreateEmployee)">Hire</button>
</form>
@foreach (var hireError in hireErrors)
{
    <p class="error hire-error" role="alert">@hireError</p>
}
<p>
    <label>Rename to <input id="rename-to" @bind="renameTo" aria-label="Rename to"/></label>
</p>

<table id="employees" data-ready="@Ready">
    <thead>
        <tr><th>Id</th><th>Name</th><th>Active</th><th></th></tr>
    </thead>
    <tbody>
    @foreach (var row in rows)
    {
        <tr data-id="@row.Id">
            <td>@row.Id</td>
            <td class="name">@row.Name</td>
            <td class="active">@ActiveText(row)</td>
            <td class="actions">
                <button class="toggle" @onclick="() => SetActive(row)">@ToggleText(row)</button>
                <button class="rename" disabled="@(!Query.Commands.CanRenameEmployee)" @onclick="() => Rename(row)">Rename</button>
                <button class="delete" disabled="@(!row.CanDeleteEmployee)" @onclick="() => Delete(row)">Delete</button>
            </td>
        </tr>
    }
    </tbody>
</table>
```
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor#L14-L47' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Policies, validation and read-only

A command with no policy is allowed. A policy decides who may send it and, for a targeted command, against which rows: `ICommandPolicy<TCommand>` decides for the caller as a whole, and `ICommandPolicy<TCommand, TEntity>` adds a row condition that the server runs in the database, which is also what each row's `Can*` member reads. A policy that implements `ICommandReasons` says why it refuses, which is what `WhyNot*` reads. `ICommandPayloadPolicy` decides from what the command carries, DataAnnotations, `ICommandValidator<TCommand>` and [FluentValidation](command-policies.md#fluentvalidation) validators answer with errors that name the payload members they are about, and `IReadOnlyPolicy` stops every command for a while. The rules that need nothing but the command can be [shared with the client](command-policies.md#sharing-rules-with-the-client). A policy is attached with `[Command(Policy = ...)]` or `options.AddCommandPolicy<TCommand, TPolicy>()`. [Command policies](command-policies.md) covers each of them, and the order in which the server runs every check, with the status each refusal is answered with.


## The command mailbox

A command a bus carries is answered `Pending`, and without a mailbox its outcome is held by the node that accepted it and told only to the client that sent it. The [command mailbox](command-mailbox.md) keeps the outcome under the caller's name instead, in a store every node shares, and tells every client of that caller how the command ended. It is off unless turned on. [The command mailbox](command-mailbox.md) covers turning it on, the SQL Server and PostgreSQL stores, following it from a client, and the wire.

## Transports

Over HTTP, `MapScry` serves commands beside queries. The same processor also serves them over a SignalR hub, over a message bus, and over any transport a host writes, with the same checks, limits and audit.

### Over SignalR

A client created with `ScrySignalRClient.Create` sends commands over the hub, re-attaches over it when the connection comes back, and reads capabilities from it. The hub method calls the same processor, so the limits, policies and audit are the same, and the caller is identified the same way as by the HTTP endpoint. A refusal throws the same exception as over HTTP.

A write over a hub is not protected the way one over HTTP is: see [Writes over a hub](live-queries.md#writes-over-a-hub).

### Over a message bus

A command does not have to be handled on the server. A dispatcher can claim it, carry it to a worker over a message bus, and complete it when the worker reports how it ended. Each bus has a package of its own, described on its own page:

| Bus | Package |
| --- | --- |
| [NServiceBus](commands-nservicebus.md) | [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/), which also carries changes between servers |
| [MassTransit](commands-masstransit.md) | [Scry.Server.MassTransit](https://nuget.org/packages/Scry.Server.MassTransit/) |
| [Rebus](commands-rebus.md) | [Scry.Server.Rebus](https://nuget.org/packages/Scry.Server.Rebus/) |
| [Wolverine](commands-wolverine.md) | [Scry.Server.Wolverine](https://nuget.org/packages/Scry.Server.Wolverine/) |

Each package has the same three parts: an option on the server that claims commands, a handler on the server's bus that receives how each command ended, and a hook on the worker that reports it. The rest of this section applies to all four.

A bus changes where a command is handled, not how it is checked. The server that receives the command binds it and runs [every check](command-policies.md#the-order-of-the-checks) first: the read-only switch, the caller-wide policy, the target, the [payload policy](command-policies.md#deciding-from-the-payload) and the [validators](command-policies.md#saying-what-was-wrong). Only a command that passes them all is accepted and handed to the bus, so a handler on a worker never sees a command its caller was not allowed to send. The worker receives the caller's name in a header but not the rest of the caller's identity, so a permission that depends on the payload belongs in a payload policy on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The server sends the command with two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller). The worker handles it, and the bus package on the worker reports how it ended. The client sees the same outcome as it would for an in-process handler. It usually arrives after the sync window (`ScryOptions.CommandSyncWindow`, how long the server waits for an outcome before it answers `Pending`) has passed, so the client receives it on the stream of receipts (`CommandReceipt`, the server's reports on the command) described in [A command that takes longer](commands.md#a-command-that-takes-longer).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that no dispatcher claims stays with its in-process handler. A command that two dispatchers claim stops the server from starting.
- A handler of a command with a result returns it with `SetScryResult(result)`. When the [disclosure audit](disclosure-audit.md) is on, `SetScryResult(result, rows)` also names the rows the result was made from, and the receipt carrying the result is recorded as carrying them.
- A handler on a worker cannot report errors to the sender the way an in-process handler can. A handler that throws is retried as far as the bus is set to retry, and a command whose message runs out of retries fails with the fixed message `Command execution failed.`
- A bus delivers a message at least once, so a worker can be handed a command it has already handled. A handler whose work must not be done twice sees to that itself: see [Idempotent handlers](commands.md#idempotent-handlers).
- Nothing orders commands carried over a bus.
- Only the node that accepted a command holds its outcome, so the report of how the command ended has to reach that node. How it gets there differs by bus, and each bus's page says how. A host that keeps [the command mailbox](command-mailbox.md) in a store its nodes share has no such need for a command the mailbox keeps: any node finishes it, and the caller is told how it ended wherever they next connect. That is a command from a caller with a name that the host has not left out with `Skip<TCommand>()`. Any other is never kept, so its report still has to reach the node that accepted it, and a node it reaches instead drops it. The same holds while a deployment is turning the mailbox on: a node still running without it drops the report of any command it did not accept. So change how reports are routed only once every node keeps the mailbox, and only where every carried command is kept.
- A worker's writes reach live queries when the server reports a targeted command's target as changed on completion, through a change probe, or through the poll. A worker on NServiceBus can also publish its changes, as described in [Changes from the worker](commands-nservicebus.md#changes-from-the-worker). The outcome and the live query's next answer can arrive in either order: see [Seeing what a command wrote](commands.md#seeing-what-a-command-wrote).<!-- endInclude -->


### Dispatching to another bus

A bus with no Scry package needs the same three parts the packages have: a dispatcher on the server, a hook on the worker that reports how each command ended, and a handler on the server that hears the report. `Scry.Server.Rebus` is the smallest package to read as an example: `RebusDispatcher` is the dispatcher, `CompletionStep` and `CompletionErrorHandler` report from the worker, and `RebusCommandCompletedHandler` hears the report.

**The dispatcher** implements `ICommandDispatcher`:

| Member | Does |
| --- | --- |
| `bool CanDispatch(Type commandType)` | Says whether this dispatcher carries commands of that server class. Asked at startup, and for each command accepted. |
| `Task Dispatch(CommandEnvelope envelope, Cancel cancel)` | Hands the command on. Completes once it has been handed on, not when it has been handled. |

It is added with `options.AddDispatcher<TDispatcher>()`, which resolves it from the container, so the host registers it there too, or with `options.AddDispatcher<TDispatcher>(factory)`, which `AddScry` registers as a singleton. Dispatchers are asked in the order they were added, and the first that claims a command carries it. A command that no dispatcher claims goes to its in-process handler. The server refuses to start where two dispatchers claim one command, where a command has neither a dispatcher nor a handler, or where a dispatcher was added but is not registered in the container. The packages claim nothing until told, through `BusCommands` (`For<T>()`, `ForAll()`), and `BusCommands.Claims(type)` is there for a dispatcher of the host's own to use the same way.

`Dispatch` is called only after the command has passed [every check](command-policies.md#the-order-of-the-checks) and been accepted. The envelope carries what the other end needs:

| Member | Holds |
| --- | --- |
| `Id` | The id the client gave the command. The outcome is reported under it. |
| `Name` | The command's wire name. |
| `CommandType` | The server's class the payload was bound into. |
| `Command` | The bound instance, holding only what the client may set. |
| `Caller` | Who sent it, as `ScryOptions.Caller` said; `null` for an anonymous caller. |
| `Source` | The source a targeted command acts on; `null` for an untargeted one. |
| `Keys` | The target row's key values, in key order; empty for an untargeted command. |
| `ResultType` | The class a handler answers with, or `null`. |

The packages send `Command` as the bus message, with `Id` in the `ScryCommandHeaders.CommandId` header (formatted `"D"`) and `Caller` in `ScryCommandHeaders.Caller`, which they leave out for an anonymous caller. The `cancel` token is the host's: it is cancelled when the application stops, not when the request ends, since the request can end before the command does. If `Dispatch` throws, the command fails with `Command dispatch failed.`, and the exception goes to the [audit trail](observability.md).

**The worker** handles the message, then reports how it ended. The packages report once the handler has returned. Rebus sends the report inside the message's own transaction, so it leaves only if the handler's work is kept, and only once for a message that was retried. A completed command's report carries the id, the result for a command that has one, serialized with `ScryJson.Options` as the server serializes its own results, and the rows the result was made from, written by `ScryDisclosureRow.Serialize`. A failed command's report carries the id and a message a caller may read. When a message runs out of delivery attempts, the packages report its command as failed with `Command execution failed.` Rebus's report message, `RebusCommandCompleted`, holds plain values only, so the bus's serializer never has to understand a Scry type.

**The server** hears the report and finishes the command through `ScryProcessor`, which the report's handler takes from the container:

| Method | Reports |
| --- | --- |
| `CompleteCommand(id, result)` | That the command completed. `result` is the handler's result as a `JsonElement`, or `null` for a command with no result. |
| `CompleteCommand(id, result, rows)` | The same, with the rows the result was made from, read back with `ScryDisclosureRow.Parse`. Where the [disclosure audit](disclosure-audit.md) is on, the receipt carrying the result is recorded as carrying them. |
| `FailCommand(id, message)` | That the command failed. `message` is exactly what the client is shown (cut to 1,024 characters), so it says only what a caller may read. |

Each has an asynchronous form, `CompleteCommandAsync` and `FailCommandAsync`, which also takes the services of the scope the report is handled in, and is the one to call where the host keeps [a mailbox](command-mailbox.md): it finishes the command in the mailbox's store, on whichever node it runs.

Each returns `false` where the command is not one this server holds in flight: unknown, already finished, or pruned. So a redelivered report changes nothing, and neither does one that reaches a node that did not accept the command, unless the host keeps a mailbox, where any node finishes it. Each package gets the report to the node that accepted the command in its own way: Rebus and NServiceBus reply to the address the command came from, MassTransit hands every report to every node, and Wolverine replies where the transport carries a reply address and otherwise publishes the report for the application to route ([Commands over Wolverine](commands-wolverine.md#on-the-server)).

What happens next is the same as for an in-process handler. A command whose report never arrives fails with `No completion was received.` once twelve times `CommandRetention` has passed.

### Hosting without HTTP

`ScryProcessor.SendCommand` is the programmatic form of the command endpoint, for a host's own transport. It enforces every bound (validation, policies, the target check, the limits) and yields the receipts. It throws for each refusal before anything is dispatched. `Receipt` is the programmatic re-attach, and `Capabilities` reads the capabilities. On the client, the `ScryClient` constructor takes `commandTransport`, `receiptTransport` and `capabilitiesTransport` alongside the query delegates, and `mailboxTransport` and `acknowledgeTransport` for [the mailbox](command-mailbox.md#the-mailbox-on-the-wire). Without them, sending a command throws a `NotSupportedException` that says which transport to supply, and `Can` returns `false`.


## Security

- The payload is bound into the server's own class, through only the properties the server allows. Unknown members are rejected, enums are accepted by name only, and nesting depth is limited. The command name the client sends is looked up among the server's commands, and the client's class is never trusted.
- A target the caller may not act on gets exactly the same response as one that does not exist. The exception is a row the caller can read whose `ICommandReasons` policy refuses it. That row's `WhyNot*` member already shows the reason, so the `409` carrying it tells the caller nothing new. A reason shows a value of the row only as part of a joined reason, and the server reads that value the way a query reads it: allow-listed, masked and audited. See [Showing the row's own values](command-policies.md#showing-the-rows-own-values).
- When the [disclosure audit](disclosure-audit.md) is on, each receipt sent to a caller is recorded with the row the command was sent against, and so is the list of commands a caller may send. A handler whose result contains data from other rows names those rows, with `context.Discloses` in process or `SetScryResult(result, rows)` on a bus. The receipt carrying the result is then recorded as carrying them. See [What host code sends](disclosure-audit.md#what-host-code-sends).
- A command's outcome is returned again only to the caller that sent it. Anyone else who requests it by its id gets the same response as for an unknown command.
- [The mailbox](command-mailbox.md) is addressed by the caller's name and by nothing else. A caller reads and acknowledges only what was sent under their own name, and a caller with no name is refused one. So `ScryOptions.Caller` has to name one person: a name two people share shows each of them the other's commands.
- The read-only switch is asked before anything about the caller or the command, so its refusal tells every caller the same thing.
- An error names only a member the sender set, or none. One naming anything else fails the command with the fixed message. A validator is asked only once the caller is allowed to send the payload, so it cannot be used to learn whether a name is taken.
- Capabilities are advisory. They decide what a screen enables, never what the server accepts.
- Commands are off by default, and when they are off no command route is mapped. Only the capabilities route stays, and only where the model declares a capability.
- A file is the sender's word and a stream of bytes: its name is not a path, its content type is not what it holds, and only its size is checked against what arrived. See [What is said of a file](#what-is-said-of-a-file).
- Over HTTP, a command is sent as `application/json`, or as `multipart/mixed` where it carries files. A cross-site form can declare neither, and `multipart/form-data`, which it can, is refused. A write over a SignalR hub has no such protection. [Writes over a hub](live-queries.md#writes-over-a-hub) says what a hub that authenticates by cookie needs, and how a policy reads the caller on a hub call.

See [Security](security.md#commands) for the full security model.


## What it does not do

- No transaction spans two commands, and nothing orders commands carried over a bus.
- [Files](#files) are not stored, scanned or resumed. Each reaches the handler as a stream, and a connection lost part way fails the command.
- Nothing runs in the server once the request that sent a command has ended. An in-process handler is as long-lived as its request, and work that has to outlast one, or survive a restart, goes to a [message bus](#over-a-message-bus).
- The client neither retries a refused command nor queues one while offline. The caller decides what to do about a refusal.
- Nothing makes a command run exactly once. One sent again after an answer that did not say whether it ran, or delivered again by a bus, reaches its handler twice: see [Idempotent handlers](#idempotent-handlers).
- Without [a mailbox](command-mailbox.md), re-attaching works only on the same node. The node that accepted a command keeps its outcome, so a client that asks a different node is told the command is unknown, and so is one that asks after a restart. Turn the mailbox on with a store the nodes share, pin a client to its node, or accept `Unknown` outcomes across a deployment.


## From F#

<!-- snippet: fsharpCommand -->
<a id='snippet-fsharpCommand'></a>
```fs
/// A command from F#: the generated class, its properties set in the constructor call, sent through
/// the generated facade. The outcome is a Task like any other — Completed where the server decided
/// it within the client's CommandWait (three seconds by default), Pending with its Completion to
/// await where it did not.
let rename (query: ScryQuery) (id: int) (name: string) =
    query.Commands.RenameEmployee(RenameEmployee(Id = id, Name = name))

/// A command that answers with a result: the typed outcome's Value is the class the handler
/// answered with, read only once EnsureCompleted has said the command did complete.
let hire (query: ScryQuery) (name: string) (departmentId: int) =
    task {
        let! outcome =
            query.Commands.CreateEmployee(CreateEmployee(Name = name, DepartmentId = departmentId, Status = Status.FullTime))

        return outcome.EnsureCompleted().Value.Id
    }
```
<sup><a href='/samples/Sample.FSharp/Commands.fs#L8-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-fsharpCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->
