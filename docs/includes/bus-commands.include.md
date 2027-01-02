The server runs [every check](command-policies.md#the-order-of-the-checks) before it hands a command to the bus, so a worker never sees one that its caller was not allowed to send. The worker is told the caller's name and nothing else about them, so a permission that depends on the payload belongs in a [payload policy](command-policies.md#deciding-from-the-payload) on the server.

The client sees the same outcome as it would from an in-process handler, usually after being told `Pending` first ([A command that takes longer](commands.md#a-command-that-takes-longer)). The message carries two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that nothing claims goes to its in-process handler.
- A handler returns a result with `SetScryResult(result)`. With the [disclosure audit](disclosure-audit.md) on, `SetScryResult(result, rows)` also names the rows the result was made from.
- A handler on a worker cannot send errors back. One that throws is retried as the bus is set to, and when the retries run out the command fails with `Command execution failed.`
- A bus may deliver a command twice, and commands in any order. See [Idempotent handlers](commands.md#idempotent-handlers).
- The report of how a command ended has to reach the node that accepted it, and each bus's page says how it does. With a [command mailbox](command-mailbox.md) in a store the nodes share, any node can finish a command the mailbox keeps. Before relying on that, have every node keep the mailbox, and have it keep every carried command.
- A worker's writes reach live queries when a targeted command completes, or through a change probe or the poll. A worker on NServiceBus can also [publish its changes](commands-nservicebus.md#changes-from-the-worker).
