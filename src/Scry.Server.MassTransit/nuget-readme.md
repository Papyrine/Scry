# Scry.Server.MassTransit

Dispatches [Scry](https://github.com/Papyrine/Scry) [commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md) through [MassTransit](https://masstransit.io/). A command from a client is published to the consumer that handles it, and the outcome comes back to the client when the consumer finishes.

On the Scry server:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UseMassTransitCommands(_ => _.For<RepriceOrder>());
    });
builder.Services.AddMassTransit(
    _ =>
    {
        _.AddScryCommandCompletions();
        _.UsingRabbitMq((context, bus) => bus.ConfigureEndpoints(context));
    });
```

On the worker:

```cs
builder.Services.AddMassTransit(
    _ =>
    {
        _.AddConsumer<RepriceOrderConsumer>();
        _.UsingRabbitMq(
            (context, bus) =>
            {
                bus.UseScryCommands(context);
                bus.UseMessageRetry(_ => _.Immediate(3));
                bus.ConfigureEndpoints(context);
            });
    });
```

The server validates, authorizes and binds the command as it would for an in-process handler, then publishes it with the command's id and caller as headers. The consumer is an ordinary `IConsumer<T>`. When it finishes, the worker publishes the outcome. On success the outcome is published through the consume context, so with an outbox it is sent only if the consumer's work was kept. A failure is reported by the fault MassTransit publishes once it gives up on the message: after `UseMessageRetry` and any redelivery, or immediately if there are none. So a retry that recovers from a failed attempt still completes the command. The server's `AddScryCommandCompletions` consumes those faults. If a worker turns fault publishing off, a failed command stays pending until twelve times the server's `CommandRetention` has passed (an hour by default), and then fails. A consumer of a command that has a result returns it with `context.SetScryResult(result)`.

It claims no command until told to, since a MassTransit message can be any class. Every command it does not claim stays with its in-process handler. Each node consumes completions on a temporary endpoint of its own, so the node that dispatched a command learns how it ended.

This package has no change backplane. A consumer's writes reach live queries in one of three ways: the notification the server raises when a targeted command completes, a change probe, or the poll.

Docs: [Commands over MassTransit](https://github.com/Papyrine/Scry/blob/main/docs/commands-masstransit.md) · [Commands](https://github.com/Papyrine/Scry/blob/main/docs/commands.md)
