# Scry.Server.Disclosure.Explorer

An opt-in browser explorer for the [Scry](https://github.com/Papyrine/Scry) [disclosure audit](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md), for anyone who has to find out who saw what.

```cs
app.MapScryDisclosureExplorer();
```

It answers the three questions the record exists for: who received a row, what a caller received in a range of time, and whether a caller ever received a member. Opening an event shows the request that was answered, the members it read, the rows it returned, and the payload rebuilt from the store.

Reading the record is itself recorded. Each question is written to the record before it is answered, through the same sink as the answers. A reviewer who is shown an event is from then on listed among those who received its rows.

The explorer shows the most sensitive data the host has, so access to each part of it stays closed until the host opens it:

- `EnableGuard` controls access to the whole explorer. It is Development-only by default, and a closed explorer returns `404`.
- `EnableExport` controls downloading a result as a file. It is Development-only by default.
- `EnableErase` controls erasing a row's content. It is off by default, in every environment.
- `Reviewer` identifies who is reading. A request for which it returns no name is refused.

Calling `RequireAuthorization` on the result of `MapScryDisclosureExplorer` applies it to every route the explorer maps.

The host does not have to serve queries. An admin application, separate from the servers that answer queries, can register the record alone, with no model and no `AddScry`:

```cs
builder.Services.AddSqlServerDisclosureRecord(connectionString);
```

`AddScryDisclosureRecord` does the same for any other store. A host like this records the questions it is asked, but does not move the record on, except while erasing: the serving nodes move what it accepted out of the outbox, and they alone start and retire segments.

Docs: [Disclosure audit](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md)
