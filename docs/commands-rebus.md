# Commands over Rebus

`Scry.Server.Rebus` sends a [command](commands.md) to the handler that handles it, and completes the command when the handler's worker replies. The package carries commands only. It does not carry changes between servers.

The server runs [every check](command-policies.md#the-order-of-the-checks) before it hands a command to the bus, so a worker never sees one that its caller was not allowed to send. The worker is told the caller's name and nothing else about them, so a permission that depends on the payload belongs in a [payload policy](command-policies.md#deciding-from-the-payload) on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The client sees the same outcome as it would from an in-process handler, usually after being told `Pending` first ([A command that takes longer](commands.md#a-command-that-takes-longer)). The message carries two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that nothing claims goes to its in-process handler.
- A handler returns a result with `SetScryResult(result)`. With the [disclosure audit](disclosure-audit.md) on, `SetScryResult(result, rows)` also names the rows the result was made from.
- A handler on a worker cannot send errors back. One that throws is retried as the bus is set to, and when the retries run out the command fails with `Command execution failed.`
- A bus may deliver a command twice, and commands in any order. See [Idempotent handlers](commands.md#idempotent-handlers).
- The report of how a command ended has to reach the node that accepted it, and each bus's page says how it does. With a [command mailbox](command-mailbox.md) in a store the nodes share, any node can finish a command the mailbox keeps. Before relying on that, have every node keep the mailbox, and have it keep every carried command.
- A worker's writes reach live queries when a targeted command completes, or through a change probe or the poll. A worker on NServiceBus can also [publish its changes](commands-nservicebus.md#changes-from-the-worker).<!-- endInclude -->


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
