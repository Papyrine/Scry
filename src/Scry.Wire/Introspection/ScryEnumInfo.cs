namespace Scry;

/// <summary>A re-emitted enum: its name and member names in declaration order.</summary>
/// <remarks>
/// The members' values, the underlying type, and <c>[Flags]</c> travel beside the names, since a
/// client re-emitting the enum without them would compute a different value for every member past
/// the first explicit one — and a combined flag, which travels by name, would then name the wrong
/// member on one side.
/// </remarks>
public sealed record ScryEnumInfo(string Name, IReadOnlyList<string> Values)
{
    /// <summary>
    /// The value each member holds, positionally matching <see cref="Values"/>, spelled as the
    /// invariant-culture decimal its declaration would use.
    /// </summary>
    public IReadOnlyList<string>? Constants { get; init; }

    /// <summary>Whether the enum carries <c>[Flags]</c>, which a re-emitted copy carries too.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsFlags { get; init; }

    /// <summary>The C# keyword of the underlying integral type — <c>int</c> unless declared otherwise.</summary>
    public string Underlying { get; init; } = "int";

    /// <summary>
    /// What the model's documentation comment says of the enum, in the same form as
    /// <see cref="ScryMemberInfo.Summary"/>. Written only where there is text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Summary { get; init; }

    /// <summary>
    /// What the model's documentation comments say of the members, positionally matching
    /// <see cref="Values"/>, and empty for one that has none. Null where none has, and then not written.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Summaries { get; init; }
}
