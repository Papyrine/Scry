namespace Scry;

/// <summary>
/// What a command's file property takes, as the model declared it with <c>[CommandFile]</c>.
/// </summary>
/// <remarks>
/// Published so a client can refuse a file before sending it, and offer only the types that would be
/// taken. Outside the schema stamp: it changes what the server accepts and not what a client was
/// generated as, so raising a limit leaves every deployed client as it was.
/// </remarks>
/// <param name="MaxBytes">The largest the file may be, in bytes.</param>
public sealed record ScryFileInfo(long MaxBytes)
{
    /// <summary>The content types taken, each <c>type/subtype</c> or <c>type/*</c>. Null where any is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? ContentTypes { get; init; }

    /// <summary>True where the command may be sent without the file. Written only when it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOptional { get; init; }
}
