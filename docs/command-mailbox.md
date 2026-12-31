# The command mailbox

A [command](commands.md) a bus carries is answered `Pending`, and its outcome arrives later. Without a mailbox, that outcome is held in the memory of the node that accepted the command, and only the client that sent the command knows its id. So the person who sent it never learns how it ended if the node restarts, if the worker's report reaches another node, or if they have moved to another tab, another browser or another machine.

With a mailbox, the outcome belongs to the caller rather than to a connection. The server keeps each such command in a store every node shares, under the name of the caller that sent it, and tells every client of that caller that follows the mailbox what is still being handled and how each one ended. An outcome stays there until one of those clients acknowledges it, or until the server gives up keeping it. Delivery is at least once: an outcome nobody acknowledged is told again on every connection.

The mailbox is off unless it is turned on. Off, no route is mapped, nothing is stored, and every response is byte for byte what it was.

The diagram follows one carried command between two nodes and two clients of one caller. Client B follows the mailbox on node 2. Client A sends the command to node 1 and is then closed, and the worker's report reaches node 2.

```mermaid
sequenceDiagram
    participant A as Client A
    participant One as Node 1
    participant Store as Shared store
    participant Worker
    participant Two as Node 2
    participant B as Client B

    B->>Two: GET {pattern}/command/mailbox
    Two-->>B: a result event with the whole mailbox
    A->>One: POST {pattern}/command
    Note over One: checks the command and accepts it
    One->>Store: keeps it, under the caller's name
    One->>Worker: the command, over the bus
    One-->>A: a result event with the Pending receipt
    Two->>Store: asks what changed, every PollInterval
    Store-->>Two: the new entry
    Two-->>B: a result event with the command, Pending
    Note over A: closed before the command ends
    Worker-->>Two: outcome
    Two->>Store: finishes the command
    Two-->>B: a result event with the outcome
    B->>Two: POST {pattern}/command/mailbox/ack
    Two->>Store: acknowledges it
    Two-->>B: a result event with the entry, acknowledged
```

## Turning the mailbox on

<!-- snippet: scryOptionsCommandMailbox -->
<a id='snippet-scryOptionsCommandMailbox'></a>
```cs
/// <summary>
/// Keeps each command a dispatcher carries for the caller that sent it, with how it ended, until
/// one of that caller's clients acknowledges the outcome or
/// <see cref="ScryCommandMailboxOptions.Retention"/> passes. Kept in this process's memory: see the
/// overloads for a store every node shares.
/// </summary>
/// <remarks>
/// <para>
/// Off, a command's outcome is held by the node that accepted it, for the client that sent it, and
/// a restart or another device loses it. On, the outcome is the caller's: any node answers for it,
/// and any client of that caller that reads the mailbox is given it, at least once.
/// </para>
/// <para>
/// A mailbox is addressed by <see cref="Caller"/>, so that has to name one person, and the same
/// person on every device. A command sent by nobody Scry can name is not kept.
/// </para>
/// <para>
/// A command that cannot be written to the store is refused before it is handed on, so nothing
/// finishes without its outcome having somewhere to go.
/// </para>
/// </remarks>
public void UseCommandMailbox(Action<ScryCommandMailboxOptions>? configure = null) =>
    Mailbox(configure);

/// <summary>The same, kept in <paramref name="store"/>.</summary>
public void UseCommandMailbox(IScryCommandStore store, Action<ScryCommandMailboxOptions>? configure = null) =>
    Mailbox(configure).Store = store;

/// <summary>The same, for a store built from the host's services — a connection, a path from configuration.</summary>
public void UseCommandMailbox(Func<IServiceProvider, IScryCommandStore> factory, Action<ScryCommandMailboxOptions>? configure = null) =>
    Mailbox(configure).StoreFactory = factory;

/// <summary>
/// The same, for a store that needs services of its own beside it. <paramref name="services"/> is
/// run by <c>AddScry</c>.
/// </summary>
public void UseCommandMailbox(
    Func<IServiceProvider, IScryCommandStore> factory,
    Action<IServiceCollection> services,
    Action<ScryCommandMailboxOptions>? configure = null)
{
    var mailbox = Mailbox(configure);
    mailbox.StoreFactory = factory;
    mailbox.Services = services;
}
```
<sup><a href='/src/Scry.Server/ScryOptions.cs#L423-L469' title='Snippet source file'>snippet source</a> | <a href='#snippet-scryOptionsCommandMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`UseCommandMailbox()` keeps the mailbox in the process's memory, which is enough for one node: an outcome then reaches the caller's other tabs and devices, and is lost when the process restarts. `Sample.WebServer` keeps one this way, for the command its stand-in payroll worker carries:

