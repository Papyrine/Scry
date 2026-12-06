# Commands over Wolverine

`Scry.Server.Wolverine` sends a [command](commands.md) to the handler that handles it, and completes the command when the handler finishes. The package carries commands only. It does not carry changes between servers.

A bus changes where a command is handled, not how it is checked. The server that receives the command binds it and runs every check first: the read-only switch, the caller-wide policy, the target, the [payload policy](commands.md#deciding-from-the-payload) and the [validators](commands.md#saying-what-was-wrong). Only a command that passes them all is accepted and handed to the bus, so a handler on a worker never sees a command its caller was not allowed to send. The worker receives the caller's name in a header but not the rest of the caller's identity, so a permission that depends on the payload belongs in a payload policy on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The server sends the command with two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller). The worker handles it, and the bus package on the worker reports how it ended to the node that sent it. The client sees the same outcome as it would for an in-process handler. The outcome usually arrives after the sync window has passed, so the client receives it through the streamed receipt described in [A command that takes longer](commands.md#a-command-that-takes-longer).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that no dispatcher claims stays with its in-process handler. A command that two dispatchers claim stops the server from starting.
- A handler of a command with a result returns it with `SetScryResult(result)`. When the [disclosure audit](disclosure-audit.md) is on, `SetScryResult(result, rows)` also names the rows the result was made from, and the receipt carrying the result is recorded as carrying them.
- A handler on a worker cannot report errors to the sender the way an in-process handler can. A handler that throws is retried, and a command whose message runs out of retries fails with the fixed message `Command execution failed.`
- Nothing orders commands carried over a bus.
- The reply goes back to the node that sent the command, because only that node holds the command's outcome. So each node needs an address of its own on the bus.
- A worker's writes reach live queries when the server reports a targeted command's target as changed on completion, through a change probe, or through the poll. A worker on NServiceBus can also publish its changes, as described in [Writes made by another process](live-queries.md#writes-made-by-another-process). The outcome and the live query's next result can arrive in either order, so a screen takes its status from the outcome and its rows from the live query.<!-- endInclude -->


## On the server

`UseWolverineCommands` claims the commands the server sends, and `AddScryCommandCompletions` adds the handler that receives how each command ended:

<!-- snippet: wolverineServer -->
<a id='snippet-wolverineServer'></a>
```cs
builder.Services.AddScry<BusContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseWolverineCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
    });
builder.UseWolverine(
    _ =>
    {
        _.AddScryCommandCompletions();

        // The application's own routing to the worker goes here, such as ToRabbitQueue.
        _.PublishMessage<ShipParcel>().ToLocalQueue("worker");
        _.PublishMessage<WeighParcel>().ToLocalQueue("worker");
    });
```
<sup><a href='/src/Scry.Server.Bus.Tests/WolverineExamples.cs#L12-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-wolverineServer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server claims no command until `For<T>()` or `ForAll()` names it, because any class can be a Wolverine message. The server sends each claimed command with its id and caller as headers, through the application's own routing.

The examples on this page use local queues to keep them short. A worker in another process needs a transport such as RabbitMQ, and the server routes the commands to it where the example calls `ToLocalQueue`.


## On the worker

`UseScryCommands` adds middleware that responds to each command a Scry server sent, once its handler has returned. `AndScryFailure` goes on the error policy that moves a message to the error queue, and reports the message's command as failed:

<!-- snippet: wolverineWorker -->
<a id='snippet-wolverineWorker'></a>
```cs
builder.UseWolverine(
    _ =>
    {
        _.UseScryCommands();
        _.Policies.OnAnyException()
            .RetryTimes(3)
            .Then.MoveToErrorQueue()
            .AndScryFailure();
    });
```
<sup><a href='/src/Scry.Server.Bus.Tests/WolverineExamples.cs#L32-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-wolverineWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Without `AndScryFailure`, a command whose message moves to the error queue stays pending until twelve times `CommandRetention` has passed (an hour by default), and then fails with `No completion was received.`


## The handler

The handler is an ordinary Wolverine handler. A handler of a command with a result returns the result through the message context:

<!-- snippet: wolverineResult -->
<a id='snippet-wolverineResult'></a>
```cs
public static class WeighParcelWolverineHandler
{
    public static void Handle(WeighParcel message, IMessageContext context) =>
        context.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
}
```
<sup><a href='/src/Scry.Server.Bus.Tests/WolverineCommandTests.cs#L144-L155' title='Snippet source file'>snippet source</a> | <a href='#snippet-wolverineResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Wolverine sends a handler's return value on as cascading messages, so the handler sets the result with `SetScryResult` instead of returning it.
