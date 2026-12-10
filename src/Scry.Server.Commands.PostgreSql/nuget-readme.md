# Scry.Server.Commands.PostgreSql

A PostgreSQL store for the [Scry](https://github.com/Papyrine/Scry) [command mailbox](https://github.com/Papyrine/Scry/blob/main/docs/commands.md#the-command-mailbox): where a server keeps how each command ended until the person who sent it has been told.

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.UsePostgreSqlCommandMailbox(connectionString);
    });
```

A command that a bus carries is written to one table before it is handed on. Whichever node hears how it ended finishes it there, and the outcome is then given to its caller by any node, after a restart, and on whichever of their clients is open: another tab, another browser, another machine. A client that received an outcome acknowledges it, and one nobody acknowledges is forgotten after a week.

If the database does not accept a command, the command is refused before anything is started. The store's connections never join the host's transaction. It supports PostgreSQL 13 and later.

Other nodes hear of a change once every transaction that started writing before it has ended, on the whole PostgreSQL server rather than in one database. A writing transaction left open for a long time anywhere on the server delays them, and nothing is lost.

Docs:

- [The command mailbox](https://github.com/Papyrine/Scry/blob/main/docs/commands.md#the-command-mailbox)
