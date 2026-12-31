/// <summary>
/// A queue and a worker in this process, standing in for a message bus and a payroll system in
/// another one. It carries <c>SetEmployeeStatus</c>, so the server answers that command
/// <c>Pending</c> and the worker reports its outcome a few seconds later, which is what the command
/// mailbox keeps for the caller who sent it.
/// </summary>
/// <remarks>
/// <b>A stand-in, and not a pattern to copy.</b> A queue in memory loses what it holds when the process
/// stops, and the commands in it are then never finished. A real host hands the command to a bus,
/// whose worker survives a restart: see /docs/commands.md#over-a-message-bus.
/// </remarks>
sealed class Payroll(TimeSpan delay, IServiceScopeFactory scopes, ILogger<Payroll> logger) :
    BackgroundService,
    ICommandDispatcher
{
    Channel<CommandEnvelope> queue = Channel.CreateUnbounded<CommandEnvelope>();

    public bool CanDispatch(Type commandType) =>
        commandType == typeof(SetEmployeeStatus);

    // Handed on is all a dispatcher has to say. The outcome is reported later, from the worker.
    public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
        queue.Writer.WriteAsync(envelope, cancel).AsTask();

    // Each change on its own, so two sent at once both take the delay rather than one after the other.
    protected override async Task ExecuteAsync(Cancel stopping)
    {
        await foreach (var envelope in queue.Reader.ReadAllAsync(stopping))
        {
            _ = Handle(envelope, stopping);
        }
    }

    async Task Handle(CommandEnvelope envelope, Cancel stopping)
    {
        try
        {
            // The time a message spends crossing to another process and waiting its turn there.
            await Task.Delay(delay, stopping);

            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            var processor = services.GetRequiredService<ScryProcessor>();
            var command = (SetEmployeeStatus) envelope.Command;
            var data = services.GetRequiredService<SampleContext>();
            var employee = await data.Employees.FirstOrDefaultAsync(_ => _.Id == command.Id, stopping);
            if (employee is null)
            {
                await processor.FailCommandAsync(envelope.Id, "That employee is no longer on the payroll.", services, stopping);
                return;
            }

            employee.Status = command.Status;
            await data.SaveChangesAsync(stopping);

            // The async form, with the scope's services: it finishes the command in the mailbox's store.
            await processor.CompleteCommandAsync(envelope.Id, services: services, cancel: stopping);
        }
        catch (OperationCanceledException)
            when (stopping.IsCancellationRequested)
        {
            // The server is stopping, and the change goes with it, as a queue in memory would lose it.
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Payroll could not handle command {Id}.", envelope.Id);
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            await services
                .GetRequiredService<ScryProcessor>()
                .FailCommandAsync(envelope.Id, "Payroll could not make the change.", services, Cancel.None);
        }
    }
}
