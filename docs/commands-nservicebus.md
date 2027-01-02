# Commands over NServiceBus

`Scry.Server.NServiceBus` sends a [command](commands.md) to a worker endpoint over NServiceBus, and completes the command when the worker replies. The same package carries changes between servers, as a [backplane](live-queries.md#more-than-one-server), and from a worker to the servers, as described in [Changes from the worker](#changes-from-the-worker). The [sample](sample.md#live-queries-across-more-than-one-process) runs a server and a worker that use both.

The server runs [every check](command-policies.md#the-order-of-the-checks) before it hands a command to the bus, so a worker never sees one that its caller was not allowed to send. The worker is told the caller's name and nothing else about them, so a permission that depends on the payload belongs in a [payload policy](command-policies.md#deciding-from-the-payload) on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The client sees the same outcome as it would from an in-process handler, usually after being told `Pending` first ([A command that takes longer](commands.md#a-command-that-takes-longer)). The message carries two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that nothing claims goes to its in-process handler.
- A handler returns a result with `SetScryResult(result)`. With the [disclosure audit](disclosure-audit.md) on, `SetScryResult(result, rows)` also names the rows the result was made from.
- A handler on a worker cannot send errors back. One that throws is retried as the bus is set to, and when the retries run out the command fails with `Command execution failed.`
- A bus may deliver a command twice, and commands in any order. See [Idempotent handlers](commands.md#idempotent-handlers).
- The report of how a command ended has to reach the node that accepted it, and each bus's page says how it does. With a [command mailbox](command-mailbox.md) in a store the nodes share, any node can finish a command the mailbox keeps. Before relying on that, have every node keep the mailbox, and have it keep every carried command.
- A worker's writes reach live queries when a targeted command completes, or through a change probe or the poll. A worker on NServiceBus can also [publish its changes](commands-nservicebus.md#changes-from-the-worker).<!-- endInclude -->


## On the server

`UseNServiceBusCommands` claims the commands the server sends to workers. The sample's server also receives changes through the same endpoint, with `UseNServiceBusBackplane`:

<!-- snippet: sampleNServiceBusBackplane -->
<a id='snippet-sampleNServiceBusBackplane'></a>
```cs
services.AddScry<SampleContext>(
    _ =>
    {
        // The setup the backplane samples share: what the model needs, live queries and
        // commands on with an in-process handler for each, and the poll off, so a change
        // from another process can only have come over NServiceBus. A real deployment leaves
        // the poll on, to cover a message that never arrives.
        BackplaneHost.Configure(_);

        // Hears the ScryChanged events other endpoints publish, and publishes this node's own
        // saves as one. The endpoint below is what it hears them through.
        _.UseNServiceBusBackplane();

        // RepriceOrder goes to the worker: a command the bus claims is never handled in
        // process, even where a handler for it is registered. The endpoint's routing says
        // where it goes, and the worker's reply to this endpoint is what finishes it.
        _.UseNServiceBusCommands(_ => _.For<RepriceOrder>());

        // What became of each command the bus carries, kept per caller in the database both
        // nodes share: so the worker's reply may land on either node, a node may restart with
        // a command still out, and the caller is told how it ended wherever they next connect.
        _.UseSqlServerCommandMailbox(database);

        // A mailbox is addressed to a caller, so the caller needs a name. The sample reads one
        // from a header, which is a demonstration and nothing to copy: leave Caller alone and
        // it is the authenticated user's.
        _.Caller = DemoCaller.Name;
    });

// An endpoint of its own for each node. NServiceBus hands an event to one instance of each
// endpoint, so nodes sharing a name would share the changes out between them rather than
// each hearing all of them — and a worker's reply comes back to the node that sent the
// command. A full endpoint rather than a send-only one, which could send commands and would
// hear nothing back.
var endpoint = NServiceBusEndpoint.Create($"Sample.Web.{Port(args)}", args);
services.AddNServiceBusEndpoint(endpoint);
```
<sup><a href='/samples/Sample.NServiceBusServer/NServiceBusServerHost.cs#L16-L57' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`BackplaneHost.Configure` is setup the sample's backplane hosts share: the model's sources and policies, live queries and commands turned on, and the poll turned off (`SubscriptionPollInterval = null`), so that what reaches the other node can only have come over the backplane. A real deployment leaves the poll on.

The server sends each claimed command through its `IMessageSession`, so the endpoint's own routing decides where the command goes. By default the server claims every command that implements the NServiceBus `ICommand` marker interface, as well as the commands named with `For<T>()`. `ForAll()` claims every command.

The worker replies to the endpoint that sent the command, and that reply has to reach the node that sent it, because only that node holds the command. So each node is an endpoint of its own, as the change backplane also requires, or calls `MakeInstanceUniquelyAddressable`. A uniquely addressable node has a queue of its own beside the endpoint's shared one, and the server asks for each reply there (`RouteReplyToThisInstance`). Nodes that share a name without either share one queue, so a reply can be taken by a node that did not send the command, which drops it, and the command fails with `No completion was received.` once twelve times `CommandRetention` has passed. A send-only endpoint receives no replies, so a server that sends commands cannot use one.


## Bytes the queue has no room for

A command may carry a `byte[]` inside it, as base64, within `MaxCommandBytes`. Where that has been raised past what the queue takes in one message (256 KB on Azure Service Bus's standard tier), the command fails as it is sent. NServiceBus's own [claim check](https://docs.particular.net/nservicebus/messaging/claimcheck/) keeps such a property apart from its message, and works with a command of Scry's as it is, since what is sent is the object the command was bound into. The `NServiceBus.ClaimCheck` package is added to the server and to the worker, and both are told which properties it takes:

<!-- snippet: nServiceBusClaimCheck -->
<a id='snippet-nServiceBusClaimCheck'></a>
```cs
static void KeepBytesApart(EndpointConfiguration endpoint, string folder)
{
    endpoint
        .UseClaimCheck<FileShareClaimCheck, SystemJsonClaimCheckSerializer>()
        .BasePath(folder);
    endpoint
        .Conventions()
        .DefiningClaimCheckPropertiesAs(_ => _.PropertyType == typeof(byte[]));
}
```
<sup><a href='/src/Scry.Backplane.Tests/NServiceBusCommandTests.ClaimCheck.cs#L61-L71' title='Snippet source file'>snippet source</a> | <a href='#snippet-nServiceBusClaimCheck' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The worker's handler then finds the property filled in, as it would without. Three things stay as they were:

- **The property is a `byte[]`.** `ClaimCheckProperty<T>` is not a value, and a command that has one stops the server from starting.
- **The bytes are still held whole**, by the server as it binds the command and by the worker as it reads the message, and the command mailbox still keeps them with the rest of the payload.
- **Nothing takes them away afterwards.** The file share the package writes to is not cleaned up by it.

A file is better sent as [one that follows the command](commands.md#files), which is read as it arrives and is never in the payload. No bus carries one yet, so a command with a file is handled in the request that sent it.


## On the worker

`UseScryCommands` makes the worker's endpoint reply to each command a Scry server sent. The sample's worker also reports what it saved, with `UseScryChanges`:

<!-- snippet: sampleNServiceBusWorker -->
<a id='snippet-sampleNServiceBusWorker'></a>
```cs
// Change reporting on its own, and NServiceBus as what carries it to the servers.
services.AddScryNServiceBusBackplane();

// The interceptor is what knows which entities a save touched. It reports to the registration
// above, which is why it is resolved rather than constructed.
services.AddDbContext<SampleContext>(
    (services, options) => options
        .UseSqlServer(database)
        .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));

// What each message's handlers saved is published once they are done, through that message's
// own context — so it leaves only if the handler's work was kept. A message a Scry server sent
// as a command is replied to the same way, which is what finishes the command there.
var endpoint = NServiceBusEndpoint.Create("Sample.Worker", args);
endpoint.UseScryChanges();
endpoint.UseScryCommands();
services.AddNServiceBusEndpoint(endpoint);
```
<sup><a href='/samples/Sample.NServiceBusWorker/NServiceBusWorkerHost.cs#L13-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusWorker' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`UseScryCommands` and `UseScryChanges` are independent. A worker can reply to commands without publishing changes, if the servers find out about its writes some other way. Either way, the server reports a targeted command's target as changed when the command completes.


## Changes from the worker

A worker is a separate process whose message handlers save to the database. It serves no queries, and no interceptor on a server can see its writes. So the worker registers change reporting on its own, without the rest of Scry: `AddScryNServiceBusBackplane` (which registers `AddScryChanges` too), `ScryChangeInterceptor` on its context, and `UseScryChanges` on its endpoint, as the worker above does. Its handlers mention nothing of Scry: they save, and the interceptor reports the save.

For each incoming message, what its handlers saved is published as one `ScryChanged` event, after they finish, through that message's own context. So the event is sent with the rest of the handler's outgoing messages, and only if the handler's work was kept. With the outbox, the event is sent after the transaction commits. This also holds for a save inside the outbox's own transaction, passed to the context with `UseTransaction`: the interceptor reports that save when it happens, the report is held with the message's other outgoing operations, and the outbox dispatches them all together once the transaction has committed. A handler that throws publishes nothing, and a handler that is retried publishes once.

Each server hears the event through its own endpoint, with `UseNServiceBusBackplane` ([On the server](#on-the-server)), which also publishes the server's own saves as `ScryChanged`. NServiceBus delivers an event to one instance of each logical endpoint, because the instances compete for the endpoint's queue. So a worker's changes reach every server only if each server is an endpoint of its own, which is why the sample names its endpoint after its port. Servers that share an endpoint name each hear only some of the worker's events. They rely on `UseDeltaChanges`, which sees every write to the database, for the worker's writes as well as for each other's ([More than one server](live-queries.md#more-than-one-server)). A send-only endpoint receives nothing, so a server that needs to hear changes cannot use one.


## The handler

The handler is an ordinary `IHandleMessages<T>`, and nothing in it mentions Scry:

<!-- snippet: sampleNServiceBusHandler -->
<a id='snippet-sampleNServiceBusHandler'></a>
```cs
public sealed class RepriceOrderHandler(SampleContext data) :
    IHandleMessages<RepriceOrder>
{
    public async Task Handle(RepriceOrder message, IMessageHandlerContext context)
    {
        var order = await data
            .Orders
            .FindAsync([message.Id], context.CancellationToken);
        if (order is null)
        {
            return;
        }

        order.Amount += 1;
        await data.SaveChangesAsync(context.CancellationToken);
    }
}
```
<sup><a href='/samples/Sample.NServiceBusWorker/RepriceOrderHandler.cs#L2-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A handler of a command with a result returns the result through the message's context:

<!-- snippet: nServiceBusResult -->
<a id='snippet-nServiceBusResult'></a>
```cs
public sealed class WeighParcelHandler :
    IHandleMessages<WeighParcel>
{
    public Task Handle(WeighParcel message, IMessageHandlerContext context)
    {
        context.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
        return Task.CompletedTask;
    }
}
```
<sup><a href='/src/Scry.Backplane.Tests/NServiceBusCommandTests.cs#L464-L479' title='Snippet source file'>snippet source</a> | <a href='#snippet-nServiceBusResult' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The worker replies once the handlers have finished, through the message's own context. So the reply is sent only if the handler's work was kept (with the outbox, after the transaction commits), and only once for a message that was retried. On a worker that also uses `UseScryChanges`, the reply and the `ScryChanged` event are sent together. When a message exhausts recoverability and moves to the error queue, the worker reports its command as failed.

In the sample, a client sends `RepriceOrder` to one server, the server sends it on to the worker, and the worker's reply and its change event come back like this:<!-- include: nservicebus-worker-flow. path: /docs/includes/nservicebus-worker-flow.include.md -->

```mermaid
sequenceDiagram
    participant Client
    participant A as Server A
    participant Bus as NServiceBus
    participant Worker
    participant B as Server B

    Client->>A: sends RepriceOrder
    A->>Bus: RepriceOrder, routed to the worker
    Bus->>Worker: RepriceOrder
    Note over Worker: the handler saves,<br/>and the interceptor reports the save
    Worker->>Bus: the reply and a ScryChanged event,<br/>sent together once the handler's work is kept
    Bus->>A: the reply
    Note over A: finishes the command, and reports Order,<br/>its target, as changed
    A->>Bus: a ScryChanged event for Order
    A-->>Client: the command's outcome
    Bus->>A: the worker's ScryChanged
    Bus->>B: the worker's ScryChanged, and server A's
    Note over A,B: each server runs its live queries over Order again
```

The reply goes only to the server that sent the command. When it lands, that server reports `Order` as changed, since `Order` is the command's target, before it sends the outcome. Its own live queries over `Order` run again, and because it uses the NServiceBus backplane, it publishes that change as a `ScryChanged` event of its own. So every server hears of the change even from a worker that publishes nothing. The worker's event goes to every server, and it can arrive before or after the reply.<!-- endInclude -->
