/// <summary>
/// What becomes of a message that fails on a later attempt than the error policy with
/// <c>AndScryFailure</c> speaks of: the error queue, which is Wolverine's default, and the report that
/// policy asked for.
/// </summary>
/// <remarks>
/// Wolverine adds an action to the attempts the policy names just before it, and to no later one: after
/// <c>RetryTimes(3).Then.MoveToErrorQueue()</c>, to the fourth. A message can come to its end on a later
/// attempt, since all of them count: one that put the message off, and one that another policy retried.
/// </remarks>
sealed class LaterFailure(string description) :
    IContinuationSource
{
    FailureSlot command = Slot(_ => _.And(ScryCommandMiddleware.Failed, description));
    FailureSlot other = Slot(_ => _);

    public string Description => command.Describe();

    // A policy is usually for every message its worker handles, and one that is not a command gets
    // exactly what it would have had.
    public IContinuation? Build(Exception exception, Envelope envelope) =>
        (ScryCommandMiddleware.IsCommand(envelope) ? command : other).Build(exception, envelope);

    /// <summary>
    /// Adds itself to the policy <paramref name="actions"/> is of, unless that already says what to do
    /// however often a message fails.
    /// </summary>
    /// <remarks>
    /// By reflection, since Wolverine lets what follows an attempt be set only in place of what the policy
    /// has there, and does not say what that is. On a version without these members the policy reports
    /// the attempts it speaks of and no more.
    /// </remarks>
    public static void AddTo(IAdditionalActions actions, string description)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        if (actions.GetType().GetField("_rule", flags)?.GetValue(actions) is FailureRule rule &&
            typeof(FailureRule).GetProperty("InfiniteSource", flags) is { CanWrite: true } later &&
            later.GetValue(rule) is null)
        {
            later.SetValue(rule, new LaterFailure(description));
        }
    }

    // As an application's policy would say it, which is the one way there is to name the error queue.
    static FailureSlot Slot(Func<IAdditionalActions, IAdditionalActions> and)
    {
        var policies = new Policies();
        and(policies.OnAnyException().MoveToErrorQueue());
        return policies.Failures.Single().Single();
    }

    sealed class Policies :
        IWithFailurePolicies
    {
        public FailureRuleCollection Failures { get; } = new();
    }
}
