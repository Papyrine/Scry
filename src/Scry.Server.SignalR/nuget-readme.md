# Scry.Server.SignalR

Serves [Scry](https://github.com/Papyrine/Scry) queries over a SignalR hub, alongside the HTTP endpoints or instead of them.

The reason to use it is [live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md). Over HTTP, each one is a request held open. HTTP/2 multiplexes those requests, but HTTP/1.1 limits them to six per origin. Over a hub, every live query a page has open shares one connection. A host that already routes everything through SignalR, or scales out through Azure SignalR Service, can serve Scry the same way.

```cs
builder.Services.AddSignalR();
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxSubscriptions = 1000;
    });

app.MapScryHub("/api/query-hub").RequireAuthorization();
```

Every rule a query is subject to still applies, because the same `ScryProcessor` handles it: validation, the allow-list, row policies, auditing, and the limits on how many live queries may be open. `MapScryHub` runs the same startup checks as `MapScry`.

Requests and answers cross the hub as strings holding the same JSON the HTTP endpoints use, so Scry's own reader parses them, never the hub's serializer. The client side is `Scry.Client.SignalR`.

Docs: [Live queries](https://github.com/Papyrine/Scry/blob/main/docs/live-queries.md)
