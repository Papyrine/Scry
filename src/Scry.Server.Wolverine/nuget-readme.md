# Scry.Server.Wolverine

Dispatches [Scry](https://github.com/Papyrine/Scry) [commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md) through [Wolverine](https://wolverinefx.net/). A command from a client is sent to its handler, and the outcome comes back to the client when the handler finishes.

On the Scry server:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseWolverineCommands(_ => _.For<RepriceOrder>());
    });
builder.Host.UseWolverine(
    _ =>
    {
        _.AddScryCommandCompletions();
        _.PublishMessage<RepriceOrder>().ToRabbitQueue("worker");
    });
```

On the worker:

```cs
builder.Host.UseWolverine(
    _ =>
    {
        _.UseScryCommands();
        _.Policies.OnAnyException()
            .RetryTimes(3)
            .Then.MoveToErrorQueue()
            .AndScryFailure();
    });
```

The server validates, authorizes and binds the command as it would for an in-process handler, then sends it with the command's id and caller as headers, using the application's own routing. The handler is an ordinary Wolverine handler. Once it has returned, middleware replies to the node that sent the command. When a message ends up in the error queue, `AndScryFailure` reports the command as failed; add it to the error policy that moves the message there. A handler of a command that has a result returns it with `context.SetScryResult(result)`. Wolverine cascades a handler's return value as messages, so the result is sent separately from it.

It claims no command until told to, since a Wolverine message can be any class. Every command it does not claim stays with its in-process handler.

This package has no change backplane. A handler's writes reach live queries in one of three ways: the notification the server raises when a targeted command completes, a change probe, or the poll.

Docs: [Commands over Wolverine](https://github.com/Papyrine/Scry/blob/main/docs/commands-wolverine.md) · [Commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md)
