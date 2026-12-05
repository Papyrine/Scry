using System.Collections.Frozen;

/// <summary>
/// What the server last said about the caller: the commands it may send, why not each it may not, and
/// why it takes none right now where it does not. One snapshot, swapped whole, so a reader never sees
/// the one from one answer and the other from the next.
/// </summary>
sealed class KnownCapabilities(FrozenSet<string> allowed, FrozenDictionary<string, string> refused, string? readOnly)
{
    public FrozenSet<string> Allowed { get; } = allowed;

    public FrozenDictionary<string, string> Refused { get; } = refused;

    public string? ReadOnly { get; } = readOnly;

    /// <summary>Whether the two say the same, so a change of none of it raises nothing.</summary>
    public bool Same(KnownCapabilities other) =>
        ReadOnly == other.ReadOnly &&
        Allowed.SetEquals(other.Allowed) &&
        Refused.Count == other.Refused.Count &&
        Refused.All(_ => other.Refused.TryGetValue(_.Key, out var reason) && reason == _.Value);
}