<!-- snippet: sampleWebCommandMailbox -->
<a id='snippet-sampleWebCommandMailbox'></a>
```cs
// SetEmployeeStatus goes to payroll rather than being handled in the request. The server
// reports it as pending, and payroll reports how it ended a few seconds later.
_.AddDispatcher<Payroll>();

// What became of each command payroll carries, kept for the caller who sent it: every tab
// and browser they sign in from is told, and reloading the page loses nothing. Kept in
// this process's memory, which is enough for one node. A restart loses it, as it loses
// payroll's queue. The caller is the signed-in user, which is ScryOptions.Caller's
// default, so nothing here names one: see DemoSignIn.
_.UseCommandMailbox();
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L121-L132' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleWebCommandMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A deployment of several nodes, or one that has to keep outcomes across a restart, needs a store they share. [Scry.Server.Commands.SqlServer](https://nuget.org/packages/Scry.Server.Commands.SqlServer/) keeps it in SQL Server, as `Sample.NServiceBusServer` does, and [Scry.Server.Commands.PostgreSql](https://nuget.org/packages/Scry.Server.Commands.PostgreSql/) keeps it in PostgreSQL ([The PostgreSQL store](#the-postgresql-store)):

<!-- snippet: sampleCommandMailbox -->
<a id='snippet-sampleCommandMailbox'></a>
```cs
// What became of each command the bus carries, kept per caller in the database both
// nodes share: so the worker's reply may land on either node, a node may restart with
// a command still out, and the caller is told how it ended wherever they next connect.
_.UseSqlServerCommandMailbox(database);

