# Scry.Client.SignalR

A [Scry](https://github.com/Papyrine/Scry) client that sends queries over a SignalR hub connection rather than HTTP.

The reason to use it is [live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md). Over a hub, every live query a page has open shares one connection. Over HTTP, each one is a separate request held open.

```cs
var connection = new HubConnectionBuilder()
    .WithUrl("https://example.com/api/query-hub")
    .WithAutomaticReconnect()
    .Build();
await connection.StartAsync();

var query = new ScryQuery(ScrySignalRClient.Create(connection));
```

Code written against a `ScryClient` works unchanged: the terminals, streaming, batching, live queries and commands. A failure throws the same exception as it would over HTTP, so code that catches a rejection or a denial still catches it.

The caller builds, starts and disposes the connection. Per-query headers are an HTTP feature, so a query that carries them is refused, as it is over any custom transport. A hub client cannot open attachments: an attachment handle it returns throws `NotSupportedException` when opened, so a query whose attachments are to be opened goes through a client from `ScryClient.ForHttp`.

The server side is `MapScryHub`, from `Scry.Server.SignalR`.

Docs: [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md)
