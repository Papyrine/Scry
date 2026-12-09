/// <summary>
/// Receives <see cref="ScryCommandCompleted"/> on the Scry server that dispatched the command, and
/// finishes the command there. Found by NServiceBus's assembly scanning like any other handler.
/// </summary>
/// <remarks>
/// A completion for a command the server does not hold in flight — finished already, pruned, or
/// redelivered — changes nothing, since a command finishes once.
/// </remarks>
sealed class ScryCommandCompletedHandler(IServiceProvider services) :
    IHandleMessages<ScryCommandCompleted>
{
    /// <inheritdoc />
    public async Task Handle(ScryCommandCompleted message, IMessageHandlerContext context)
    {
        // Absent on an endpoint that scanned this assembly and serves no Scry: a worker.
        if (services.GetService<ScryProcessor>() is not { } processor)
        {
            return;
        }

        if (!message.Succeeded)
        {
            await processor.FailCommandAsync(message.Id, message.Error ?? "Command execution failed.", services, context.CancellationToken);
            return;
        }

        JsonElement? result = null;
        if (message.Result is { } json)
        {
            using var document = JsonDocument.Parse(json);
            result = document.RootElement.Clone();
        }

        await processor.CompleteCommandAsync(message.Id, result, ScryDisclosureRow.Parse(message.Rows), services, context.CancellationToken);
    }
}
