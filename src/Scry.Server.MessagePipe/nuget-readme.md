# Scry.Server.MessagePipe

A [MessagePipe](https://github.com/Cysharp/MessagePipe) backplane for [Scry](https://github.com/Papyrine/Scry) [live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md). A write on one server node makes the live queries open on the other nodes run again.

```cs
builder.Services
    .AddMessagePipe()
    .AddRedis(ConnectionMultiplexer.Connect("localhost:6379"));
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxSubscriptions = 1000;
        _.UseMessagePipeBackplane();
    });
```

The host registers MessagePipe and a distributed transport for it as usual, and the backplane publishes and subscribes through that transport, whether it is Redis, NATS or an interprocess pipe. So one adapter covers every transport MessagePipe supports. A host that already runs MessagePipe gets a backplane with nothing new to operate.

A single server does not need this, and neither does a deployment whose database can report when it was last written to. For that, see `Scry.Server.Delta`'s `UseDeltaChanges`.

The message is a string naming entities, never rows, so MessagePipe's serializer never handles Scry's types. Anyone who can publish under the topic can make live queries run again, and nothing more.

Docs: [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md)
