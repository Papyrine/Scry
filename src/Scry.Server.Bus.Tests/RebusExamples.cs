using Rebus.Config;
using Rebus.Routing.TypeBased;
using Rebus.Transport.InMem;

/// <summary>
/// The server and the worker docs/commands-rebus.md shows. Compiled, never run: the two are separate
/// processes, and a broker would have to carry the commands between them.
/// </summary>
public static class RebusExamples
{
    public static void Server(IHostApplicationBuilder builder, InMemNetwork network)
    {
        // begin-snippet: rebusServer
        builder.Services.AddScry<BusContext>(
            _ =>
            {
                _.MaxPendingCommands = 100;
                _.UseRebusCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
            });
        builder.Services.AddRebusHandler<RebusCommandCompletedHandler>();

        // The application's own transport goes here, such as UseRabbitMq. Each node has an input
        // queue of its own, since that is where the replies come back to.
        builder.Services.AddRebus(
            configure => configure
                .Transport(_ => _.UseInMemoryTransport(network, "web-node-1"))
                .Routing(
                    _ => _.TypeBased()
                        .Map<ShipParcel>("worker")
                        .Map<WeighParcel>("worker")));
        // end-snippet
    }

    public static void Worker(IHostApplicationBuilder builder, InMemNetwork network)
    {
        // begin-snippet: rebusWorker
        builder.Services.AddRebusHandler<ShipParcelHandler>();
        builder.Services.AddRebusHandler<WeighParcelHandler>();

        // The application's own transport goes here, such as UseRabbitMq.
        builder.Services.AddRebus(
            configure => configure
                .Transport(_ => _.UseInMemoryTransport(network, "worker"))
                .Options(_ => _.EnableScryCompletion()));
        // end-snippet
    }
}
