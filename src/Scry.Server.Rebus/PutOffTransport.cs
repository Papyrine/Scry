/// <summary>
/// Under the worker's bus: notices a handler putting the command it is handling off until later, so that
/// <see cref="CompletionStep"/> says nothing for an attempt that did none of the work.
/// </summary>
/// <remarks>
/// <para>
/// A message is put off by sending it again to arrive later — <c>TransportMessage.Defer</c>, or a
/// <c>Defer</c> given the headers of the one being handled — and nothing in the pipeline hears of the
/// first. So it is looked for where it is sent, which is the same whatever the transport.
/// </para>
/// <para>
/// An outbox configured after this keeps what a handler sends to itself until the message is done with.
/// What it holds is in the transaction, as what Rebus's own transports hold is, so it is looked for
/// there as well.
/// </para>
/// </remarks>
sealed class PutOffTransport(ITransport inner) :
    ITransport
{
    public string Address => inner.Address;

    public void CreateQueue(string address) =>
        inner.CreateQueue(address);

    public Task<TransportMessage> Receive(ITransactionContext context, Cancel cancel) =>
        inner.Receive(context, cancel);

    public async Task Send(string destinationAddress, TransportMessage message, ITransactionContext context)
    {
        var handling = context.GetOrNull<IncomingStepContext>(StepContext.StepContextKey);

        // Before it is sent, since a transport that can hold a message back takes the time off it.
        var putOff = handling is not null && IsPutOff(message, handling);
        await inner.Send(destinationAddress, message, context);
        if (putOff)
        {
            handling!.Save(new PutOff());
        }
    }

    /// <summary>Whether the command being handled is to be handled again later.</summary>
    public static bool HasPutOff(IncomingStepContext handling) =>
        handling.Load<PutOff>() is not null ||
        handling
            .Load<ITransactionContext>()
            .Items
            .Values
            .OfType<ConcurrentQueue<OutgoingTransportMessage>>()
            .SelectMany(_ => _)
            .Any(_ => IsPutOff(_.TransportMessage, handling));

    // A message of the handler's own that it leaves for later names no command, or another.
    static bool IsPutOff(TransportMessage sent, IncomingStepContext handling) =>
        sent.Headers.ContainsKey(Headers.DeferredUntil) &&
        sent.Headers.TryGetValue(ScryCommandHeaders.CommandId, out var id) &&
        handling.Load<TransportMessage>().Headers.TryGetValue(ScryCommandHeaders.CommandId, out var handled) &&
        id == handled;

    sealed class PutOff;
}
