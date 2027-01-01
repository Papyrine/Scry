/// <summary>
/// <see cref="ICommandDispatcher"/> over MassTransit: publishes the command the server bound, with its
/// id and caller as headers, to whichever consumer handles it. The message's own id is the command's,
/// which is what tells it from everything that consumer publishes, since the headers go on those too.
/// </summary>
sealed class MassTransitDispatcher(IServiceProvider services, BusCommands claims) :
    ICommandDispatcher
{
    // Nothing by default: a MassTransit message is any class, so nothing about one says it is a
    // command meant for the bus rather than for an in-process handler.
    public bool CanDispatch(Type command) =>
        claims.Claims(command);

    public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
        services
            .GetRequiredService<IBus>()
            .Publish(
                envelope.Command,
                envelope.CommandType,
                Pipe.Execute<PublishContext>(
                    context =>
                    {
                        context.MessageId = envelope.Id;
                        context.Headers.Set(ScryCommandHeaders.CommandId, envelope.Id.ToString("D"));
                        if (envelope.Caller is { } caller)
                        {
                            context.Headers.Set(ScryCommandHeaders.Caller, caller);
                        }
                    }),
                cancel);
}

/// <summary>
/// Fails a command on the server once MassTransit has given up on it: the fault it publishes when a
/// message's consume has failed for good — after every retry and redelivery, or at once where there
/// are none.
/// </summary>
/// <remarks>
/// <para>
/// The non-generic <see cref="Fault"/>, which every <c>Fault&lt;T&gt;</c> is too, so that one consumer
/// hears the commands of every type — the types a server carries are its options', and may be all of
/// them. A fault of anything else names no command this node holds, and changes nothing.
/// </para>
/// <para>
/// Which command is what the worker wrote on the fault (<see cref="ScryCommandFaultFilter"/>). One
/// from before it wrote anything leaves the id of the message the fault is about, which is the
/// command's unless a redelivery replaced it. Never <see cref="ScryCommandHeaders.CommandId"/>, which
/// the fault of anything the command's consumer published carries as well.
/// </para>
/// </remarks>
sealed class MassTransitCommandFaultConsumer(ScryProcessor processor, IServiceProvider services) :
    IConsumer<Fault>
{
    /// <inheritdoc />
    public async Task Consume(ConsumeContext<Fault> context)
    {
        var id = context.Headers.Get<Guid>(ScryCommandFaultFilter.Header) ?? context.Message.FaultedMessageId;
        if (id is null)
        {
            return;
        }

        // The fixed text: what failed is on the fault, with its exception, and a caller is owed the
        // fact rather than the stack.
        await processor.FailCommandAsync(id.Value, "Command execution failed.", services, context.CancellationToken);
    }
}

/// <summary>
/// On each fault a worker publishes for a command: writes which command it is. A fault names the
/// message it is about by the id that message had last, and a redelivery set to replace it
/// (<c>ReplaceMessageId</c>) gives the message another. Registered by <c>UseScryCommands</c>.
/// </summary>
sealed class ScryCommandFaultFilter :
    IFilter<PublishContext<Fault>>
{
    public const string Header = "scry-faulted-command-id";

    public Task Send(PublishContext<Fault> context, IPipe<PublishContext<Fault>> next)
    {
        // The message that was being consumed, where it is the one the fault is about.
        if (context.TryGetPayload<ConsumeContext>(out var faulted) &&
            context.Message.FaultedMessageId == faulted.MessageId &&
            CommandMessage.TryRead(faulted, out var id))
        {
            context.Headers.Set(Header, id.ToString("D"));
        }

        return next.Send(context);
    }

    public void Probe(ProbeContext context) =>
        context.CreateFilterScope("scryCommandFaults");
}

/// <summary>Whether a message being consumed is a command a Scry server published, and which.</summary>
static class CommandMessage
{
    // The header alone does not make a message the command: MassTransit copies it onto everything the
    // command's consumer publishes, its fault and its completion included. None of those has the
    // command's id as its own, and the command keeps it through every redelivery.
    public static bool TryRead(ConsumeContext context, out Guid id)
    {
        id = Guid.Empty;
        return context.Headers.TryGetHeader(ScryCommandHeaders.CommandId, out var header) &&
               Guid.TryParse(header.ToString(), out id) &&
               context.GetOriginalMessageId() == id;
    }
}

/// <summary>
/// Around each message a Scry server published as a command: once its consumers are done, publishes
/// that it succeeded. Registered for every message type by <c>UseScryCommands</c>, and passes anything
/// else straight through.
/// </summary>
/// <remarks>
/// <para>
/// The success goes through the consume context, so with an outbox it leaves only if the consumer's
/// work is kept. A failure is not reported here: the filter runs inside a <c>UseMessageRetry</c>,
/// whatever order the two were configured in, and is told which attempt it is in but not whether
/// another will follow. A failed attempt is rethrown for the retry to decide, and the command is
/// failed by the fault MassTransit publishes once nothing more will be tried
/// (<see cref="MassTransitCommandFaultConsumer"/>).
/// </para>
/// <para>
/// Nor is anything said of an attempt that put the command off (<see cref="CommandAttempt{TMessage}"/>):
/// the later one does. Nor where something sent for the command could not be, since MassTransit fails
/// the message for that after this is done, and its fault says how the command ended.
/// </para>
/// </remarks>
sealed class ScryCommandFilter<TMessage> :
    IFilter<ConsumeContext<TMessage>>
    where TMessage : class
{
    public async Task Send(ConsumeContext<TMessage> context, IPipe<ConsumeContext<TMessage>> next)
    {
        if (!CommandMessage.TryRead(context, out var id))
        {
            await next.Send(context);
            return;
        }

        var attempt = new CommandAttempt<TMessage>(context);
        var result = attempt.GetOrAddPayload(() => new CommandResult());
        await next.Send(attempt);
        if (await attempt.IsPutOff() ||
            await IsFailing(context))
        {
            return;
        }

        await context.Publish(
            new MassTransitCommandCompleted
            {
                Id = id,
                Succeeded = true,
                Result = result.Json,
                Rows = result.Rows
            });
    }

    // Whether MassTransit is to fail the message once every filter is through, which it does where
    // anything sent for it could not be: with the exception caught by the consumer, or made up for by a
    // retry, all the same.
    static async Task<bool> IsFailing(ConsumeContext<TMessage> context)
    {
        try
        {
            await context.ConsumeCompleted;
            return false;
        }
        catch (Exception exception)
        {
            // Asking takes it off the message, so it is put back for MassTransit to find.
            context.AddConsumeTask(Task.FromException(exception));

            // And the message where MassTransit looks for the one a fault is about, which is otherwise
            // published with nothing to say that it is a command's.
            context.ReceiveContext.GetOrAddPayload<ConsumeContext>(() => context);
            return true;
        }
    }

    public void Probe(ProbeContext context) =>
        context.CreateFilterScope("scryCommands");
}

/// <summary>What a consumer answered with, set through <c>SetScryResult</c>.</summary>
sealed class CommandResult
{
    public string? Json { get; set; }

    /// <summary>The rows the result was made from, as <see cref="ScryDisclosureRow.Serialize"/> wrote them.</summary>
    [Json]
    public string? Rows { get; set; }
}
