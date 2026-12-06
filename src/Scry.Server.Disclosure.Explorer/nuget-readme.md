# Scry.Server.Disclosure.Explorer

An opt-in browser explorer for the [Scry](https://github.com/Papyrine/Scry) [disclosure audit](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md), for anyone who has to find out who saw what.

```cs
app.MapScryDisclosureExplorer();
```

It is served under `/scry-disclosures` unless given another route. It answers the three questions the record exists for: who received a row, what a caller received in a range of time, and whether a caller ever received a member. Opening an event shows the request that was answered, the members it read, the rows it returned, and the payload rebuilt from the store.

Reading the record is itself recorded. Each question is written to the record before it is answered, and a reviewer who is shown an event is from then on listed among those who received its rows.

The explorer shows the most sensitive data the host has, so each part of it stays closed until the host opens it. `EnableGuard` (the whole explorer) and `EnableExport` (downloading a result) are Development-only by default, `EnableErase` is off in every environment, and a closed explorer returns `404`. `Reviewer` names who is reading, and a request it names nobody for is refused. `RequireAuthorization` on the result of `MapScryDisclosureExplorer` applies to every route the explorer maps.

The host does not have to serve queries: an admin application apart from the serving nodes can register the record alone, with no model and no `AddScry`. See [A host with no model](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md#a-host-with-no-model).

Docs: [The disclosure explorer](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md#the-disclosure-explorer)
