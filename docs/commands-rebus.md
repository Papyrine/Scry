# Commands over Rebus

`Scry.Server.Rebus` sends a [command](commands.md) to the handler that handles it, and completes the command when the handler's worker replies. The package carries commands only. It does not carry changes between servers.

A bus changes where a command is handled, not how it is checked. The server that receives the command binds it and runs [every check](command-policies.md#the-order-of-the-checks) first: the read-only switch, the caller-wide policy, the target, the [payload policy](command-policies.md#deciding-from-the-payload) and the [validators](command-policies.md#saying-what-was-wrong). Only a command that passes them all is accepted and handed to the bus, so a handler on a worker never sees a command its caller was not allowed to send. The worker receives the caller's name in a header but not the rest of the caller's identity, so a permission that depends on the payload belongs in a payload policy on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The server sends the command with two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller). The worker handles it, and the bus package on the worker reports how it ended. The client sees the same outcome as it would for an in-process handler. It usually arrives after the sync window (`ScryOptions.CommandSyncWindow`, how long the server waits for an outcome before it answers `Pending`) has passed, so the client receives it on the stream of receipts (`CommandReceipt`, the server's reports on the command) described in [A command that takes longer](commands.md#a-command-that-takes-longer).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that no dispatcher claims stays with its in-process handler. A command that two dispatchers claim stops the server from starting.
- A handler of a command with a result returns it with `SetScryResult(result)`. When the [disclosure audit](disclosure-audit.md) is on, `SetScryResult(result, rows)` also names the rows the result was made from, and the receipt carrying the result is recorded as carrying them.
- A handler on a worker cannot report errors to the sender the way an in-process handler can. A handler that throws is retried as far as the bus is set to retry, and a command whose message runs out of retries fails with the fixed message `Command execution failed.`
- A bus delivers a message at least once, so a worker can be handed a command it has already handled. A handler whose work must not be done twice sees to that itself: see [Idempotent handlers](commands.md#idempotent-handlers).
- Nothing orders commands carried over a bus.
- Only the node that accepted a command holds its outcome, so the report of how the command ended has to reach that node. How it gets there differs by bus, and each bus's page says how. A host that keeps [the command mailbox](command-mailbox.md) in a store its nodes share has no such need for a command the mailbox keeps: any node finishes it, and the caller is told how it ended wherever they next connect. That is a command from a caller with a name that the host has not left out with `Skip<TCommand>()`. Any other is never kept, so its report still has to reach the node that accepted it, and a node it reaches instead drops it. The same holds while a deployment is turning the mailbox on: a node still running without it drops the report of any command it did not accept. So change how reports are routed only once every node keeps the mailbox, and only where every carried command is kept.
- A worker's writes reach live queries when the server reports a targeted command's target as changed on completion, through a change probe, or through the poll. A worker on NServiceBus can also publish its changes, as described in [Changes from the worker](commands-nservicebus.md#changes-from-the-worker). The outcome and the live query's next answer can arrive in either order: see [Seeing what a command wrote](commands.md#seeing-what-a-command-wrote).<!-- endInclude -->


## On the server

`UseRebusCommands` claims the commands the server sends, and `RebusCommandCompletedHandler` receives the replies:

<!-- snippet: rebusServer -->
<a id='snippet-rebusServer'></a>
```cs
builder.Services.AddScry<BusContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseRebusCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
    });
builder.Services.AddRebusHandler<RebusCommandCompletedHandler>();

// The application's own transport goes here, such as UseRabbitMq. Each node has an input
// queue of its own, since that is where the replies come back to.
builder.Services.AddRebus(
    configure => configure
        .Transport(_ => _.UseInMemoryTransport(network, "web-node-1"))
        .Routing(
            _ => _.TypeBased()
                .Map<ShipParcel>("worker")
                .Map<WeighParcel>("worker")));
```
<sup><a href='/src/Scry.Server.Bus.Tests/RebusExamples.cs#L13-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-rebusServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server claims no command until `For<T>()` or `ForAll()` names it, because any class can be a Rebus message. The server sends each claimed command with its id and caller as headers, through the bus's own routing. The reply comes back to the input queue the command was sent from, so each node needs an input queue of its own.

The examples on this page use the in-memory transport to keep them short. A server and a worker in separate processes need a broker such as RabbitMQ, configured where the examples call `UseInMemoryTransport`.


## On the worker

`EnableScryCompletion` makes the worker reply to each command a Scry server sent:

<!-- snippet: rebusWorker -->
<a id='snippet-rebusWorker'></a>
```cs
builder.Services.AddRebusHandler<ShipParcelHandler>();
builder.Services.AddRebusHandler<WeighParcelHandler>();

// The application's own transport goes here, such as UseRabbitMq.
builder.Services.AddRebus(
    configure => configure
        .Transport(_ => _.UseInMemoryTransport(network, "worker"))
        .Options(_ => _.EnableScryCompletion()));
```
<sup><a href='/src/Scry.Server.Bus.Tests/RebusExamples.cs#L36-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-rebusWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The handler

The handler is an ordinary `IHandleMessages<T>`. A handler of a command with a result returns the result through `MessageContext.Current`:

<!-- snippet: rebusResult -->
<a id='snippet-rebusResult'></a>
```cs
public sealed class WeighParcelHandler :
    IHandleMessages<WeighParcel>
{
    public Task Handle(WeighParcel message)
    {
        MessageContext.Current.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
        return Task.CompletedTask;
    }
}
```
<sup><a href='/src/Scry.Server.Bus.Tests/RebusCommandTests.cs#L379-L394' title='Snippet source file'>snippet source</a> | <a href='#snippet-rebusResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The worker replies once the handlers have returned, inside the message's own transaction. So the reply is sent only if the handler's work was kept, and only once for a message that was retried. When a message exhausts its delivery attempts and moves to the error queue, the worker reports its command as failed. It does the same when a handler sends the message there itself with `bus.Advanced.TransportMessage.Deadletter`.


## A message that is put off until later

A handler can put its message off with `bus.Advanced.TransportMessage.Defer`. The attempt that does so replies nothing. The command stays pending until a later attempt finishes, and that attempt reports how it ended. A result set with `SetScryResult` belongs to the attempt that set it, so a result set before the message was put off is not sent.

`bus.Defer` and `bus.DeferLocal` send a new message, which carries nothing that says it is the command. So a handler that defers its message that way completes the command when it returns, before the deferred work is done. To keep it the same command, pass the headers of the message being handled: `bus.DeferLocal(delay, message, MessageContext.Current.Headers)`.

A command can be put off as often as its handler likes, but the server that accepted it waits no longer than twelve times `CommandRetention` from when it was sent (an hour by default).
