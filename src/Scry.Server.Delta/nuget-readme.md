# Scry.Server.Delta

Conditional requests for [Scry](https://github.com/Papyrine/Scry), backed by [Delta](https://github.com/SimonCropp/Delta).

A query [sent as a URL](https://github.com/Papyrine/Scry/blob/main/docs/wire-format.md#the-url-form) can get a `304 Not Modified` response when nothing has changed since the caller last sent it. The hard part is proving that nothing has changed. Delta supplies the proof with one cheap read of the database's own change marker, instead of running the query again.

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.UseDeltaFreshness<SampleContext>();
    });
```

That is all the wiring needed. Everything else (the `ETag`, the `If-None-Match` comparison, the `304`, the cache directives) is part of `Scry.Server`, and works with any freshness source set through `ScryOptions.QueryFreshness`. This package supplies the freshness source most apps want.

`UseDeltaFreshness` reads the marker through Delta's `GetLastTimeStamp`: the transaction log's end position on SQL Server, `pg_last_committed_xact` on PostgreSQL. The marker moves for a write to anything at all, so the trade pays in a read-heavy app and does not where the data changes on every request. Under SQL Server's delayed durability the marker trails a commit; [The sharp edges](https://github.com/Papyrine/Scry/blob/main/docs/caching.md#the-sharp-edges) says what that means and what a client does about it.

A server whose responses can differ by caller (a row or attachment policy, a masked member, a capability a policy decides, and the other cases [When `CacheScope` is required](https://github.com/Papyrine/Scry/blob/main/docs/caching.md#when-cachescope-is-required) lists) must also set `ScryOptions.CacheScope` to say who a cached response belongs to. Otherwise `MapScry` refuses to start.


## Live queries

The same marker tells a [live query](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md) that something was written, whoever wrote it:

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxSubscriptions = 1000;
        _.UseDeltaChanges<SampleContext>();
    });
```

The marker changes for a write from another node, another system, a bulk update or raw SQL alike. The database acts as the backplane, so a deployment of several nodes needs no other.

What the marker cannot say is what changed, so every live query runs again. A run that finds its answer unchanged sends nothing, so the cost is queries rather than traffic, paid only while a live query is open. Use it beside `ScryChangeInterceptor`, which reports this node's own writes at once and by entity; this catches everything the interceptor cannot see. The marker is asked every `ScryOptions.ChangeProbeInterval`, which is how far behind a write it can be.

Docs: [Caching and 304 Not Modified](https://github.com/Papyrine/Scry/blob/main/docs/caching.md), [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md)
