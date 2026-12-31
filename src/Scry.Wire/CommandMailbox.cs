namespace Scry;

/// <summary>
/// What a server tells a caller of the commands it is keeping for them: those still being handled, and
/// those that finished and no client of theirs has yet acknowledged. The data of each event a mailbox
/// stream sends, and the whole of what one read of it answers with.
/// </summary>
/// <remarks>
/// <para>
/// A caller's mailbox is the caller's, not a client's: a command sent from one browser is listed to
/// every client signed in as the same caller, which is how its outcome reaches a person who has moved
/// to another tab, another machine, or a page loaded after the server that took the command restarted.
/// </para>
/// <para>
/// An outcome is sent again on every read until it is acknowledged (<see cref="CommandAcknowledgement"/>),
/// so a client may be told of one more than once, and tells them apart by <see cref="CommandMailboxEntry.Id"/>.
/// </para>
/// </remarks>
public sealed record CommandMailbox(int Version, IReadOnlyList<CommandMailboxEntry> Entries)
{
    /// <summary>Creates a document stamped with <see cref="CommandRequest.CurrentVersion"/>.</summary>
    public static CommandMailbox Create(IReadOnlyList<CommandMailboxEntry> entries, bool whole = false, string? stamp = null) =>
        new(CommandRequest.CurrentVersion, entries)
        {
            Whole = whole ? true : null,
            Stamp = stamp
        };

    /// <summary>
    /// True where <see cref="Entries"/> is everything the server holds for the caller that is due to
    /// be told: the first document of a stream, and the answer to a read. A document without it lists
    /// only what changed since the one before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Whole { get; init; }

    /// <summary>The server's schema stamp, as every response carries it.</summary>
    public string? Stamp { get; init; }
}

/// <summary>One command a server is keeping for its caller.</summary>
/// <param name="Id">The command's id, as its sender chose it.</param>
/// <param name="Command">The command's name.</param>
/// <param name="Accepted">When the server accepted it.</param>
public sealed record CommandMailboxEntry(Guid Id, string Command, DateTimeOffset Accepted)
{
    /// <summary>The wire name of the source the command's target is a row of, or null where it has none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; init; }

    /// <summary>The target row's key values, in key order, each as a response writes it. Null where it has no target.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<JsonElement>? Keys { get; init; }

    /// <summary>
    /// The payload the caller sent the command with, as the server received it, so that a client that
    /// did not send the command can label it. Null where the entry has left the mailbox.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Payload { get; init; }

    /// <summary>
    /// Where the command stands: pending, or its outcome. Null only where <see cref="Acknowledged"/>
    /// is true.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CommandReceipt? Receipt { get; init; }

    /// <summary>
    /// True where the entry has left the mailbox: a client of this caller acknowledged its outcome, or
    /// the server gave up keeping it. Sent so that every other client following the mailbox drops it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Acknowledged { get; init; }
}

/// <summary>
/// A client saying that the outcomes of these commands reached it, so the server need not tell its
/// caller of them again. Naming one the server does not hold, one that is another caller's, or one
/// that has not finished changes nothing.
/// </summary>
public sealed record CommandAcknowledgement(int Version, IReadOnlyList<Guid> Ids)
{
    /// <summary>Creates a request stamped with <see cref="CommandRequest.CurrentVersion"/>.</summary>
    public static CommandAcknowledgement Create(IReadOnlyList<Guid> ids) =>
        new(CommandRequest.CurrentVersion, ids);
}
