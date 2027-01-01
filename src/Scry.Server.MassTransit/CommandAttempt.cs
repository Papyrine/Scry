using MassTransit.Context;
using MassTransit.Middleware;
using MassTransit.Transports;

/// <summary>
/// The consume context one attempt at a command is given, which notices the command being put off: its
/// message asked for again later, by a consumer that then returns as any other does, having done none
/// of the work.
/// </summary>
/// <remarks>
/// <para>
/// MassTransit says nothing of it to a filter, and has three ways of doing it, each of which reaches
/// what it needs through this context. A redelivery set on the bus or an endpoint is a payload from
/// above (<see cref="Redelivery"/>). With none set, <c>Redeliver</c> uses the scheduler, another
/// payload (<see cref="Scheduler"/>). And a redelivery set on a consumer, which takes what it threw
/// before the filter can see it, or on a saga for an instance that does not exist yet, sends the
/// message back to its own queue (<see cref="Endpoint"/>).
/// </para>
/// <para>
/// What is watched is the asking and not the sending, since an outbox around the filter holds what is
/// sent until the filter is done.
/// </para>
/// </remarks>
sealed class CommandAttempt<TMessage> :
    ConsumeContextScope<TMessage>
    where TMessage : class
{
    ConcurrentQueue<Task> asked = new();

    // While a redelivery from above is being asked for, which says by itself what it is.
    bool asking;

    public CommandAttempt(ConsumeContext<TMessage> context) :
        base(context) =>
        ReceiveContext = new Received(context.ReceiveContext, this);

    /// <summary>Whether a later attempt is to come, which will say how the command ended.</summary>
    public async Task<bool> IsPutOff()
    {
        foreach (var task in asked)
        {
            // One that failed puts nothing off, and the filter asks what MassTransit makes of it.
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (task.IsCompletedSuccessfully)
            {
                return true;
            }
        }

        return false;
    }

    public override bool TryGetPayload<T>([NotNullWhen(true)] out T? payload)
        where T : class
    {
        if (!base.TryGetPayload<T>(out payload))
        {
            return false;
        }

        // By what is asked for and not by what is found: a transport has one object for several payloads.
        if (typeof(T) == typeof(MessageRedeliveryContext))
        {
            payload = (T) (object) new Redelivery((MessageRedeliveryContext) payload, this);
        }
        else if (typeof(T) == typeof(MessageSchedulerContext))
        {
            payload = (T) Scheduler.Over((MessageSchedulerContext) payload, this);
        }

        return true;
    }

    void Asked(Task task) =>
        asked.Enqueue(task);

    sealed class Redelivery(MessageRedeliveryContext inner, CommandAttempt<TMessage> attempt) :
        MessageRedeliveryContext
    {
        public Task ScheduleRedelivery(TimeSpan delay, MessageRedeliveryReason reason, Action<ConsumeContext, SendContext>? callback = null) =>
            Ask(() => inner.ScheduleRedelivery(delay, reason, callback));

        [Obsolete("Use ScheduleRedelivery(delay, reason, callback) instead")]
        public Task ScheduleRedelivery(TimeSpan delay, Action<ConsumeContext, SendContext>? callback = null) =>
            Ask(() => inner.ScheduleRedelivery(delay, callback));

        async Task Ask(Func<Task> ask)
        {
            attempt.asking = true;
            try
            {
                var task = ask();
                attempt.Asked(task);
                await task;
            }
            finally
            {
                attempt.asking = false;
            }
        }
    }

    // A proxy, since a scheduler has some forty methods and all but this is to be left alone. The pipe
    // is what tells a redelivery from a consumer scheduling the same message as one of its own, which
    // has an id of its own and will answer for nothing: it is how MassTransit copies one to the next.
    class Scheduler :
        DispatchProxy
    {
        MessageSchedulerContext inner = null!;
        CommandAttempt<TMessage> attempt = null!;

        public static object Over(MessageSchedulerContext inner, CommandAttempt<TMessage> attempt)
        {
            object proxy = Create<MessageSchedulerContext, Scheduler>();
            var scheduler = (Scheduler) proxy;
            scheduler.inner = inner;
            scheduler.attempt = attempt;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? arguments)
        {
            var result = method!.Invoke(inner, BindingFlags.DoNotWrapExceptions, null, arguments, null);
            if (arguments is not null &&
                arguments.Any(_ => _ is CopyContextPipe) &&
                arguments.Any(_ => ReferenceEquals(_, attempt.Message)))
            {
                attempt.Asked((Task) result!);
            }

            return result;
        }
    }

    // Everything beneath is given its endpoints by the receive context, whichever context it holds.
    sealed class Received(ReceiveContext inner, CommandAttempt<TMessage> attempt) :
        ReceiveContextProxy(inner),
        ISendEndpointProvider
    {
        public override ISendEndpointProvider SendEndpointProvider => this;

        public ConnectHandle ConnectSendObserver(ISendObserver observer) =>
            base.SendEndpointProvider.ConnectSendObserver(observer);

        public async Task<ISendEndpoint> GetSendEndpoint(Uri address)
        {
            var endpoint = await base.SendEndpointProvider.GetSendEndpoint(address);
            return address == InputAddress ? new Endpoint(endpoint, attempt) : endpoint;
        }
    }

    sealed class Endpoint(ISendEndpoint inner, CommandAttempt<TMessage> attempt) :
        SendEndpointProxy(inner)
    {
        public override async Task Send<T>(T message, IPipe<SendContext<T>> pipe, Cancel cancel)
        {
            if (attempt.asking ||
                !ReferenceEquals(message, attempt.Message))
            {
                await base.Send(message, pipe, cancel);
                return;
            }

            var outgoing = new Outgoing<T>(pipe);
            var sent = base.Send(message, outgoing, cancel);
            await sent;

            // An in-memory outbox around the filter has only been told what to send, so the message is
            // made here as it is going to be. A consumer sending itself the same message again counts no
            // redelivery, and what becomes of that answers for nothing.
            var context = outgoing.Context ?? await CreateSendContext(message, pipe, cancel);
            if (context.Headers.TryGetHeader(MessageHeaders.RedeliveryCount, out _))
            {
                attempt.Asked(sent);
            }
        }

        protected override IPipe<SendContext<T>> GetPipeProxy<T>(IPipe<SendContext<T>>? pipe = null) =>
            pipe ?? Pipe.Empty<SendContext<T>>();

        protected override Cancel GetCancellationToken(Cancel cancel) =>
            cancel;
    }

    // Keeps hold of what is being sent. An adapter of MassTransit's own, since a pipe that is not one
    // loses the headers a consumer's messages are given from the one it is consuming.
    sealed class Outgoing<T>(IPipe<SendContext<T>> pipe) :
        SendContextPipeAdapter<T>(pipe)
        where T : class
    {
        public SendContext<T>? Context { get; private set; }

        protected override void Send(SendContext<T> context) =>
            Context = context;

        protected override void Send<TOther>(SendContext<TOther> context)
        {
        }
    }
}
