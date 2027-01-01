/// <summary>
/// Wolverine middleware, around each handler of a message a Scry server sent as a command: responds to
/// the sender with how it ended. Added to every handler chain but the completion's own by
/// <c>UseScryCommands</c>, and does nothing for a message that is not a command.
/// </summary>
/// <remarks>
/// A chain ends in one of three ways. Its handler returns, and the command succeeded. Something stops
/// it before the handler has run to its end, and the command failed: nothing was thrown, so nothing
/// else will say so. Or it throws, and is not answered from here: Wolverine's error policy decides what
/// a throw comes to, which is why a message that ends in the error queue is answered from there, by
/// <c>AndScryFailure</c>.
/// </remarks>
public static class ScryCommandMiddleware
{
    // Beside the envelope rather than in its headers: what a handler returns cascades as messages, so
    // a result has to be handed over some other way, and one table entry per envelope in flight is it.
    static ConditionalWeakTable<Envelope, Run> runs = new();

    /// <summary>Responds that the command succeeded, once its handler has returned.</summary>
    public static Task AfterAsync(Envelope envelope, IMessageContext context)
    {
        if (!TryRead(envelope, out var id))
        {
            return Task.CompletedTask;
        }

        var run = runs.GetOrCreateValue(envelope);
        run.Answered = true;
        return Respond(
                context,
                envelope,
                new()
                {
                    Id = id,
                    Succeeded = true,
                    Result = run.Result,
                    Rows = run.Rows
                },
                context.RespondToSenderAsync)
            .AsTask();
    }

    /// <summary>
    /// Leaves a message whose handler threw to Wolverine's error policy. Called by the code Wolverine
    /// generates, in the <c>catch</c> around a handler chain, and throws what it was given.
    /// </summary>
    public static void Threw(Exception exception, Envelope envelope)
    {
        if (TryRead(envelope, out _))
        {
            runs.GetOrCreateValue(envelope).Answered = true;
        }

        ExceptionDispatchInfo.Throw(exception);
    }

    /// <summary>
    /// Responds that the command failed, where its handler chain neither ran to its end nor threw, and
    /// the message is not to be handled again later. Called by the code Wolverine generates, in the
    /// <c>finally</c> around a handler chain.
    /// </summary>
    public static async Task EndedAsync(Envelope envelope, MessageContext context)
    {
        if (!TryRead(envelope, out var id))
        {
            return;
        }

        var answered = runs.TryGetValue(envelope, out var run) && run.Answered;
        runs.Remove(envelope);
        if (answered)
        {
            return;
        }

        // A bus of its own: the context may still be enlisted in a transaction of the chain's, which a
        // stop leaves uncommitted, and what is sent through it would depend on that.
        var bus = new MessageBus(context.Runtime)
        {
            TenantId = envelope.TenantId,
            CorrelationId = envelope.CorrelationId
        };
        if (await IsPutOff(envelope, bus))
        {
            return;
        }

        await Respond(bus, envelope, Failure(id), _ => bus.EndpointFor(envelope.ReplyUri!).SendAsync(_));
    }

    internal static void SetResult(Envelope envelope, string json, [Json] string? rows = null)
    {
        var run = runs.GetOrCreateValue(envelope);
        run.Result = json;
        run.Rows = rows;
    }

    // One attempt at a message: what its handler answered with, the rows it said the answer was made
    // from, and whether how it ended is already told, or is for something else to tell.
    sealed class Run
    {
        [Json]
        public string? Result { get; set; }

        [Json]
        public string? Rows { get; set; }

        public bool Answered { get; set; }
    }

    internal static async ValueTask Failed(IWolverineRuntime runtime, IEnvelopeLifecycle lifecycle, Exception exception)
    {
        var envelope = lifecycle.Envelope;
        if (!TryRead(envelope, out var id))
        {
            return;
        }

        await Respond(lifecycle, envelope, Failure(id), lifecycle.RespondToSenderAsync);
        await lifecycle.FlushOutgoingMessagesAsync();
    }

    // The fixed text: what failed is in the error queue, with the exception that failed it, or in the
    // log of what stopped it, and a caller is owed the fact rather than the reason.
    static WolverineCommandCompleted Failure(Guid id) =>
        new()
        {
            Id = id,
            Succeeded = false,
            Error = "Command execution failed."
        };

    static bool TryRead([NotNullWhen(true)] Envelope? envelope, out Guid id)
    {
        id = Guid.Empty;
        return envelope is not null &&
               envelope.Headers.TryGetValue(ScryCommandHeaders.CommandId, out var header) &&
               Guid.TryParse(header, out id);
    }

    // Whether what stopped the message first gave it a later time, with ReScheduleCurrentAsync, for that
    // attempt to answer. The envelope says so where a store or a broker keeps the message until then.
    // A queue in memory takes the time off it again, and has to be asked.
    static async Task<bool> IsPutOff(Envelope envelope, IMessageBus bus)
    {
        if (envelope.IsScheduledForLater(TimeProvider.System.GetUtcNow()))
        {
            return true;
        }

        var scheduled = await bus.QueryScheduledAsync(
            new()
            {
                MessageIds = [envelope.Id]
            });
        return scheduled.Messages.Count > 0;
    }

    // Back to the node that sent it, where the transport says who that was; published where it does
    // not, for whatever the application routes completions to. Wolverine refuses to respond to a sender
    // it has no address for, so every way a command ends goes through here.
    static ValueTask Respond(IMessageBus bus, Envelope envelope, WolverineCommandCompleted completion, Func<object, ValueTask> toSender) =>
        envelope.ReplyUri is null
            ? bus.PublishAsync(completion)
            : toSender(completion);
}
