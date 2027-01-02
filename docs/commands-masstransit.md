# Commands over MassTransit

`Scry.Server.MassTransit` publishes a [command](commands.md) to the consumer that handles it, and completes the command when the consumer finishes. The package carries commands only. It does not carry changes between servers.

The server runs [every check](command-policies.md#the-order-of-the-checks) before it hands a command to the bus, so a worker never sees one that its caller was not allowed to send. The worker is told the caller's name and nothing else about them, so a permission that depends on the payload belongs in a [payload policy](command-policies.md#deciding-from-the-payload) on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The client sees the same outcome as it would from an in-process handler, usually after being told `Pending` first ([A command that takes longer](commands.md#a-command-that-takes-longer)). The message carries two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that nothing claims goes to its in-process handler.
- A handler returns a result with `SetScryResult(result)`. With the [disclosure audit](disclosure-audit.md) on, `SetScryResult(result, rows)` also names the rows the result was made from.
- A handler on a worker cannot send errors back. One that throws is retried as the bus is set to, and when the retries run out the command fails with `Command execution failed.`
- A bus may deliver a command twice, and commands in any order. See [Idempotent handlers](commands.md#idempotent-handlers).
- The report of how a command ended has to reach the node that accepted it, and each bus's page says how it does. With a [command mailbox](command-mailbox.md) in a store the nodes share, any node can finish a command the mailbox keeps. Before relying on that, have every node keep the mailbox, and have it keep every carried command.
- A worker's writes reach live queries when a targeted command completes, or through a change probe or the poll. A worker on NServiceBus can also [publish its changes](commands-nservicebus.md#changes-from-the-worker).<!-- endInclude -->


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

MassTransit copies the headers of a message onto everything its consumer publishes, so a follow-up event, or the `Fault<T>` of a command that failed, also carries `ScryCommandHeaders.CommandId`. The filter does not take one of those for the command. It reports only the message the server published, which has the command's id as its message id, and a redelivery of it, including one set to replace the message id (`ReplaceMessageId`).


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
<sup><a href='/src/Scry.Server.Bus.Tests/MassTransitCommandTests.cs#L954-L969' title='Snippet source file'>snippet source</a> | <a href='#snippet-massTransitResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On success, the worker publishes the outcome through the consume context, so with an outbox it is sent only if the consumer's work was kept. A failure is reported by the fault MassTransit publishes once it gives up on the message: after `UseMessageRetry` and any redelivery, or at once if neither is configured. So a retry that recovers from a failed attempt still completes the command, in whichever order `UseScryCommands` and `UseMessageRetry` are configured. `UseScryCommands` writes the command's id on that fault, so it names the command even if a redelivery replaced the message id. The server's completion consumers receive the faults, and ignore the fault of anything else the consumer published. MassTransit also fails a message when something its consumer sent or published could not be sent, even if the consumer caught the exception or a retry then succeeded. So such a command is reported as failed too. With an outbox inside the retry, a retry that succeeds recovers from it. If a worker turns off fault publishing, a failed command stays pending until twelve times `CommandRetention` has passed (an hour by default), and then fails with `No completion was received.`


## A message that is put off until later

MassTransit can hand a message back to be consumed again later, without the attempt at it having failed:

- a consumer calls `context.Redeliver`
- `UseDelayedRedelivery` or `UseScheduledRedelivery` on the consumer itself catches what the consumer threw
- a saga's `OnMissingInstance` asks for the message again until there is an instance to take it

The attempt that does so reports nothing. The command stays pending until a later attempt finishes, and that attempt reports how it ended. It makes no difference whether the redelivery goes through the transport or the message scheduler, or whether an outbox is configured. A result set with `SetScryResult` belongs to the attempt that set it, so a result set before the message was put off is not sent.

MassTransit's transactional outbox needs one setting for this: `ReplaceMessageId`, on the `UseDelayedRedelivery` that `context.Redeliver` goes through. Without it the message comes back with an id the outbox has already recorded as consumed, and MassTransit drops it without running the consumer.

A consumer that sends or schedules the same message itself, with `context.ScheduleSend` for example, sends a new message with an id of its own. That message is not the command, so the command completes when the consumer returns.

A command can be put off as often as its consumer likes, but the server that accepted it waits no longer than twelve times `CommandRetention` from when it was sent.
