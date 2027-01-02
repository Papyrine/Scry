/// <summary>
/// A command the server accepts: its wire name, the class a payload is bound into, what it acts on,
/// what it answers with, and who may send it. Built once at startup by the schema, from the model's
/// annotations, independent of what any client was generated against.
/// </summary>
sealed class CommandMeta(string name, Type clrType)
{
    public string Name { get; } = name;

    public Type ClrType { get; } = clrType;

    /// <summary>The names the command used to have, which a deployed client may still send it under.</summary>
    public List<string> PreviousNames { get; } = [];

    /// <summary>The source a targeted command acts on, or null for an untargeted one.</summary>
    public ScrySource? Target { get; init; }

    /// <summary>
    /// For a targeted command, each of the target's key members with the payload property carrying it,
    /// in the target's key order — ordinal by key member name.
    /// </summary>
    public IReadOnlyList<(Member Key, PropertyInfo Payload)> TargetKeys { get; init; } = [];

    /// <summary>
    /// The properties a payload may set: public, readable and writable, less any marked
    /// <c>[CommandIgnore]</c>. Nothing else of the class is reachable from a request.
    /// </summary>
    public IReadOnlyList<PropertyInfo> Payload { get; init; } = [];

    /// <summary>
    /// The payload properties that are files, in the order their bytes follow the command: ordinal by
    /// property name. Empty for a command carrying none.
    /// </summary>
    public IReadOnlyList<CommandFileMeta> Files { get; init; } = [];

    /// <summary>The class a handler answers with, or null for a command answering with its outcome alone.</summary>
    public Type? Result { get; init; }

    /// <summary>The properties a result is described and serialized by: its public readable ones.</summary>
    public IReadOnlyList<PropertyInfo> ResultProperties { get; init; } = [];

    /// <summary>The policy deciding who may send the command, or null where anyone may.</summary>
    public Type? Policy { get; init; }

    /// <summary>
    /// The type the policy's row interface is written against, where it implements one: the target or a
    /// base of it. Null where the policy decides for the command as a whole only.
    /// </summary>
    public Type? PolicyRows { get; init; }

    /// <summary>The validators asked about the command's payload before it is accepted, in the order registered.</summary>
    public IReadOnlyList<Type> Validators { get; init; } = [];

    /// <summary>The capability the command adds to its target, or null for an untargeted command.</summary>
    public Member? Capability { get; init; }

    /// <summary>The refusal the command adds to its target beside its capability, or null for an untargeted command.</summary>
    public Member? Refusal { get; init; }

    /// <summary>
    /// Whether the command's row is found past the query filters the host lets queries lift, as
    /// <c>[Command(IgnoreQueryFilters = true)]</c> asks.
    /// </summary>
    public bool IgnoresQueryFilters { get; init; }

    /// <summary>
    /// The host's read-only policy, asked before anything else about the command, or null where none is:
    /// the host set none, or the command is marked <c>[Command(WhileReadOnly = true)]</c>.
    /// </summary>
    public Type? ReadOnly { get; init; }

    /// <summary>The deprecation the class declares with <c>[Obsolete]</c>, in introspection's form.</summary>
    public string? Obsolete { get; init; }

    /// <summary>
    /// False where the command cannot be served by this host — its target is not one the context maps.
    /// Such a command reads as denied everywhere: its capability is false and sending it is refused.
    /// </summary>
    public bool Available { get; set; } = true;
}

/// <summary>A file a command carries, as the model declares it: the property and what it takes.</summary>
/// <param name="Property">The property holding the file.</param>
/// <param name="Name">What the payload calls the property, which is what names the file's bytes too.</param>
/// <param name="MaxBytes">The most bytes the file may be.</param>
/// <param name="ContentTypes">The content types taken. Empty where any is.</param>
/// <param name="IsOptional">Whether the command may be sent without the file.</param>
sealed record CommandFileMeta(
    PropertyInfo Property,
    string Name,
    long MaxBytes,
    IReadOnlyList<string> ContentTypes,
    bool IsOptional)
{
    public ScryFile? Of(object command) =>
        (ScryFile?) Property.GetValue(command);
}
