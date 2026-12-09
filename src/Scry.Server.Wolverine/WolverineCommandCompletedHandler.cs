namespace Scry;

/// <summary>Finishes a command on the server when the response to it arrives.</summary>
/// <remarks>
/// Public because Wolverine discovers and calls it; <c>AddScryCommandCompletions</c> includes it. A
/// completion for a command this node does not hold in flight changes nothing.
/// </remarks>
public static class WolverineCommandCompletedHandler
{
    /// <summary>Handles the completion.</summary>
    public static async Task Handle(WolverineCommandCompleted message, ScryProcessor processor, Cancel cancel)
    {
        if (!message.Succeeded)
        {
            await processor.FailCommandAsync(message.Id, message.Error ?? "Command execution failed.", cancel: cancel);
            return;
        }

        JsonElement? result = null;
        if (message.Result is { } json)
        {
            using var document = JsonDocument.Parse(json);
            result = document.RootElement.Clone();
        }

        await processor.CompleteCommandAsync(message.Id, result, ScryDisclosureRow.Parse(message.Rows), cancel: cancel);
    }
}