// A mailbox is addressed to a caller, so the caller needs a name. The sample reads one
// from a header, which is a demonstration and nothing to copy: leave Caller alone and
// it is the authenticated user's.
_.Caller = DemoCaller.Name;
```
<sup><a href='/samples/Sample.NServiceBusServer/NServiceBusServerHost.cs#L37-L47' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleCommandMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Two things have to be true of a host with a mailbox:

- **Commands are on.** A mailbox with `MaxPendingCommands` at zero stops the server from starting.
- **A caller has a name.** A mailbox is addressed by `ScryOptions.Caller`, which is the authenticated user's name unless set. That name has to identify one person, and the same person on every device, since whoever calls under it is told what was sent under it. A command sent by a caller with no name is not kept, and behaves as it does with no mailbox.

| Setting | Default | Means |
| --- | --- | --- |
| `Retention` | 7 days | How long an outcome nobody acknowledged is kept. After it the server gives up telling it. |
| `MaxPerCaller` | 100 | How many unacknowledged outcomes one caller may have kept. Past it, their oldest are forgotten. |
| `MaxReadersPerCaller` | 10 | How many of one caller's clients may read the mailbox at once on one node. One more is refused with `429 CommandLimit`, and a client asks again under its retry policy. |
| `Grace` | 2 seconds | How long a command that finished without ever being answered `Pending` is left for its sender to acknowledge before it is offered to the caller's other clients. |
| `PollInterval` | 1 second | How often a node with something waiting asks the store what the other nodes changed. A change made on the node itself is seen at once. |
| `Keep<TCommand>()`, `KeepAll()` | none | Keeps a command that is handled in its request too. See [What is kept](#what-is-kept). |
| `Skip<TCommand>()` | none | Leaves a command out of the mailbox, however it is handled. |

The SQL Server store keeps one table, `[scry].[Commands]`, in the database its connection string names. The application's own database is the usual choice. `UseSqlServerCommandMailbox(connectionString, store, configure)` takes the store's settings second and the mailbox's third:

| Setting | Default | Means |
| --- | --- | --- |
| `Schema` | `scry` | The schema the table is in. |
| `CreateTables` | `true` | Whether the server creates the table when it starts, under an application lock, so two nodes starting at once do not collide. With it off, a migration runs the statements in the store's `Script` property, or calls `EnsureCreatedAsync`. |
| `CommandTimeout` | 15 seconds | How long one statement may take. |

The store's connections never join an ambient transaction. So a command's row is written, and later finished, whatever becomes of a transaction the host has open around the request.

### The PostgreSQL store

The PostgreSQL store keeps one table, `scry.commands`, in the database its connection string names, and needs PostgreSQL 13 or later. `UsePostgreSqlCommandMailbox(connectionString, store, configure)` takes the same three arguments as the SQL Server method, and the store the same three settings. With `CreateTables` on, the server creates the table under an advisory lock. A migration that runs the store's `Script` itself runs it in one transaction, because the lock lasts until the transaction ends. Its connections never join an ambient transaction either.

Other nodes hear of a change once every transaction that started writing before it has ended. PostgreSQL numbers transactions across the whole server, so this counts transactions in every database on it, not only in the store's. A writing transaction left open for a long time anywhere on the server delays what the other nodes hear of a command, and loses nothing. The SQL Server store waits the same way, but only for transactions in its own database that wrote a `rowversion` column.

A store of the host's own implements `IScryCommandStore`. `ScryMemoryCommandStore` is the reference for what each member does, and the SQL Server and PostgreSQL stores pass the same contract suite (`CommandStoreContract` in `Scry.Server.Commands.Tests`). A store hands every time back exactly as it was given, to the microsecond. Each call that changes entries gives them a version greater than any before, and the entries one call changes may share it. A page of `ChangesSince` that would stop among entries sharing a version runs on to the last of them.

## What is kept

- **Every command a dispatcher carries**, once the mailbox is on and the caller has a name. These are the commands that are answered `Pending`.
- **A command handled in its request, only where the host opts it in** with `Keep<TCommand>()` or `KeepAll()`. Such a command is answered with its outcome, so keeping it serves one case: the connection ended after the command was handled, and the answer was lost on the way back. It costs two writes to the store for each command.
- **Not a command the host leaves out** with `Skip<TCommand>()`, whichever of the two it is. That is for a command sent in such numbers that it would crowd a caller's other outcomes out past `MaxPerCaller`, one nobody waits on, or one whose payload or result should not sit in the store for as long as `Retention`. Naming one command in both `Keep` and `Skip` refuses to start.

A command left out is as every command is on a host with no mailbox: its outcome is held by the node that accepted it and nowhere else. So the worker's report of it has to reach that node, a restart loses it, and only the client that sent it is told. A host that leaves any carried command out still needs each bus page's routing for those.

A kept command is written to the store before it is handed to the bus. If the store cannot be written to, the command is refused with a `500` and nothing is dispatched, so no command finishes without somewhere for its outcome to go.

An entry holds names and bytes, never types: the command's name, its target and key, when it was accepted, and the receipt. So an outcome outlives a deployment that renames or removes its command.

An entry is told to a caller's clients once either of these holds:

- The server answered `Pending` for it. It is listed at once, and listed again with its outcome when it ends.
- It finished without having been answered `Pending`, and nobody acknowledged it within `Grace`. The wait keeps a command that finished at once out of the sender's other tabs.

The server gives up on an entry in three ways:

| Entry | Forgotten |
| --- | --- |
| Acknowledged | `CommandRetention` after it was acknowledged, so its sender can still ask for it by id until then. |
| Finished, and never acknowledged | `Retention` after it finished, or sooner where the caller has more than `MaxPerCaller` of them. |
| Still pending | Twelve times `CommandRetention` after it was accepted, it is failed with `No completion was received.`, which is told as any other outcome is. |

## What changes on the server

- **Any node finishes a command.** `ScryProcessor.CompleteCommandAsync` and `FailCommandAsync` finish a command in the store first, so a worker's report no longer has to reach the node that accepted the command. The bus packages call them. Where two reports race, one wins and the other changes nothing.
- **Any node answers for a command.** Asking again by id, `GET {pattern}/command/{id}`, is answered from the store where the node holds nothing in memory: after a restart, or on a node that never saw the command. Only the caller that sent it is answered, as before.
- **A second command with an id is refused by every node**, not only by the one that still remembers the first.
- **The second [audit](observability.md) entry is written by the node that finishes the command**, where the command had been answered `Pending`.
- **The capabilities read says so**: `mailbox` is `true` for a caller the server keeps a mailbox for.

## Following the mailbox from a client

A client follows the mailbox with one call:

<!-- snippet: consoleMailbox -->
<a id='snippet-consoleMailbox'></a>
```cs
static async Task<int> WatchMailbox(string server, HttpClient http)
{
    using var leaving = new CancelSource();
    Console.CancelKeyPress += (_, pressed) =>
    {
        pressed.Cancel = true;
        leaving.Cancel();
    };

    await using var client = ScryClient.ForHttp(http, "/api/query");
    client.CommandActivity += _ => Console.WriteLine($"{DateTime.Now:T} {_.Command} {_.Id:D}: {_.Kind} {_.Receipt?.Error}");

    try
    {
        await client.FollowMailboxAsync(leaving.Token);
    }
    catch (Exception exception)
        when (exception is NotSupportedException or ScryPermissionException)
    {
        // Not leaving's token: a Ctrl+C now would cancel the writes and throw out of the sample,
        // and why it cannot follow the mailbox is owed all the same.
        await Console.Error.WriteLineAsync($"{server} keeps this caller no mailbox: {exception.Message}".AsMemory(), Cancel.None);
        await Console.Error.WriteLineAsync(
            "Sample.WebServer and Sample.NServiceBusServer keep one, for a caller named with --as.".AsMemory(),
            Cancel.None);
        return 1;
    }

    Console.WriteLine("Following the mailbox. Ctrl+C to stop.");
    try
    {
        await Task.Delay(Timeout.Infinite, leaving.Token);
    }
    catch (OperationCanceledException)
    {
        // Ctrl+C.
    }

    return 0;
}
```
<sup><a href='/samples/Sample.ConsoleClient/Program.cs#L165-L206' title='Snippet source file'>snippet source</a> | <a href='#snippet-consoleMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`FollowMailboxAsync()` opens one connection, kept open and opened again under `Reconnect` until the client is disposed, and completes once the mailbox has been read for the first time. It throws `NotSupportedException` where the server keeps no mailbox, and `ScryPermissionException` where the caller has no name.

What the mailbox lists is in `PendingWork`, beside the commands this client sent:

- A command sent from **somewhere else** is listed with `SentElsewhere` set: another tab, another machine, or this page before it was reloaded. Its `Completion` completes when the mailbox says how it ended, and `CommandActivity` is raised for it.
- A command **this client sent** is not listed twice. Its own follower has it.
- A command that leaves the mailbox before this client heard how it ended, because another client acknowledged it, leaves the list, and its `Completion` ends `Unknown` with `Its outcome was read by another of this caller's clients.`

