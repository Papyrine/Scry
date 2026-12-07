# Scry.Server.NServiceBus

Everything [Scry](https://github.com/Papyrine/Scry) does over [NServiceBus](https://docs.particular.net/nservicebus/):

- **Changes**: when a message handler in another process saves data, the [live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md) that read it run again.
- **Commands**: a [command](https://github.com/Papyrine/Scry/blob/main/docs/commands.md) from a client is sent to a worker, and the outcome comes back to the client when the worker replies.

## Changes

A Scry server sees its own saves through `ScryChangeInterceptor`, but it cannot see a worker's. This package tells the server about them, naming the entities that changed rather than only reporting that something did.

On the worker endpoint:

```cs
builder.Services.AddScryNServiceBusBackplane();
builder.Services.AddDbContext<SampleContext>(
    (services, options) => options
        .UseSqlServer(connection)
        .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));

endpointConfiguration.UseScryChanges();
```

On the Scry server:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxSubscriptions = 1000;
        _.UseNServiceBusBackplane();
    });
```

For each incoming message, what its handlers saved is published once, after they finish, through that message's own context. So the event goes out with everything else the handler sent, and only if the handler's work was kept: with the outbox, after its transaction commits. This also holds for a save inside the outbox's own transaction, passed to the context with `UseTransaction`. The interceptor reports the save when it happens, the report waits with the message's other outgoing operations, and the outbox dispatches them together once the transaction has committed. A handler that throws publishes nothing, and a handler that is retried publishes once.

NServiceBus delivers an event to one instance of each logical endpoint, because instances compete for the endpoint's queue. So a worker's changes reach every Scry server only if each server is its own endpoint. Scaled-out web nodes that share an endpoint name can rely on the database's change marker (`Scry.Server.Delta`'s `UseDeltaChanges`) to spread changes between themselves, and use this package for the worker's writes. A send-only endpoint receives nothing, so a server that needs to hear changes cannot be send-only.

The event names entities, never rows. Anyone who can publish it can make live queries run again, and nothing more.

## Commands

On the Scry server, alongside the backplane:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseNServiceBusCommands(_ => _.For<RepriceOrder>());
    });
```

On the worker endpoint:

```cs
endpointConfiguration.UseScryCommands();
```

The server validates, authorizes and binds the command as it would for an in-process handler. It then sends the command through its `IMessageSession`, using the endpoint's own routing, with the command's id and caller as headers. The worker's handler is an ordinary `IHandleMessages<T>`. Once the handlers finish, the worker replies through the message's own context, so the reply is sent only if the handler's work was kept, and only once for a retried message. When a message exhausts recoverability and moves to the error queue, the command is reported as failed. A handler of a command that has a result returns it with `context.SetScryResult(result)`.

By default the server claims every command that implements the NServiceBus `ICommand` marker interface, plus those named with `For<T>()` (or all of them with `ForAll()`). Every other command stays with its in-process handler. The reply has to reach the node that sent the command, so each node needs its own endpoint, as for the backplane, or `MakeInstanceUniquelyAddressable`, in which case the server asks for the reply on the node's own queue.

Docs: [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md) · [Commands over NServiceBus](https://github.com/Papyrine/Scry/blob/main/docs/commands-nservicebus.md)
