# Commands over MassTransit

`Scry.Server.MassTransit` publishes a [command](commands.md) to the consumer that handles it, and completes the command when the consumer finishes. The package carries commands only. It does not carry changes between servers.

A bus changes where a command is handled, not how it is checked. The server that receives the command binds it and runs every check first: the read-only switch, the caller-wide policy, the target, the [payload policy](commands.md#deciding-from-the-payload) and the [validators](commands.md#saying-what-was-wrong). Only a command that passes them all is accepted and handed to the bus, so a handler on a worker never sees a command its caller was not allowed to send. The worker receives the caller's name in a header but not the rest of the caller's identity, so a permission that depends on the payload belongs in a payload policy on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The server sends the command with two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller). The worker handles it, and the bus package on the worker reports how it ended to the node that sent it. The client sees the same outcome as it would for an in-process handler. The outcome usually arrives after the sync window has passed, so the client receives it through the streamed receipt described in [A command that takes longer](commands.md#a-command-that-takes-longer).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that no dispatcher claims stays with its in-process handler. A command that two dispatchers claim stops the server from starting.
- A handler of a command with a result returns it with `SetScryResult(result)`. When the [disclosure audit](disclosure-audit.md) is on, `SetScryResult(result, rows)` also names the rows the result was made from, and the receipt carrying the result is recorded as carrying them.
- A handler on a worker cannot report errors to the sender the way an in-process handler can. A handler that throws is retried, and a command whose message runs out of retries fails with the fixed message `Command execution failed.`
- Nothing orders commands carried over a bus.
- The reply goes back to the node that sent the command, because only that node holds the command's outcome. So each node needs an address of its own on the bus.
- A worker's writes reach live queries when the server reports a targeted command's target as changed on completion, through a change probe, or through the poll. A worker on NServiceBus can also publish its changes, as described in [Writes made by another process](live-queries.md#writes-made-by-another-process). The outcome and the live query's next result can arrive in either order, so a screen takes its status from the outcome and its rows from the live query.<!-- endInclude -->


## On the server

`UseMassTransitCommands` claims the commands the server publishes, and `AddScryCommandCompletions` adds the consumers that receive how each command ended:

<!-- snippet: massTransitServer -->
<a id='snippet-massTransitServer'></a>
```cs
builder.Services.AddScry<BusContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseMassTransitCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
    });
builder.Services.AddMassTransit(
    _ =>
    {
        _.AddScryCommandCompletions();

        // The application's own transport goes here, such as UsingRabbitMq.
        _.UsingInMemory((context, bus) => bus.ConfigureEndpoints(context));
    });
```
<sup><a href='/src/Scry.Server.Bus.Tests/MassTransitExamples.cs#L11-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-massTransitServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server claims no command until `For<T>()` or `ForAll()` names it, because any class can be a MassTransit message. The server publishes each claimed command with its id and caller as headers.

Each node's completion consumers run on temporary endpoints of their own. So every node receives every completion, and the node that published a command finds out how it ended, with nothing to configure.

The examples on this page use the in-memory transport to keep them short. A server and a worker in separate processes need a broker such as RabbitMQ, configured where the examples call `UsingInMemory`.


## On the worker

`UseScryCommands` adds a filter to the worker's bus. The filter publishes the outcome of each command a Scry server sent, once its consumers are done:

<!-- snippet: massTransitWorker -->
<a id='snippet-massTransitWorker'></a>
```cs
builder.Services.AddMassTransit(
    _ =>
    {
        _.AddConsumer<ShipParcelConsumer>();
        _.AddConsumer<WeighParcelConsumer>();

        // The application's own transport goes here, such as UsingRabbitMq.
        _.UsingInMemory(
            (context, bus) =>
            {
                bus.UseScryCommands(context);
                bus.UseMessageRetry(_ => _.Immediate(3));
                bus.ConfigureEndpoints(context);
            });
    });
```
<sup><a href='/src/Scry.Server.Bus.Tests/MassTransitExamples.cs#L30-L46' title='Snippet source file'>snippet source</a> | <a href='#snippet-massTransitWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The consumer

The consumer is an ordinary `IConsumer<T>`. A consumer of a command with a result returns the result through the consume context:

<!-- snippet: massTransitResult -->
<a id='snippet-massTransitResult'></a>
```cs
public sealed class WeighParcelConsumer :
    IConsumer<WeighParcel>
{
    public Task Consume(ConsumeContext<WeighParcel> context)
    {
        context.SetScryResult(
            new Weighed
            {
                Grams = context.Message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [context.Message.Grams]));
        return Task.CompletedTask;
    }
}
```
<sup><a href='/src/Scry.Server.Bus.Tests/MassTransitCommandTests.cs#L219-L234' title='Snippet source file'>snippet source</a> | <a href='#snippet-massTransitResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On success, the worker publishes the outcome through the consume context, so with an outbox it is sent only if the consumer's work was kept. A failure is reported by the fault MassTransit publishes once it gives up on the message: after `UseMessageRetry` and any redelivery, or at once if neither is configured. So a retry that recovers from a failed attempt still completes the command, in whichever order `UseScryCommands` and `UseMessageRetry` are configured. The server's completion consumers receive the faults. If a worker turns off fault publishing, a failed command stays pending until twelve times `CommandRetention` has passed (an hour by default), and then fails with `No completion was received.`
