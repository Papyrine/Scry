namespace Scry;

/// <summary>
/// The class a command's handler answers with, as the source generator emits it: its generated name and
/// properties.
/// </summary>
public sealed record ScryResultInfo(string Name, IReadOnlyList<ScryMemberInfo> Properties)
{    /// <summary>
    /// What the model's documentation comment says of the class, in the same form as
    /// <see cref="ScryMemberInfo.Summary"/>. Written only where there is text.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Summary { get; init; }
}
