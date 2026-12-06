# Scry.Server.Disclosure.SqlServer

A SQL Server store for the [Scry](https://github.com/Papyrine/Scry) [disclosure audit](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md): a record of everything a server sent to each caller.

```cs
builder.Services.AddScry<SampleContext>(
    _ => _.UseSqlServerDisclosureAudit(connectionString));
```

Every answer is written to an outbox table, in one committed `INSERT`, before it is sent. If the database does not accept an answer, the answer is not sent. When the store uses the application's own database, this puts nothing new in an answer's path that could be down.

The accepted answers are then moved, a step behind, into tables that are only ever added to and that answer the questions the record exists for: who received a row, what a caller received in a range of time, and whether a caller ever received a member. What was sent is stored once however often it is sent, in a table an erasure can delete from or outside the database. The record is kept in segments that can be started by age or size and retired whole, and a chain of hashes reveals a change to anything recorded. It supports SQL Server 2017 and later, and Azure SQL.

A host that only reads the record, such as an admin application running the disclosure explorer, registers it with `AddSqlServerDisclosureRecord`: see [A host with no model](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md#a-host-with-no-model).

The record is the most sensitive data the host has: everything every caller was ever sent, in one place.

Docs:

- [SQL Server](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md#sql-server): the store's settings, creating its tables, and reads a step behind.
- [Retention, erasure and monitoring](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit.md#retention-erasure-and-monitoring): segments, ledger tables, erasure and the chain.
- [How the store keeps the record](https://github.com/Papyrine/Scry/blob/main/docs/disclosure-audit-internals.md#the-sql-server-store).
