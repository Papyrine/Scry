namespace Scry;

/// <summary>
/// Attached by the generator to each command property that is a file, saying what the server takes. What
/// <see cref="ScryClient.SendCommandAsync{TCommand}"/> reads to refuse a file before sending it, and an
/// application may read to say which files a person can choose.
/// </summary>
/// <remarks>
/// Nothing trusts this: the server holds every file to its own model, and a client generated before a limit
/// was raised refuses what the server would now take until it is generated again.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ScryUploadLimitAttribute(long maxBytes, params string[] contentTypes) :
    Attribute
{
    /// <summary>The largest the file may be, in bytes.</summary>
    public long MaxBytes { get; } = maxBytes;

    /// <summary>The content types taken, each <c>type/subtype</c> or <c>type/*</c>. Empty where any is.</summary>
    public IReadOnlyList<string> ContentTypes { get; } = contentTypes;
}
