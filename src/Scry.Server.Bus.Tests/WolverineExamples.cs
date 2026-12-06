using Wolverine;
using Wolverine.ErrorHandling;

/// <summary>
/// The server and the worker docs/commands-wolverine.md shows. Compiled, never run: the two are
/// separate processes, and a broker would have to carry the commands between them.
/// </summary>
public static class WolverineExamples
{
    public static void Server(IHostApplicationBuilder builder)
    {
        // begin-snippet: wolverineServer
        builder.Services.AddScry<BusContext>(
            _ =>
            {
                _.MaxPendingCommands = 100;
                _.UseWolverineCommands(_ => _.For<ShipParcel>().For<WeighParcel>());
            });
        builder.UseWolverine(
            _ =>
            {
                _.AddScryCommandCompletions();

                // The application's own routing to the worker goes here, such as ToRabbitQueue.
                _.PublishMessage<ShipParcel>().ToLocalQueue("worker");
                _.PublishMessage<WeighParcel>().ToLocalQueue("worker");
            });
        // end-snippet
    }

    public static void Worker(IHostApplicationBuilder builder) =>
        // begin-snippet: wolverineWorker
        builder.UseWolverine(
            _ =>
            {
                _.UseScryCommands();
                _.Policies.OnAnyException()
                    .RetryTimes(3)
                    .Then.MoveToErrorQueue()
                    .AndScryFailure();
            });
    // end-snippet
}
