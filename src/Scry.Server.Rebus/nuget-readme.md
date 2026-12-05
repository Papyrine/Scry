# Scry.Server.Rebus

Dispatches [Scry](https://github.com/Papyrine/Scry) [commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md) through [Rebus](https://github.com/rebus-org/Rebus). A command from a client is sent to its handler, and the outcome comes back to the client when the handler replies.

On the Scry server:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseRebusCommands(_ => _.For<RepriceOrder>());
    });
builder.Services.AddRebusHandler<RebusCommandCompletedHandler>();
builder.Services.AddRebus(
    configure => configure
        .Transport(_ => _.UseRabbitMq(connection, "web-node-1"))
        .Routing(_ => _.TypeBased().Map<RepriceOrder>("worker")));
```

On the worker:

```cs
builder.Services.AddRebusHandler<RepriceOrderHandler>();
builder.Services.AddRebus(
    configure => configure
        .Transport(_ => _.UseRabbitMq(connection, "worker"))
        .Options(_ => _.EnableScryCompletion()));
```

The server validates, authorizes and binds the command as it would for an in-process handler, then sends it with the command's id and caller as headers, using the bus's own routing. The handler is an ordinary `IHandleMessages<T>`. Once the handlers have returned, the worker replies inside the message's own transaction, so the reply is sent only if the handler's work was kept, and only once for a message that was retried. When a message exhausts its delivery attempts and moves to the error queue, the command is reported as failed. A handler of a command that has a result returns it with `MessageContext.Current.SetScryResult(result)`.

It claims no command until told to, since a Rebus message can be any class. Every command it does not claim stays with its in-process handler. The reply comes back to the input queue the command was sent from, so each node needs its own input queue.

This package has no change backplane. A handler's writes reach live queries in one of three ways: the notification the server raises when a targeted command completes, a change probe, or the poll.

Docs: [Commands over Rebus](https://github.com/Papyrine/Scry/blob/main/docs/commands-rebus.md) · [Commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md)
