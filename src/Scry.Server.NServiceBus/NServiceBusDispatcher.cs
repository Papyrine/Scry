/// <summary>
/// <see cref="ICommandDispatcher"/> over NServiceBus: sends the command the server bound, through the
/// host's <see cref="IMessageSession"/>, routed by the endpoint's own routing. The worker that handles
/// it replies with <see cref="ScryCommandCompleted"/>, which finishes it here.
/// </summary>
/// <remarks>
/// Only the node that dispatched a command holds it, so the reply has to reach that node. Where the
/// endpoint is uniquely addressable (<c>MakeInstanceUniquelyAddressable</c>) the reply is asked for
/// on this node's own queue. Otherwise it comes back to the endpoint's queue, which needs an endpoint
/// per node, as the change backplane already does: nodes sharing a name share that queue, and a reply
/// taken from it by another node is dropped there.
/// </remarks>
sealed class NServiceBusDispatcher(IServiceProvider services, BusCommands claims) :
    ICommandDispatcher
{
    // A message the endpoint already calls a command by marker. Not one it calls a command by
    // convention: that is the endpoint's to say, and it says it by naming the command here.
    public bool CanDispatch(Type command) =>
        claims.Claims(command, typeof(ICommand).IsAssignableFrom);

    public Task Dispatch(CommandEnvelope envelope, Cancel cancel)
    {
        var options = new SendOptions();
        options.SetHeader(ScryCommandHeaders.CommandId, envelope.Id.ToString("D"));
        if (envelope.Caller is { } caller)
        {
            options.SetHeader(ScryCommandHeaders.Caller, caller);
        }

        // Making an instance uniquely addressable adds a queue of its own beside the endpoint's shared
        // one, but a reply still goes to the shared one unless the send asks otherwise. Asked only where
        // there is such a queue: NServiceBus refuses the send where there is none.
        if (services.GetService<ReceiveAddresses>()?.InstanceReceiveAddress is not null)
        {
            options.RouteReplyToThisInstance();
        }

        // Resolved when first needed rather than when this is built: the session exists once the
        // endpoint has started, which is after the container has.
        return services
            .GetRequiredService<IMessageSession>()
            .Send(envelope.Command, options, cancel);
    }
}
