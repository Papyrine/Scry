namespace Scry;

/// <summary>Wires Wolverine up as what carries commands from Scry servers to the handlers that handle them.</summary>
public static class ScryWolverineExtensions
{
    /// <summary>
    /// On a Scry server: sends the commands <paramref name="configure"/> names over Wolverine, with
    /// their id and caller as headers and routed by the application's own routing, and finishes each
    /// when the response to it arrives. Claims nothing until told, since nothing about a Wolverine
    /// message says it is one.
    /// </summary>
    /// <remarks>
    /// The server's Wolverine options need <see cref="AddScryCommandCompletions"/>, which is what hears
    /// the responses.
    /// </remarks>
    public static ScryOptions UseWolverineCommands(this ScryOptions options, Action<BusCommands>? configure = null)
    {
        var claims = new BusCommands();
        configure?.Invoke(claims);
        options.AddDispatcher(_ => new WolverineDispatcher(_, claims));
        return options;
    }

    extension(WolverineOptions options)
    {
        /// <summary>On the server's Wolverine options: the handler that hears how each command ended.</summary>
        public WolverineOptions AddScryCommandCompletions()
        {
            options.Discovery.IncludeType(typeof(WolverineCommandCompletedHandler));
            return options;
        }

        /// <summary>
        /// On a worker's Wolverine options: responds to each message a Scry server sent as a command with
        /// how it ended: succeeded once its handler has returned, failed where middleware stopped it
        /// first. For a message that ends in the error queue, add <see cref="AndScryFailure"/> to the
        /// error policy that sends it there.
        /// </summary>
        public WolverineOptions UseScryCommands()
        {
            // Once, however often it is asked for: a second would answer after the first, and take a
            // command already answered for one that was stopped.
            if (options.Policies.OfType<ScryCommandPolicy>().Any())
            {
                return options;
            }

            options.Policies.AddMiddleware(typeof(ScryCommandMiddleware), _ => _.MessageType != typeof(WolverineCommandCompleted));
            options.Policies.Add(new ScryCommandPolicy());
            return options;
        }
    }

    /// <summary>
    /// On a worker's error policy, after <c>MoveToErrorQueue</c>: also answers the command whose
    /// message it is as failed, to the server waiting for it — which would otherwise hold it pending
    /// until it gave up on it. However many attempts that took: Wolverine counts every one of them, and
    /// a message can have had more than the policy speaks of.
    /// </summary>
    public static IAdditionalActions AndScryFailure(this IAdditionalActions actions)
    {
        const string description = "Answers the Scry command whose message this is as failed.";
        LaterFailure.AddTo(actions, description);
        return actions.And(ScryCommandMiddleware.Failed, description);
    }

    /// <summary>
    /// What a handler of a command with a result answers with, sent back to the server in the
    /// response. Serialized as the server's own results are, so it arrives as the client expects it.
    /// </summary>
    public static void SetScryResult(this IMessageContext context, object result) =>
        ScryCommandMiddleware.SetResult(Checked(context), JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options));

    /// <summary>
    /// The same, with the rows the result was made from: where the server's disclosure audit is on,
    /// the receipt that carries the result is recorded as carrying them.
    /// </summary>
    public static void SetScryResult(this IMessageContext context, object result, params IEnumerable<ScryDisclosureRow> rows) =>
        ScryCommandMiddleware.SetResult(
            Checked(context),
            JsonSerializer.Serialize(result, result.GetType(), ScryJson.Options),
            ScryDisclosureRow.Serialize(rows));

    static IMessageContext Checked(IMessageContext context)
    {
        if (context.Envelope?.Headers.ContainsKey(ScryCommandHeaders.CommandId) is not true)
        {
            throw new InvalidOperationException("SetScryResult was called while handling a message no Scry server sent as a command.");
        }

        return context;
    }
}
