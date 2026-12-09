namespace Scry;

/// <summary>
/// The commands this caller may send at all, and the capabilities it has, by name: each whose
/// server-side policy allows the caller, for as long as the caller's identity says so. Advisory — the
/// server decides again on every command — and so what a UI enables a button by, never what authorizes
/// anything.
/// </summary>
/// <remarks>
/// A capability and a command share one set of names, so both are listed together, in name order. A
/// targeted one's rows are decided apart from this, per row, by the <c>Can{Name}</c> member its target's
/// query model carries.
/// </remarks>
public sealed record CommandCapabilities(int Version, IReadOnlyList<string> Commands)
{
    /// <summary>Creates a document stamped with <see cref="CommandRequest.CurrentVersion"/>.</summary>
    public static CommandCapabilities Create(
        IReadOnlyList<string> commands,
        string? stamp = null,
        IReadOnlyList<CommandRefusal>? refused = null,
        string? readOnly = null) =>
        new(CommandRequest.CurrentVersion, commands)
        {
            Stamp = stamp,
            Refused = refused is {Count: > 0} ? refused : null,
            ReadOnly = readOnly
        };

    /// <summary>The server's schema stamp, as every response carries it.</summary>
    public string? Stamp { get; init; }

    /// <summary>
    /// Why this caller may not send each command it may not, in the order of <see cref="Commands"/>: the
    /// reason the command's policy gave, or the server's default where it gave none. A command the server
    /// holds and the caller may send is in <see cref="Commands"/> and not here.
    /// </summary>
    /// <remarks>
    /// Written only where something is refused, so a caller refused nothing is answered as before. A list
    /// rather than a map keyed by name: the wire's dictionary keys are camel-cased, and a command's name
    /// travels as it is written.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CommandRefusal>? Refused { get; init; }

    /// <summary>
    /// Why the server takes no commands right now, as its host's read-only policy says, or null where it
    /// takes them. Each command it refuses for it is in <see cref="Refused"/> with this as its reason; one
    /// the model lets through while the server is read-only is decided as at any other time.
    /// </summary>
    /// <remarks>Written only while the server is read-only, so a server that is not is answered as before.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReadOnly { get; init; }

    /// <summary>
    /// True where the server keeps a command mailbox this caller can read: a client then follows it
    /// rather than each command it sent. Null where it keeps none, or the caller has no name to keep
    /// one under.
    /// </summary>
    /// <remarks>Written only where true, so a server with no mailbox is answered as before.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Mailbox { get; init; }
}

/// <summary>A command the caller may not send, and why not.</summary>
public sealed record CommandRefusal(string Command, string Reason);
