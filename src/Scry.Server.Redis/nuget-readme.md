# Scry.Server.Redis

A Redis backplane for [Scry](https://github.com/Papyrine/Scry) [live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md). A write on one server node makes the live queries open on the other nodes run again.

```cs
builder.Services.AddSingleton<IConnectionMultiplexer>(
    _ => ConnectionMultiplexer.Connect("localhost:6379"));
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxSubscriptions = 1000;
        _.UseRedisBackplane();
    });
```

A single server does not need this, since it sees its own writes. Nor does a deployment whose database can report when it was last written to (SQL Server and PostgreSQL, through `Scry.Server.Delta`'s `UseDeltaChanges`), because the database then acts as the backplane. This package is for several nodes over any other database. It also works alongside the other change sources: a backplane reports which entities changed, which a change marker cannot.

The message names entities, never rows. Anyone who can write to the channel can make live queries run again, at a cost the throttle limits, and nothing more: every answer still comes from running the query through its policies. Redis pub/sub delivers at most once. If a node misses a message, a live query at worst waits for its poll.

A process that writes but serves no queries, such as a worker, registers the same backplane with `AddScryChanges()` and `AddScryRedisBackplane()`.

Docs: [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md)
