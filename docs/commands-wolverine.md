# Commands over Wolverine

`Scry.Server.Wolverine` sends a [command](commands.md) to the handler that handles it, and completes the command when the handler finishes. The package carries commands only. It does not carry changes between servers.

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

The worker's report of how a command ended is a `WolverineCommandCompleted` message. Where the transport says who sent the command (the envelope carries a reply address), the worker sends the report back to that node. Where it does not, the worker publishes the report, and the application routes `WolverineCommandCompleted` to its servers. This holds for a failed command's report as well as a completed one's. A report that reaches a node that did not send the command changes nothing there.

The examples on this page use local queues to keep them short. A worker in another process needs a transport such as RabbitMQ, and the server routes the commands to it where the example calls `ToLocalQueue`.


## On the worker

`UseScryCommands` adds middleware that responds to each command a Scry server sent, once its handler has returned or something has [stopped it first](#a-message-that-stops-before-its-handler). `AndScryFailure` goes on the error policy that moves a message to the error queue, and reports the message's command as failed:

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

Wolverine counts every attempt at a message, so a message can have more attempts than the policy describes: one that another policy retried, for example, or one that was [put off until later](#a-message-that-is-put-off-until-later). Wolverine moves such a message to the error queue when it next fails, and `AndScryFailure` reports that too. A policy that already says what to do on every attempt, such as `ScheduleRetryIndefinitely`, is left as it is.


### A message that stops before its handler

Wolverine can end a message without an exception and without its handler having finished:

- a `Before` method returns `HandlerContinuation.Stop`
- a `Validate` method returns messages
- an `OnException` method swallows what the handler threw

No error policy sees any of these, so `UseScryCommands` reports them itself: the command fails with the fixed message `Command execution failed.` It makes no difference whether the middleware that stops the message is added before or after `UseScryCommands`. Where there is nothing left to do and the command should complete, such as one a worker has already handled, return `HandlerContinuation.Continue` and let the handler return without doing anything.

Two stops are not reported as failures. One is a message that middleware [put off until later](#a-message-that-is-put-off-until-later) before it stopped it. The other is a message that Wolverine discards as a duplicate (`[Deduplicated]`), which reports nothing because the first delivery of it does.


### A message that is put off until later

A handler, or middleware before it, can put its message off with `ReScheduleCurrentAsync`. The attempt that does so reports nothing, whether it then returns or stops the message. The command stays pending until a later attempt finishes, and that attempt reports how it ended. A result set with `SetScryResult` belongs to the attempt that set it, so a result set before the message was put off is not sent.

A command can be put off as often as its handler likes, but the server that accepted it waits no longer than twelve times `CommandRetention` from when it was sent.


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
<sup><a href='/src/Scry.Server.Bus.Tests/WolverineCommandTests.cs#L457-L468' title='Snippet source file'>snippet source</a> | <a href='#snippet-wolverineResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Wolverine sends a handler's return value on as cascading messages, so the handler sets the result with `SetScryResult` instead of returning it.
