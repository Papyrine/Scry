# Commands over NServiceBus

`Scry.Server.NServiceBus` sends a [command](commands.md) to a worker endpoint over NServiceBus, and completes the command when the worker replies. The same package carries changes between servers, and from a worker to the servers, as described in [Writes made by another process](live-queries.md#writes-made-by-another-process). The [sample](sample.md#live-queries-across-more-than-one-process) runs a server and a worker that use both.

A bus changes where a command is handled, not how it is checked. The server that receives the command binds it and runs every check first: the read-only switch, the caller-wide policy, the target, the [payload policy](commands.md#deciding-from-the-payload) and the [validators](commands.md#saying-what-was-wrong). Only a command that passes them all is accepted and handed to the bus, so a handler on a worker never sees a command its caller was not allowed to send. The worker receives the caller's name in a header but not the rest of the caller's identity, so a permission that depends on the payload belongs in a payload policy on the server.<!-- include: bus-commands. path: /docs/includes/bus-commands.include.md -->

The server sends the command with two headers, `ScryCommandHeaders.CommandId` and `ScryCommandHeaders.Caller` (absent for an anonymous caller). The worker handles it, and the bus package on the worker reports how it ended to the node that sent it. The client sees the same outcome as it would for an in-process handler. The outcome usually arrives after the sync window has passed, so the client receives it through the streamed receipt described in [A command that takes longer](commands.md#a-command-that-takes-longer).

- `For<T>()` claims one command for the bus, and `ForAll()` claims every command. A command that no dispatcher claims stays with its in-process handler. A command that two dispatchers claim stops the server from starting.
- A handler of a command with a result returns it with `SetScryResult(result)`. When the [disclosure audit](disclosure-audit.md) is on, `SetScryResult(result, rows)` also names the rows the result was made from, and the receipt carrying the result is recorded as carrying them.
- A handler on a worker cannot report errors to the sender the way an in-process handler can. A handler that throws is retried, and a command whose message runs out of retries fails with the fixed message `Command execution failed.`
- Nothing orders commands carried over a bus.
- The reply goes back to the node that sent the command, because only that node holds the command's outcome. So each node needs an address of its own on the bus.
- A worker's writes reach live queries when the server reports a targeted command's target as changed on completion, through a change probe, or through the poll. A worker on NServiceBus can also publish its changes, as described in [Writes made by another process](live-queries.md#writes-made-by-another-process). The outcome and the live query's next result can arrive in either order, so a screen takes its status from the outcome and its rows from the live query.<!-- endInclude -->


## On the server

`UseNServiceBusCommands` claims the commands the server sends to workers. The sample's server also receives changes through the same endpoint, with `UseNServiceBusBackplane`:

<!-- snippet: sampleNServiceBusBackplane -->
<a id='snippet-sampleNServiceBusBackplane'></a>
```cs
services.AddScry<SampleContext>(
    _ =>
    {
        BackplaneHost.Configure(_);

        // Hears the ScryChanged events other endpoints publish, and publishes this node's own
        // saves as one. The endpoint below is what it hears them through.
        _.UseNServiceBusBackplane();

        // RepriceOrder goes to the worker rather than to the in-process handler BackplaneHost
        // registered: a dispatcher's claim comes first. The endpoint's routing says where it goes,
        // and the worker's reply to this endpoint is what finishes it.
        _.UseNServiceBusCommands(_ => _.For<RepriceOrder>());
    });

// An endpoint of its own for each node. NServiceBus hands an event to one instance of each
// endpoint, so nodes sharing a name would share the changes out between them rather than
// each hearing all of them — and a worker's reply comes back to the node that sent the
// command. A full endpoint rather than a send-only one, which could send commands and would
// hear nothing back.
var endpoint = NServiceBusEndpoint.Create($"Sample.Web.{Port(args)}", args);
services.AddNServiceBusEndpoint(endpoint);
```
<sup><a href='/samples/Sample.NServiceBusServer/NServiceBusServerHost.cs#L16-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-sampleNServiceBusBackplane' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server sends each claimed command through its `IMessageSession`, so the endpoint's own routing decides where the command goes. By default the server claims every command that implements the NServiceBus `ICommand` marker interface, as well as the commands named with `For<T>()`. `ForAll()` claims every command.

The reply comes back to the endpoint that sent the command, and only the node that sent it holds the command's outcome. So each node is an endpoint of its own, as the change backplane also requires, or calls `MakeInstanceUniquelyAddressable`. A send-only endpoint receives no replies, so a server that sends commands cannot use one.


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
<sup><a href='/src/Scry.Backplane.Tests/NServiceBusCommandTests.cs#L413-L428' title='Snippet source file'>snippet source</a> | <a href='#snippet-nServiceBusResult' title='Start of snippet'>anchor</a></sup>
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
    A-->>Client: the command's outcome
    Bus->>A: ScryChanged
    Bus->>B: ScryChanged
    Note over A,B: each server runs its live queries over Order again
```

The reply goes only to the server that sent the command. The event goes to every server, and it can arrive before or after the reply.<!-- endInclude -->
