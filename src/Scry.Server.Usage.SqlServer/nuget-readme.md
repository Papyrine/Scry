# Scry.Server.Usage.SqlServer

A SQL Server store for [Scry](https://github.com/WebScry/Scry) [client usage](https://github.com/WebScry/Scry/blob/main/docs/client-usage.md): what each deployed client version has sent, with every value taken out, for a test to check a changed model against before it ships.

```cs
builder.Services.AddScry<SampleContext>(
    _ => _.UseSqlServerClientUsage(
        connectionString,
        configure: usage => usage.Release = "2027.1"));
```

Every node of a deployment writes to three tables, in the background and every few minutes. No request waits on a write, and a database that is down loses nothing but time: what was not written is kept and written later.

The tables belong in a database that no freshness source, such as Delta, watches. Each write there would cost every client its next `304`. It supports SQL Server 2016 and later, and Azure SQL.

Docs:

- [Client usage](https://github.com/WebScry/Scry/blob/main/docs/client-usage.md)
