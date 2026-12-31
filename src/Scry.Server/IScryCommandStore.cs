namespace Scry;

/// <summary>
/// Where a server keeps the commands it accepted for a caller and how each ended, so that the outcome
/// can be given to that caller by any node, after a restart, and to whichever of their clients asks:
/// the store behind <see cref="ScryOptions.UseCommandMailbox(Action{ScryCommandMailboxOptions}?)"/>.
/// </summary>
/// <remarks>
/// <para>
/// A store is shared by every node of a deployment, and is the one thing they agree through. Three of
/// its calls decide a race between nodes, and each must decide it atomically: <see cref="Accept"/>
/// (one id is accepted once), <see cref="MarkPending"/> against <see cref="Finish"/> (a command is
/// answered as pending, or finished first, never both), and <see cref="Finish"/> itself (a command
/// finishes once, and one caller is told it was theirs to finish).
/// </para>
/// <para>
/// What a store keeps of a command beyond its id and its caller is bytes it never reads:
/// <see cref="ScryStoredCommand.Detail"/> and <see cref="ScryStoredCommand.Outcome"/>. They hold what
/// the command carried and what it answered with, so a store keeps them as carefully as the host keeps
/// its own data, and for no longer than <see cref="Expire"/> says.
/// </para>
/// <para>
/// Every call that changes entries — accepting, marking, finishing, acknowledging — gives the entries
/// it changes a <see cref="ScryStoredCommand.Version"/> greater than any the store has given before,
/// which is what <see cref="ChangesSince"/> reads by. The entries one call changes may share a version.
/// </para>
/// <para>
/// The times a server hands a store are whole microseconds, and a store hands each back exactly as it
/// was given: a server tells the entry it wrote from another by its <see cref="ScryStoredCommand.Accepted"/>.
/// </para>
/// </remarks>
public interface IScryCommandStore
{
    /// <summary>
    /// Keeps a command as accepted. False where one with its id is already kept, whoever sent it, and
    /// nothing is changed.
    /// </summary>
    ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel);

    /// <summary>
    /// Marks a command as one its sender was told is pending. False where it has already finished, or
    /// is not kept, and nothing is changed.
    /// </summary>
    ValueTask<bool> MarkPending(Guid id, Cancel cancel);

    /// <summary>
    /// Finishes a command with its outcome, answering with the entry as it then stands. Null where it
    /// had already finished, or is not kept, and nothing is changed: a command finishes once, and only
    /// the call that finished it is answered. That call made again, with the very bytes it finished the
    /// command with, is answered again with the entry as it stands, when it finished unchanged: its
    /// first answer may never have arrived, and no two callers write the same bytes.
    /// </summary>
    ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel);

    /// <summary>A command by its id, for the caller that sent it. Null for anyone else, and for an id not kept.</summary>
    ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel);

    /// <summary>
    /// A caller's commands that nobody has acknowledged, in flight and finished alike, oldest first, up
    /// to <paramref name="limit"/>.
    /// </summary>
    ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel);

    /// <summary>
    /// The entries changed since <paramref name="version"/>, in the order they changed, up to
    /// <paramref name="limit"/>, with the version to ask from next. With no version, nothing but the
    /// version to start from: whatever changes after the call is seen by the next one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Never skips a change. A store whose versions can become visible out of order — a database, where
    /// a transaction that took a lower version may commit later — answers only up to the point below
    /// which nothing is still to come, and hands back that point as the version to ask from next.
    /// </para>
    /// <para>
    /// Entries that share a version are answered together: a store whose page would stop among them
    /// answers past <paramref name="limit"/> to the last of them, since the next call asks from after
    /// that version.
    /// </para>
    /// </remarks>
    ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel);

    /// <summary>
    /// Marks finished commands of <paramref name="caller"/> as acknowledged, answering how many it
    /// marked. An id that is not theirs, not finished, not kept, or acknowledged already is passed over.
    /// </summary>
    ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel);

    /// <summary>
    /// Forgets what is past keeping, and says which commands have been in flight too long for the
    /// server to go on waiting for.
    /// </summary>
    ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel);
}

