# Commands

A command is a write: a message that the client sends, and that the server validates, authorizes and handles. Queries never write.

<img src="../samples/Sample.Tests/CommandUiTests.SampleCommands.verified.png" border="1" alt="The sample's commands page: a live table of employees, each row with Deactivate, Rename and Delete buttons, only the inactive row's Delete enabled, and a form to hire">

A command is handled in one of two places:

- **In the request**, by a [handler](#handling-one). The client is told the outcome when the handler returns.
- **On a worker**, over a [message bus](#over-a-message-bus). Use this for work that takes longer than a request should, or that has to survive a restart.

Either way, a client that has waited a few seconds can show the command as [pending](#a-command-that-takes-longer) and carry on. What the command wrote reaches every screen through the [live queries](live-queries.md) that read it.

The server trusts nothing the client sends. It binds each command into its own class and checks it against its own policies.


## Declaring a command

A command is a class in the model marked `[Command]`. Its public read-write properties are its payload.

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

- `[Command(typeof(Employee))]` targets a row. The command carries the row's key in a property named `Id` or `EmployeeId`, and its policy can decide row by row.
- `[Command]` alone has no target. `CreateEmployee` acts on no existing row.
- `Result` names the class the command returns.
- `Name` sets the name clients use. To rename a command without breaking older clients, list the old name in [`[PreviousNames]`](annotations.md#renaming).
- `IgnoreQueryFilters = true` finds a row that a query filter hides, to [restore](query-filters.md#restoring-a-row) a soft-deleted one.
- `[CommandIgnore]` leaves a property out of the payload, for the server to fill.
- A payload property can be a scalar, an enum, a `byte[]`, or a list of these. It can also be a [file](#files).
- Validation attributes, such as `[StringLength]`, are [checked](command-policies.md#dataannotations) before anything runs.

An existing message class becomes a command when it is annotated. It needs no other change.

The generator writes a client class for each command and each result, and a method for each command on `Query.Commands`. Nullability is carried over, and the server refuses an explicit null where the model declares a value.


## Turning commands on

Commands are off until `MaxPendingCommands` is set. It limits how many can be in flight at once. While it is zero there is no command route, and every `Can*` member reads `false`. Once it is set, every command in the model needs a [handler](#handling-one) or a [dispatcher](#over-a-message-bus) that claims it, or the server refuses to start.

Register the handlers, then turn commands on in the Scry options:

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

/// <summary>Commands on, and their policies.</summary>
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
    return options;
}
```
<sup><a href='/samples/Sample.CommandHandlers/SampleCommands.cs#L22-L60' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

[Command policies](command-policies.md) covers the policies added here.

The server answers a command with a **receipt** (`CommandReceipt`): its id, its status, and its result or why it failed. For a command on a bus, the server waits a moment for the outcome (`CommandSyncWindow`, one second by default), and answers `Pending` if there is none yet.

`MapScry` maps three more routes, under the same authorization as the query endpoint:

| Route | Returns |
| --- | --- |
| `POST {pattern}/command` | The command's receipt, or a stream of receipts for a command that takes longer. |
| `GET {pattern}/command/{id}` | The same response again, for the caller that sent the command. |
| `GET {pattern}/capabilities` | The commands this caller may send, and the [capabilities](capabilities.md) it has. |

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
<sup><a href='/src/Scry.Server/ScryOptions.cs#L253-L316' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsCommands' title='Start of snippet'>anchor</a></sup>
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

- It runs in the request that sent the command, on that request's services and `DbContext`.
- Keep it as short as a request should be. A proxy may end a request that stays quiet for too long, and the handler ends with it. Longer work goes to a [message bus](#over-a-message-bus).
- When it returns, the context is saved if anything changed. To save differently, set `ScryCommandContext.SaveChanges` to `false`. A handler that needs a new row's key saves the context itself.
- To fail with a message the client sees, throw a `ScryCommandException`. It can also [name the payload members at fault](command-policies.md#saying-what-was-wrong). Any other exception gives the client `Command execution failed.`, and the real one goes to the [audit trail](observability.md).
- If the caller's connection ends first, the handler's `cancel` token is cancelled and the command fails. Once the handler has returned, the save always runs to its end. The application stopping does not cancel a handler.
- With `ScryChangeInterceptor` on the context, the save makes [live queries](live-queries.md#turning-it-on) run again.

Each command has one handler: an `ICommandHandler<TCommand>`, or an `ICommandHandler<TCommand, TResult>` if it has a result. The handler is given a `ScryCommandContext`:

| Member | Holds |
| --- | --- |
| `Services` | The request's services. |
| `Db` | The request's context. |
| `CommandId` | The id the client gave the command. |
| `Command` | The command's name. |
| `Caller` | Who sent it, or `null` for an anonymous caller. |
| `TargetKeys` | The key of the targeted row, already checked against its policies. Empty if the command has no target. |
| `SaveChanges` | Whether `Db` is saved after the handler returns. `true` by default. |
| `Discloses(...)`, `Disclosed` | Names the rows a result was made from, for the [disclosure audit](disclosure-audit.md#what-host-code-sends), and lists those named so far. |

### A transaction around a command

A handler that saves and then fails has still saved. To keep every command whole or not at all, name a transaction to run each one in:

<!-- snippet: useCommandTransaction -->
<a id='snippet-useCommandTransaction'></a>
```cs
_.UseCommandTransaction<ContextTransaction>();
```
<sup><a href='/src/Scry.Tests/CommandInRequestTests.cs#L312-L314' title='Snippet source file'>snippet source</a> | <a href='#snippet-useCommandTransaction' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The host writes the transaction:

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

This one is over the request's context:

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

For each command, the server:

1. Begins the transaction, before it resolves the request's context.
2. Runs every [check](command-policies.md#the-order-of-the-checks) and the handler inside it, and saves the context.
3. Commits it. If that fails, so does the command.
4. Disposes it before answering. Without a commit, that undoes everything.

A command on a bus is committed once it has been handed on, so a dispatcher that sends through the transaction sends nothing unless it commits.

The server constructs the transaction itself, from the request's services. If it opens something the context is built on, take that in the constructor and not the context. A host that calls `ScryProcessor.SendCommand` itself passes its services and no context.

### Idempotent handlers

Nothing makes a command run exactly once. It can run twice in two ways:

- **Somebody sends it again.** After `Unknown`, a lost connection, `Command dispatch failed.` or `No completion was received.`, the first one may have run after all. The second has a new id, so the server sees an unrelated command. The clients never resend a command on their own.
- **A bus delivers it again.** Every bus may do this. The command's id is the same each time.

A handler whose work must not be done twice has to guard against it. Any one of these is enough:

- **Limit the rows it applies to.** Give its policy a [`Rows`](command-policies.md#writing-a-policy) such as `_ => _.Status == Status.Pending`. The second send finds the row already moved, and is refused.
- **Write a value, not a change to one.** Setting a quantity twice is harmless. Adding to it twice is not.
- **Let the sender choose a new row's key**, such as a `Guid`, so that the second insert finds the row already there. Where the database makes the key, put a unique index on something else that identifies the row, such as an order reference.
- **On a worker, record the command's id** (`ScryCommandHeaders.CommandId`) in the transaction the work commits in, and skip a command already recorded.

A [transaction around the command](#a-transaction-around-a-command) is a different guarantee. It keeps a command from being half done, not from being done twice.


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

The generated facade has a method for each command:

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
    var name = hireName;
    return Send(
        async () =>
        {
            var hired = await Query.Commands
                .CreateEmployee(
                    new()
                    {
                        Name = name,
                        DepartmentId = 1,
                        Status = Status.FullTime
                    });
            if (hired.Status == ScryCommandStatus.Completed)
            {
                status = $"Hired {name} as #{hired.Value.Id}.";
            }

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
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L95-L177' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageSend' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### Outcomes

Sending a command returns a `ScryCommandOutcome`:

| Status | Means |
| --- | --- |
| `Completed` | Done. The handler's result is on `Value`. |
| `Failed` | Not done. The handler failed, or the server refused the command for a reason a person can act on: the row is gone or refused, the payload is invalid, or the server is read-only. `Error` says why, and `Errors` lists what is wrong with the payload. |
| `Pending` | Not finished when the client stopped waiting. Await `Completion` for the outcome. Until then, the command is listed in `PendingWork`. |
| `Unknown` | The connection was lost, and the client could not find out how the command ended. It may have run. |

`Error` holds the message from a policy, the read-only switch or a `ScryCommandException`, cut to 1,024 characters. Where there is none, it is one of these:

| `Error` | Status | When |
| --- | --- | --- |
| `The command's target was not found.` | `Failed` | The row is gone, or this caller may not see it or act on it. |
| `The payload of command '{name}' is not valid:` and each error's message | `Failed` | Validation failed. `Errors` lists the errors. |
| `Command execution failed.` | `Failed` | The handler threw, or a message on a bus ran out of retries. |
| `Command dispatch failed.` | `Failed` | The command could not be handed to the bus. |
| `The caller left before the command finished.` | `Failed` | The connection ended while the handler was running. |
| `The server stopped before the command finished.` | `Failed` | The same, because the application was stopping. |
| `No completion was received.` | `Failed` | No worker reported an outcome within twelve times `CommandRetention`. |
| `The command was not accepted.` | `Failed` | The [mailbox](command-mailbox.md)'s store failed while the command was being sent. Told only to a client that asks again by id. |
| `The server no longer holds this command's outcome. It may have run.` | `Unknown` | The client asked again, and got a `404`. |
| `The server would not say what became of this command (…). It may have run.` | `Unknown` | The client asked again, and was refused. |
| `Its outcome was read by another of this caller's clients.` | `Unknown` | A command listed from [the mailbox](command-mailbox.md) left it before this client was told. |
| `The command's connection ended before its outcome, and the retry policy declined to ask for it again.` | `Unknown` | `Reconnect` gave up. |
| `The command's connection ended before its outcome, and this client's transport cannot ask for it again.` | `Unknown` | The client has no `receiptTransport`. |
| `The command's connection ended before the server answered it, so whether it was accepted is unknown.` | `Unknown` | The connection ended before any answer, after the sender had stopped waiting. |
| `The client was disposed before the command's outcome arrived.` | `Unknown` | In TypeScript, `The commands were closed before the command's outcome arrived.` |

Any other refusal throws, as it does for a query: `ScryRequestException`, `ScryPermissionException` or `ScryStaleClientException`. The command did not run. After a `CommandLimit` refusal, it is safe to send it again. [The order of the checks](command-policies.md#the-order-of-the-checks) lists every refusal.

If the connection ends before the server answers, a sender still waiting gets a `ScryWireException`. The command may or may not have run.

Cancelling the token stops the waiting, and not the command. The send throws `OperationCanceledException`, and the command stays in `PendingWork` until its outcome arrives. A token that is already cancelled sends nothing.

The diagram shows every way a send can end:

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

`EnsureCompleted()` throws for any status other than `Completed`.

### A command that takes longer

Two waits decide when a command is reported as `Pending`:

- **The client's**, `ScryClient.CommandWait`, three seconds by default. A command that ends within it is returned as `Completed` or `Failed`. One that does not is returned as `Pending`, and its `Completion` finishes later.
- **The server's**, `CommandSyncWindow`, one second by default, and only for a command on a bus. If the outcome arrives within it, the server answers with one JSON receipt. If not, it streams a `Pending` receipt at once, and the outcome when it is ready.

So a command that takes a worker two seconds is `Pending` on the wire, and `Completed` in the app. A refusal that arrives after `CommandWait` is too late to throw, so it ends the command as `Failed`.

If the stream is cut, the client asks again by the command's id, under the `ScryClient.Reconnect` policy. If the server no longer has the command, or refuses to say, the outcome is `Unknown`.

A command handled in the request is never asked for again, because losing the connection stops its handler. A sender still waiting gets a `ScryWireException`, and a command already `Pending` ends as `Unknown`.

A command handled in the request:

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

A command on a bus:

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

In Blazor, render the pending-work panel once, next to the router. `Mailbox` makes it also list what the caller sent from another tab or browser ([Following the mailbox from a client](command-mailbox.md#following-the-mailbox-from-a-client)):

<!-- snippet: pendingWorkMarkup -->
<a id='snippet-pendingWorkMarkup'></a>
```razor
<ScryPendingWork Mailbox="@SignedIn" />
```
<sup><a href='/samples/Sample.WebClient/App.razor#L5-L7' title='Snippet source file'>snippet source</a> | <a href='#snippet-pendingWorkMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<img src="../samples/Sample.Tests/CommandUiTests.SamplePendingWork.verified.png" border="1" alt="The pending-work panel: one rename, pending for 3.2 seconds, with Clear finished and Close">

The panel opens when a command goes pending. It removes a completed command after eight seconds (`CompletedLinger`), and keeps a failed or unknown one until somebody clears it. It does not take the focus when it opens, and tells a screen reader instead. <kbd>Esc</kbd> closes it.

In WPF or Windows Forms, bind a list to the store. It raises `Changed` on the synchronization context the command was sent from.

`ScryPendingWork` takes four parameters:

| Parameter | Default | Means |
| --- | --- | --- |
| `Store` | the client's `PendingWork` | The store to list. |
| `Mailbox` | `false` | Whether to also follow [the command mailbox](command-mailbox.md). |
| `AutoOpen` | `true` | Whether the panel opens by itself. |
| `StylesHref` | the package's stylesheet | The stylesheet to use, or `null` for none. An app with its own styles must clip `.scry-commands-status` and not set it to `display: none`, or a screen reader is told nothing. |

Each pending command holds one response open, which counts against a browser's connection limit over HTTP/1.1 ([Over SignalR instead of HTTP](live-queries.md#over-signalr-instead-of-http)).

#### Labelling a command

The panel shows each command by its `Label`. By default that is its name and row, such as `SetEmployeeStatus · Employee 3`. Use `ScryCommandLabels` to make a label from the command:

<!-- snippet: commandLabels -->
<a id='snippet-commandLabels'></a>
```cs
services.AddScryCommandLabels(_ => _.Add<SetEmployeeStatus>(_ => $"Set 'Employee {_.Id}' status to {Statuses.Text(_.Status).ToLowerInvariant()}"));
```
<sup><a href='/samples/Sample.WebClient/Program.cs#L38-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandLabels' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Without a container, add labels to the client's `CommandLabels`. A label that throws falls back to the default.


## Files

A command can carry files. Each is a `ScryFile` property, with a `[CommandFile]` that sets its size limit and content types:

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

- The size limit is in bytes, and is required.
- The content types are optional. With none, any type is taken. `image/*` takes every image type.
- A `ScryFile?` may be left out.
- For several files, use several properties. A list of files is refused at startup.

A small file can also be a `byte[]` property, which is sent inside the command's JSON:

| | `byte[]` | `ScryFile` |
| --- | --- | --- |
| Sent | As base64, in the command's JSON | After the command, as it is |
| Largest size | `MaxCommandBytes` (64 KB by default), shared with the rest of the command | Its own, from `[CommandFile]` |
| In the server's memory | Whole | 16 KB at a time |
| What policies, validators, [the mailbox](command-mailbox.md) and the [audit trail](observability.md) see | The bytes | The name, content type and length |
| Over SignalR, MCP or a message bus | Yes | No |

### Handling a file

`OpenAsync` gives the handler the file as a stream, read from the request as it arrives:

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

Every check on the command is made before a file is read. In the handler:

- **Read each file once.** A second `OpenAsync` throws. If a file is needed twice, copy it somewhere first. Policies and validators cannot open files.
- **Open several files in the order of their property names.** Opening one skips those before it.
- **Read asynchronously.** A synchronous read throws.
- **A file may be left unread.** It is dropped.

**A command completes only if every file arrived whole.** If the sender stops early, or sends more or less than it said, the command fails, its changes are not saved, and [a transaction around the command](#a-transaction-around-a-command) is rolled back. Two things are left for the handler to undo: a `SaveChangesAsync` of its own made before it had read every file, where there is no transaction, and anything written outside the database, such as half a blob.

To test a handler without a server, construct a `ScryFile` from a name, a content type, a length and a function that opens the bytes.

### Sending a file

On the client the property is a `ScryUpload`, made from a path, an array (`FromBytes`) or a stream (`FromStream`):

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

In Blazor, make it from the file the browser chose:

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

- **A file that is too large or of the wrong type** gives a `Failed` outcome before anything is sent.
- **`CommandWait` starts once the files have been sent.** The TypeScript client counts from the start.
- **Cancelling stops an upload in progress**, and the command fails. Dispose a stream given to `FromStream` only after the send returns.
- **Files go over HTTP only.** `ScrySignalRClient` throws a `NotSupportedException`. An app on the hub sends its files with a second client, made by `ScryClient.ForHttp`.
- **Blazor WebAssembly holds the whole request in memory**, unless the app turns on request streaming (`SetBrowserRequestStreamingEnabled`), which needs HTTP/2 and a browser that supports it.

### What is said of a file

A file's name, content type and length are only what the sender claims:

- **The length** may be left out. One over the limit is refused, and the bytes that arrive are held to any other.
- **The content type** must be one the property takes, but says nothing about the contents. If that matters, look at the bytes, as the handler above does.
- **The name** is refused if it is over 255 characters, holds a `/` or `\`, or has a control character or one that reverses the direction of text. It is then safe to show, but not to store a file under, since names such as `CON` and `a:b` pass. Give a stored file a name of the server's making.

The name is kept in the mailbox and the audit trail with the rest of the payload. It can be personal data.

### Limits on files

| What | Bounded by | Past it |
| --- | --- | --- |
| The command itself | `MaxCommandBytes` | `413` |
| One file, by the length claimed | Its `[CommandFile]` | `400`, with an error on the property |
| One file, as it arrives | The same number | A `Failed` outcome, with an error on the property |
| All the files one command can carry | `MaxCommandFileBytes`, 30,000,000 by default | The server does not start |
| The whole request | What the largest command in the model could need | `413` |

To accept larger files, raise `MaxCommandFileBytes`. Scry then raises Kestrel's own limit, for commands with files and nothing else. A `RequestSizeLimit` on the endpoint, or a limit in IIS or a proxy, is the host's to raise.

**Lowering a limit does not reach older clients.** They check files against the limit they were generated with, and go on sending what the server now refuses. [Client usage](client-usage.md#risks) says which versions do.

**A slow upload takes up a place.** It counts against `MaxPendingCommands`, and keeps any transaction open, until its files have arrived.

**A slow check holds the upload.** The file waits while policies and validators run, and with it the connection and any transaction. Give a check that calls something slow a time limit of its own, since it may not be told that the sender has gone.

**A refusal during a long upload can be lost.** Over HTTP/1.1 the client may still be sending when the server refuses, and then sees a broken connection in place of the reason. `Can{Command}` says beforehand whether the caller is allowed.

**No bus carries a file.** If a [dispatcher](#over-a-message-bus) claims a command with a file, the server refuses to start. Have a handler store the file, then send a message that says where it is.


## Seeing what a command wrote

The screen that sent a command sees what it wrote as every other screen does, through a live query:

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
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor.cs#L60-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The handler's save makes the live query run again, and so does the completion of a command that targets a row the query reads. After a bulk write, such as an `ExecuteUpdate`, call `ScryChanges.Notify`. A [change probe or the poll](live-queries.md#what-tells-a-live-query-to-run-again) catches the rest.

The outcome and the new rows can arrive in either order. Take the status from the outcome, and the rows from the live query. A screen that must show its own write as soon as `Completed` arrives should run the query once more.


## What a caller may do

Two members tell a screen whether to enable a button. Both are advisory: the server checks again on every command.

- **For the command:** `Query.Commands.CanCreateEmployee` says whether this caller may send it at all. It is `false` until the server has answered, so await `Client.Ready`, or listen to `CapabilitiesChanged`. `Client.RefreshCapabilitiesAsync()` asks again.
- **For a row:** `CanDeleteEmployee`, a member of the target's query model, says whether this caller may send it against that row. The database computes it from the policy, so a query can filter and order by it, and a live query keeps it current.

Each has a partner that says why not, for a tooltip: `WhyNotCreateEmployee` and `WhyNotDeleteEmployee`. It is `null` where the command is allowed. Otherwise it holds the [policy's reason](command-policies.md#saying-why), or `Not permitted.` if the policy gives none.

For something that is not a command, such as opening a screen, declare a [capability](capabilities.md).

<!-- snippet: commandsPageMarkup -->
<a id='snippet-commandsPageMarkup'></a>
```razor
<form id="create" @onsubmit="Create">
    <input id="create-name" @bind="hireName" placeholder="Name" aria-label="Name to hire"/>
    <button id="create-submit" type="submit" disabled="@(!Query.Commands.CanCreateEmployee)">Hire</button>
</form>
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
<sup><a href='/samples/Sample.WebClient/Pages/Commands.razor#L14-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandsPageMarkup' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Policies, validation and read-only

A command with no policy is allowed. [Command policies](command-policies.md) covers:

- Who may send a command, and against which rows (`ICommandPolicy`).
- The reason a refusal gives (`ICommandReasons`).
- Deciding from the payload (`ICommandPayloadPolicy`).
- Validating the payload, with DataAnnotations, `ICommandValidator<TCommand>` or [FluentValidation](command-policies.md#fluentvalidation).
- Stopping every command for a while (`IReadOnlyPolicy`).
- The order of the checks, and the status of each refusal.


## The command mailbox

Without a mailbox, the outcome of a command on a bus is held by the node that accepted it, and told only to the client that sent it. The [command mailbox](command-mailbox.md) keeps it for the caller instead, in a store every node shares, so that any of their clients can be told. It is off unless turned on.

## Transports

`MapScry` serves commands over HTTP. They can also go over SignalR, be carried by a message bus, or arrive over a host's own transport, with the same checks, limits and audit.

### Over SignalR

A client made with `ScrySignalRClient.Create` sends commands over the hub, with the same outcomes and exceptions. A hub that authenticates by cookie needs protection against cross-site writes: see [Writes over a hub](live-queries.md#writes-over-a-hub).

### Over a message bus

A dispatcher hands a command to a message bus, and completes it when the worker reports how it ended. Each bus has a package:

| Bus | Package |
| --- | --- |
| [NServiceBus](commands-nservicebus.md) | [Scry.Server.NServiceBus](https://nuget.org/packages/Scry.Server.NServiceBus/), which also carries changes between servers |
| [MassTransit](commands-masstransit.md) | [Scry.Server.MassTransit](https://nuget.org/packages/Scry.Server.MassTransit/) |
| [Rebus](commands-rebus.md) | [Scry.Server.Rebus](https://nuget.org/packages/Scry.Server.Rebus/) |
| [Wolverine](commands-wolverine.md) | [Scry.Server.Wolverine](https://nuget.org/packages/Scry.Server.Wolverine/) |

Each package has three parts: an option on the server that claims commands, a handler on the server that hears how each one ended, and a hook on the worker that reports it.

The server runs [every check](command-policies.md#the-order-of-the-checks) before it hands a command to the bus, so a worker never sees one that its caller was not allowed to send. The worker is told the caller's name and nothing else about them, so a permission that depends on the payload belongs in a [payload policy](command-policies.md#deciding-from-the-payload) on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The client sees the same outcome as it would from an in-process handler, usually after being told `Pending` first ([A command that takes longer](commands.md#a-command-that-takes-longer)). The message carries two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that nothing claims goes to its in-process handler.
- A handler returns a result with `SetScryResult(result)`. With the [disclosure audit](disclosure-audit.md) on, `SetScryResult(result, rows)` also names the rows the result was made from.
- A handler on a worker cannot send errors back. One that throws is retried as the bus is set to, and when the retries run out the command fails with `Command execution failed.`
- A bus may deliver a command twice, and commands in any order. See [Idempotent handlers](commands.md#idempotent-handlers).
- The report of how a command ended has to reach the node that accepted it, and each bus's page says how it does. With a [command mailbox](command-mailbox.md) in a store the nodes share, any node can finish a command the mailbox keeps. Before relying on that, have every node keep the mailbox, and have it keep every carried command.
- A worker's writes reach live queries when a targeted command completes, or through a change probe or the poll. A worker on NServiceBus can also [publish its changes](commands-nservicebus.md#changes-from-the-worker).<!-- endInclude -->


### Dispatching to another bus

Another bus needs the same three parts. `Scry.Server.Rebus` is the smallest package to read as an example: `RebusDispatcher` is the dispatcher, `CompletionStep` and `CompletionErrorHandler` report from the worker, and `RebusCommandCompletedHandler` hears the report.

**The dispatcher** implements `ICommandDispatcher`:

| Member | Does |
| --- | --- |
| `bool CanDispatch(Type commandType)` | Says whether this dispatcher carries that command. |
| `Task Dispatch(CommandEnvelope envelope, Cancel cancel)` | Hands the command on. Completes once it is handed on, not when it has been handled. |

Add it with `options.AddDispatcher<TDispatcher>()` and register it in the container, or pass a factory to `AddDispatcher` and Scry registers it. Dispatchers are asked in the order they were added. `BusCommands` gives a dispatcher the same `For<T>()` and `ForAll()` that the packages have.

`Dispatch` is called only once the command has passed [every check](command-policies.md#the-order-of-the-checks). The envelope holds:

| Member | Holds |
| --- | --- |
| `Id` | The id to report the outcome under. |
| `Name` | The command's name. |
| `CommandType`, `Command` | The server's class, and the instance the payload was bound into. |
| `Caller` | Who sent it, or `null` for an anonymous caller. |
| `Source`, `Keys` | The source and row a targeted command acts on. `null` and empty for one with no target. |
| `ResultType` | The class a handler answers with, or `null`. |

The packages send `Command` as the message, with `Id` (formatted `"D"`) and `Caller` in the `ScryCommandHeaders` headers. The `cancel` token is the host's, and not the request's, since the request can end first. If `Dispatch` throws, the command fails with `Command dispatch failed.`

**The worker** handles the message, then reports how it ended. A success carries the id, the result serialized with `ScryJson.Options`, and the rows the result was made from, written by `ScryDisclosureRow.Serialize`. A failure carries the id and a message the caller may read, and is reported only once the message has run out of retries. Send the report in the message's own transaction if the bus can, so that it leaves only if the work is kept.

**The server** hears the report and finishes the command through `ScryProcessor`:

| Method | Reports |
| --- | --- |
| `CompleteCommandAsync(id, result)` | That the command completed. `result` is a `JsonElement`, or `null` if it has none. |
| `CompleteCommandAsync(id, result, rows)` | The same, with the rows the result was made from, read back with `ScryDisclosureRow.Parse`. |
| `FailCommandAsync(id, message)` | That the command failed. The client is shown `message`, so say only what a caller may read. |

Each also takes the services of the scope the report is handled in. They return `false` for a command this server does not hold, such as one already finished, so a report delivered twice changes nothing. A report that reaches a node that did not accept the command changes nothing either, unless the host keeps a [mailbox](command-mailbox.md). Rebus and NServiceBus reply to the address the command came from, and MassTransit hands every report to every node.

A command whose report never arrives fails with `No completion was received.` after twelve times `CommandRetention`.

### Hosting without HTTP

`ScryProcessor.SendCommand` is the command endpoint for a host's own transport, with every check and limit built in. `Receipt` fetches a receipt again, and `Capabilities` reads the capabilities. On the client, give the `ScryClient` constructor a `commandTransport`, a `receiptTransport` and a `capabilitiesTransport`, and for [the mailbox](command-mailbox.md#the-mailbox-on-the-wire) a `mailboxTransport` and an `acknowledgeTransport`.


## Security

- **The payload** is bound into the server's own class, through only the properties it allows. An unknown member is refused, and enums are accepted by name only.
- **A row the caller may not act on** gets the same answer as one that does not exist. The exception is a row the caller can read, where the policy [gives a reason](command-policies.md#saying-why). Its `WhyNot*` member already shows that reason.
- **An outcome** is returned only to the caller that sent the command. To anyone else, its id is unknown.
- **`ScryOptions.Caller` must name one person** where [the mailbox](command-mailbox.md) is on. Two people who share a name see each other's commands.
- **An error** names only a member the sender set. A validator is asked only once the caller is allowed to send the payload, so it cannot be used to find out whether a name is taken.
- **`Can*` members are advisory.** They decide what a screen enables, never what the server accepts.
- **A file's** name is not a path, and its content type is not what it holds. See [What is said of a file](#what-is-said-of-a-file).
- **Over HTTP, a cross-site form cannot send a command**, since it cannot send `application/json` or `multipart/mixed`. A [SignalR hub](live-queries.md#writes-over-a-hub) has no such protection.
- **With the [disclosure audit](disclosure-audit.md) on**, each receipt is recorded. A handler whose result holds other rows' data [names those rows](disclosure-audit.md#what-host-code-sends).

See [Security](security.md#commands) for the full security model.


## What it does not do

- No transaction spans two commands, and nothing orders commands on a bus.
- A command can run twice: see [Idempotent handlers](#idempotent-handlers).
- The client neither retries a refused command nor queues one while offline.
- Nothing runs in the server after the request that sent the command has ended. Longer work goes to a [message bus](#over-a-message-bus).
- [Files](#files) are not stored, scanned or resumed.
- Without [a mailbox](command-mailbox.md), only the node that accepted a command knows its outcome. A client that asks another node, or asks after a restart, gets `Unknown`.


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