A Blazor app turns it on with the panel's `Mailbox` parameter. The panel then follows the mailbox of the client `AddScryClient` registered, and marks what was sent elsewhere. The sample sets it only for a visitor who has signed in, as [Pending work](commands.md#pending-work) shows. A visitor who has not signed in has no mailbox: the server refuses the request, and the panel would list only that client's own commands anyway.

**Delivered means it reached a client.** A client acknowledges, by itself, every outcome it surfaced: one the mailbox told it, and one of its own, whether the server's first answer was the outcome or the client followed the command from `Pending` to its end. For a command that finished without being answered `Pending`, the server waits `Grace` for that acknowledgement before it tells the caller's other clients. Set `ScryClient.AcknowledgeOutcomes` to `false` to decide that in the application instead, and call `AcknowledgeAsync(ids)` once a person has seen the outcome. Until somebody acknowledges it, an outcome is told again to every client of the caller that connects.

Two more things change in a client that knows its server keeps a mailbox:

- A command whose connection ended before the server's first answer is asked for once by its id, since a command the server accepted is in the store. Found, it is followed as any pending command is. Not found, the send throws as it does without a mailbox.
- A client sends acknowledgements only once the server has said it keeps a mailbox, through its capabilities or by answering for one. A server with none is never sent one.

The TypeScript client has the same: [`followMailbox`](typescript.md#the-command-mailbox), `acknowledge`, and `sentElsewhere` on a pending command.

## The mailbox on the wire

| Request | Answers |
| --- | --- |
| `GET {pattern}/command/mailbox` | `200 text/event-stream`, in a live query's framing. Each `result` event is a `CommandMailbox`: the first lists everything the mailbox holds and is marked `whole`, and each one after lists what changed. `403` for a caller with no name, `429 CommandLimit` for one reader too many. |
| `POST {pattern}/command/mailbox/ack` | `204`. The body is a `CommandAcknowledgement`, the ids of at most 1,000 commands. An id that is not the caller's, or has not finished, changes nothing. |

An entry carries the command's id and name, when it was accepted, its target and key for a targeted command, the payload its caller sent, and its `CommandReceipt`. A client that did not send the command uses the payload to [label](commands.md#labelling-a-command) it. An entry that has left the mailbox is sent once more with `acknowledged` set and no receipt. Every connection begins with the whole mailbox, so there is no `Last-Event-ID` to send. [Wire format](wire-format.md#the-command-mailbox) has the shapes.

Over a SignalR hub the same two are the `Mailbox` stream and the `Acknowledge` method, which `ScrySignalRClient` uses. Over [MCP](mcp.md), a server with `ScryMcpAccess.ReadWrite` and a mailbox adds the `command_mailbox` and `acknowledge_commands` tools. A host's own transport calls `ScryProcessor.Mailbox`, `ReadMailbox` and `AcknowledgeCommands`, and gives the `ScryClient` constructor a `mailboxTransport` and an `acknowledgeTransport`.

Where the [disclosure audit](disclosure-audit.md) is on, each receipt a mailbox sends is recorded before it is sent, as a receipt sent any other way is. An entry's payload is what the caller sent, not data the server read, so it is not recorded.

## What the mailbox does not do

- **It does not deliver exactly once.** An outcome is told to every client that connects until one acknowledges it, and two clients connected at once are both told. A client tells each command apart by its id.
- **It does not make the audit's second entry certain.** A node that stops between finishing a command in the store and writing the entry leaves the command finished and the entry unwritten.
- **It does not join the handler's transaction.** A command handled in its request and kept is finished in the store after its transaction commits. Where the store cannot be written to then, the sender is told the outcome all the same and the node offers it to the store again, each minute, until it is taken. A node that stops before the store has it leaves the command pending there, until it is failed with `No completion was received.`: its sender was told that it completed and its changes are kept, and the caller's other clients are told that it failed.
- **It does not make the limits cluster-wide.** `MaxPendingCommands` and `MaxPendingCommandsPerCaller` are counted by each node, as before.
- **It does not announce what it forgot.** A connected client hears that an outcome expired only when it next connects, and the whole mailbox no longer lists it.
- On SQL Server, a node reads what other nodes changed only up to the oldest transaction still open in the database. A long transaction of the host's in the same database delays what other nodes hear, and loses nothing.
