namespace Scry;

/// <summary>
/// A capability a client reads but never sends: its name, and for a targeted one the source whose rows
/// carry <c>Can{Name}</c> and <c>WhyNot{Name}</c>. Whether a caller has it is published per caller by the
/// capabilities endpoint, beside the commands, rather than here.
/// </summary>
public sealed record ScryCapabilityInfo(string Name)
{
    /// <summary>The source the capability is decided row by row for, by the name a query root uses. Null for an untargeted one.</summary>
    public string? Target { get; init; }

    /// <summary>
    /// The deprecation the capability's class declares with <c>[Obsolete]</c>, in the same form as
    /// <see cref="ScryMemberInfo.Obsolete"/>.
    /// </summary>
    public string? Obsolete { get; init; }
}