/// <summary>One command as an <see cref="IScryCommandStore"/> keeps it.</summary>
/// <param name="Id">The id the client gave the command.</param>
/// <param name="Caller">Who sent it, as <see cref="ScryOptions.Caller"/> said: whose mailbox it is in.</param>
/// <param name="Accepted">When it was accepted.</param>
/// <param name="Detail">What the server needs of the command to answer for it later. Opaque to a store.</param>
public sealed record ScryStoredCommand(Guid Id, string Caller, DateTimeOffset Accepted, [Syntax(Syntax.Json)] ReadOnlyMemory<byte> Detail)
{
    /// <summary>Whether its sender was told it is pending. Set by <see cref="IScryCommandStore.MarkPending"/>.</summary>
    public bool Pending { get; init; }

    /// <summary>How it ended, once it has. Opaque to a store.</summary>
    public ReadOnlyMemory<byte>? Outcome { get; init; }

    /// <summary>When it finished, or null while it is in flight.</summary>
    public DateTimeOffset? Finished { get; init; }

    /// <summary>When a client of its caller acknowledged its outcome, or null where none has.</summary>
    public DateTimeOffset? Acknowledged { get; init; }

    /// <summary>The version its last change gave it.</summary>
    public long Version { get; init; }

    /// <summary>Where it stands, read off the members above.</summary>
    public ScryStoredCommandState State
    {
        get
        {
            if (Acknowledged is not null)
            {
                return ScryStoredCommandState.Acknowledged;
            }

            if (Finished is not null)
            {
                return ScryStoredCommandState.Finished;
            }

            if (Pending)
            {
                return ScryStoredCommandState.Pending;
            }

            return ScryStoredCommandState.Accepted;
        }
    }
}

/// <summary>Where a kept command stands.</summary>
public enum ScryStoredCommandState
{
    /// <summary>Accepted, and its sender not yet answered.</summary>
    Accepted,

    /// <summary>In flight, and its sender told so.</summary>
    Pending,

    /// <summary>Finished, and its outcome not yet acknowledged.</summary>
    Finished,

    /// <summary>Finished, and its outcome acknowledged by a client of its caller.</summary>
    Acknowledged
}

/// <summary>One entry that changed, as <see cref="IScryCommandStore.ChangesSince"/> lists it.</summary>
public readonly record struct ScryCommandChange(Guid Id, string Caller, ScryStoredCommandState State, long Version);

/// <summary>What changed in a store, and the version to ask from next.</summary>
public sealed record ScryCommandChanges(IReadOnlyList<ScryCommandChange> Changes, long Version);

/// <summary>What <see cref="IScryCommandStore.Expire"/> is asked to let go of.</summary>
/// <param name="AcknowledgedBefore">Entries acknowledged before this are forgotten.</param>
/// <param name="FinishedBefore">Entries that finished before this are forgotten, acknowledged or not.</param>
/// <param name="AcceptedBefore">Entries still in flight that were accepted before this are overdue.</param>
/// <param name="MaxPerCaller">
/// How many finished entries nobody has acknowledged one caller may have. Past it, a caller's oldest
/// are forgotten.
/// </param>
public sealed record ScryCommandExpiry(DateTimeOffset AcknowledgedBefore, DateTimeOffset FinishedBefore, DateTimeOffset AcceptedBefore, int MaxPerCaller);

/// <summary>What <see cref="IScryCommandStore.Expire"/> did.</summary>
/// <param name="Forgotten">How many acknowledged entries were forgotten.</param>
/// <param name="Abandoned">How many finished entries were forgotten with nobody having acknowledged them.</param>
/// <param name="Overdue">
/// The commands in flight for too long. Left as they are: the server fails each, which is what
/// finishes it.
/// </param>
public sealed record ScryCommandExpired(int Forgotten, int Abandoned, IReadOnlyList<Guid> Overdue);
