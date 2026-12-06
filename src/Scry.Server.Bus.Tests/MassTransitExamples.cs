using MassTransit;

/// <summary>
/// The server and the worker docs/commands-masstransit.md shows. Compiled, never run: the two are
/// separate processes, and a broker would have to carry the commands between them.
/// </summary>
public static class MassTransitExamples
{
    public static void Server(IHostApplicationBuilder builder)
    {
        // begin-snippet: massTransitServer
        builder.Services.AddScry<BusContext>(
            _ =>
            {
                _.MaxPendingCommands = 100;
                _.UseMassTransitCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
            });
        builder.Services.AddMassTransit(
            _ =>
            {
                _.AddScryCommandCompletions();

                // The application's own transport goes here, such as UsingRabbitMq.
                _.UsingInMemory((context, bus) => bus.ConfigureEndpoints(context));
            });
        // end-snippet
    }

    public static void Worker(IHostApplicationBuilder builder) =>
        // begin-snippet: massTransitWorker
        builder.Services.AddMassTransit(
            _ =>
            {
                _.AddConsumer<ShipParcelConsumer>();
                _.AddConsumer<WeighParcelConsumer>();

                // The application's own transport goes here, such as UsingRabbitMq.
                _.UsingInMemory(
                    (context, bus) =>
                    {
                        bus.UseScryCommands(context);
                        bus.UseMessageRetry(_ => _.Immediate(3));
                        bus.ConfigureEndpoints(context);
                    });
            });
    // end-snippet
}
