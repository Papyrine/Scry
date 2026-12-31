namespace Scry;

/// <summary>Finishes a command on the server when the reply to it arrives.</summary>
/// <remarks>
/// Public because the container constructs it; register it as a Rebus handler on the server — with
/// Rebus.ServiceProvider, <c>services.AddRebusHandler&lt;RebusCommandCompletedHandler&gt;()</c>. A
/// completion for a command this node does not hold in flight changes nothing.
/// </remarks>
public sealed class RebusCommandCompletedHandler(ScryProcessor processor, IServiceProvider services) :
    IHandleMessages<RebusCommandCompleted>
{
    /// <inheritdoc />
    public async Task Handle(RebusCommandCompleted message)
    {
        // Rebus passes a handler no token. The bus's shutdown token is on the message context.
        var cancel = MessageContext.Current.GetCancellationToken();
        if (!message.Succeeded)
        {
            await processor.FailCommandAsync(message.Id, message.Error ?? "Command execution failed.", services, cancel);
            return;
        }

        JsonElement? result = null;
        if (message.Result is { } json)
        {
            using var document = JsonDocument.Parse(json);
            result = document.RootElement.Clone();
        }

        await processor.CompleteCommandAsync(message.Id, result, ScryDisclosureRow.Parse(message.Rows), services, cancel);
    }
}
