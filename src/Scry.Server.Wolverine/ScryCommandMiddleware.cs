/// <summary>
/// Wolverine middleware, after each handler of a message a Scry server sent as a command: responds to
/// the sender with how it ended. Added to every handler chain but the completion's own by
/// <c>UseScryCommands</c>, and does nothing for a message that is not a command.
/// </summary>
/// <remarks>
/// After, not finally: Wolverine runs it only once the handler has returned, and its error policy
/// decides what a throw comes to — which is why a message that ends in the error queue is answered from
/// there, by <c>AndScryFailure</c>, and not from here.
/// </remarks>
public static class ScryCommandMiddleware
{
    // Beside the envelope rather than in its headers: what a handler returns cascades as messages, so
    // a result has to be handed over some other way, and one table entry per envelope in flight is it.
    static ConditionalWeakTable<Envelope, Answer> results = new();

    /// <summary>Responds with how the command ended, once its handler has returned.</summary>
    public static Task AfterAsync(Envelope envelope, IMessageContext context)
    {
        if (!TryRead(envelope, out var id))
        {
            return Task.CompletedTask;
        }

        results.TryGetValue(envelope, out var answer);
        results.Remove(envelope);
        return Respond(
                context,
                envelope,
                new()
                {
                    Id = id,
                    Succeeded = true,
                    Result = answer?.Json,
                    Rows = answer?.Rows
                },
                context.RespondToSenderAsync)
            .AsTask();
    }

    internal static void SetResult(Envelope envelope, string json, string? rows = null) =>
        results.AddOrUpdate(envelope, new(json, rows));

    // What a handler answered with, and the rows it said the answer was made from.
    sealed record Answer(string Json, string? Rows);

    internal static async ValueTask Failed(IWolverineRuntime runtime, IEnvelopeLifecycle lifecycle, Exception exception)
    {
        var envelope = lifecycle.Envelope;
        if (!TryRead(envelope, out var id))
        {
            return;
        }

        results.Remove(envelope);

        // The fixed text: what failed is in the error queue, with the exception that failed it, and a
        // caller is owed the fact rather than the stack.
        await Respond(
            lifecycle,
            envelope,
            new()
            {
                Id = id,
                Succeeded = false,
                Error = "Command execution failed."
            },
            lifecycle.RespondToSenderAsync);
        await lifecycle.FlushOutgoingMessagesAsync();
    }

    static bool TryRead([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Envelope? envelope, out Guid id)
    {
        id = default;
        return envelope is not null &&
               envelope.Headers.TryGetValue(ScryCommandHeaders.CommandId, out var header) &&
               Guid.TryParse(header, out id);
    }

    // Back to the node that sent it, where the transport says who that was; published where it does
    // not, for whatever the application routes completions to. Wolverine refuses to respond to a sender
    // it has no address for, so both ways a command ends go through here.
    static ValueTask Respond(IMessageBus bus, Envelope envelope, WolverineCommandCompleted completion, Func<object, ValueTask> toSender) =>
        envelope.ReplyUri is null
            ? bus.PublishAsync(completion)
            : toSender(completion);
}
