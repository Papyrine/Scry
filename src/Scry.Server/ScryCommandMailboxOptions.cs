namespace Scry;

/// <summary>
/// Settings for the command mailbox: which commands are kept for their caller, for how long, and how
/// much one caller may hold. Passed to
/// <see cref="ScryOptions.UseCommandMailbox(Action{ScryCommandMailboxOptions}?)"/>.
/// </summary>
public sealed class ScryCommandMailboxOptions
{
    HashSet<Type> kept = [];
    HashSet<Type> skipped = [];
    bool all;

    /// <summary>
    /// How long a finished command's outcome is kept for a caller who has not acknowledged it, after
    /// which the server gives up on telling them. Default seven days.
    /// </summary>
    /// <remarks>
    /// An acknowledged outcome is kept for <see cref="ScryOptions.CommandRetention"/> more, so the
    /// client that sent it can still ask for it by id.
    /// </remarks>
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How many finished commands nobody has acknowledged one caller may have kept. Past it their
    /// oldest are forgotten. Default 100.
    /// </summary>
    public int MaxPerCaller { get; set; } = 100;

    /// <summary>
    /// How many clients of one caller may read their mailbox at once on one node. One more is refused
    /// as one command too many is. Default 10.
    /// </summary>
    public int MaxReadersPerCaller { get; set; } = 10;

    /// <summary>
    /// How long a command that finished before its sender was told it was pending is left for its
    /// sender to acknowledge, before it is offered to the caller's other clients. Default two seconds.
    /// </summary>
    /// <remarks>
    /// Such a command's outcome was its first answer, read by the client that sent it, which
    /// acknowledges it at once. The wait keeps it out of that caller's other clients, which would
    /// otherwise each be shown every command the moment it finished.
    /// </remarks>
    public TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How often a node with something waiting asks the store what changed on the other nodes. Default
    /// one second. A change made on the node itself is seen at once.
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>What the mailbox tells the time by. The system's clock by default; a test's otherwise.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    /// <summary>
    /// Keeps a command that is handled in its request, as every command a dispatcher carries is kept.
    /// </summary>
    /// <remarks>
    /// Such a command is answered with its outcome, so keeping it serves the one case that answer does
    /// not arrive: a connection that ended after the command was handled. Its sender, or another
    /// client of the same caller, then learns how it ended instead of being left not knowing. It costs
    /// two writes to the store for every such command, made apart from the handler's own transaction.
    /// </remarks>
    public ScryCommandMailboxOptions Keep<TCommand>()
        where TCommand : class
    {
        kept.Add(typeof(TCommand));
        return this;
    }

    /// <summary>Keeps every command, however it is handled. See <see cref="Keep{TCommand}"/> for what that costs.</summary>
    public ScryCommandMailboxOptions KeepAll()
    {
        all = true;
        return this;
    }

    /// <summary>
    /// Leaves a command out of the mailbox, however it is handled: one a dispatcher carries, which
    /// would otherwise be kept, and one <see cref="KeepAll"/> would have kept.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a command whose outcome is not worth keeping, or should not be kept: one sent in such
    /// numbers that it would crowd a caller's other outcomes out past
    /// <see cref="MaxPerCaller"/>, one nobody waits on, or one whose payload or result should not sit
    /// in the store for as long as <see cref="Retention"/>.
    /// </para>
    /// <para>
    /// A command left out is as every command is on a host with no mailbox. Its outcome is held by
    /// the node that accepted it and nowhere else, so the report of how it ended has to reach that
    /// node, a restart loses it, and only the client that sent it is told.
    /// </para>
    /// </remarks>
    public ScryCommandMailboxOptions Skip<TCommand>()
        where TCommand : class
    {
        skipped.Add(typeof(TCommand));
        return this;
    }

    // Whether a command is kept: one a dispatcher carries, and one handled in its request where the
    // host asked, unless the host left it out.
    internal bool Keeps(Type command, bool carried) =>
        !skipped.Contains(command) &&
        (carried ||
         all ||
         kept.Contains(command));

    internal IScryCommandStore? Store { get; set; }

    internal Func<IServiceProvider, IScryCommandStore>? StoreFactory { get; set; }

    internal Action<IServiceCollection>? Services { get; set; }

    // The store the mailbox keeps commands in: what the host passed, or this process's memory.
    internal IScryCommandStore Build(IServiceProvider services) =>
        Store ??
        StoreFactory?.Invoke(services) ??
        new ScryMemoryCommandStore();

    internal void Validate()
    {
        if (kept.FirstOrDefault(skipped.Contains) is { } both)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)} is told both to keep and to skip '{both.Name}'. Remove one.");
        }

        if (Retention <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)}.{nameof(Retention)} is how long an outcome nobody acknowledged is kept, and has to be more than zero.");
        }

        if (MaxPerCaller <= 0)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)}.{nameof(MaxPerCaller)} is how many outcomes one caller may have kept, and has to be more than zero.");
        }

        if (MaxReadersPerCaller <= 0)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)}.{nameof(MaxReadersPerCaller)} is how many clients of one caller may read their mailbox at once, and has to be more than zero.");
        }

        if (Grace < TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)}.{nameof(Grace)} cannot be negative.");
        }

        if (PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScryCommandMailboxOptions)}.{nameof(PollInterval)} is how often the store is asked what changed, and has to be more than zero.");
        }
    }
}
