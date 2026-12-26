/// <summary>
/// A capability the server decides: its name, the class naming it, what it is decided for, and the policy
/// deciding it. Built once at startup by the schema, from the model's annotations.
/// </summary>
sealed class CapabilityMeta(string name, Type clrType, Type policy)
{
    public string Name { get; } = name;

    public Type ClrType { get; } = clrType;

    /// <summary>The source the capability is decided row by row for, or null for an untargeted one.</summary>
    public ScrySource? Target { get; init; }

    /// <summary>The policy deciding the capability. Never null: a capability with none refuses to start.</summary>
    public Type Policy { get; } = policy;

    /// <summary>
    /// The type the policy's row interface is written against, where it implements one: the target or a
    /// base of it. Null where the policy decides for the caller alone.
    /// </summary>
    public Type? PolicyRows { get; init; }

    /// <summary>The deprecation the class declares with <c>[Obsolete]</c>, in introspection's form.</summary>
    public string? Obsolete { get; init; }

    /// <summary>The names the capability used to have, which a deployed client may still ask about it by.</summary>
    public List<string> PreviousNames { get; } = [];
}
