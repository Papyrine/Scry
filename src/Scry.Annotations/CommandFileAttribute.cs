namespace Scry;

/// <summary>
/// Says what a command's <see cref="ScryFile"/> property takes: how many bytes at most, and which content
/// types. Required on every such property, since the size is what makes a file safe to accept and has no
/// default that would suit one and not surprise another.
/// </summary>
/// <remarks>
/// <para>
/// Checked against what the sender says of the file before any of it is read, and the size again as the
/// bytes arrive. The content type is only ever what the sender says: a handler that minds what a file
/// really holds reads the start of it.
/// </para>
/// <para>
/// A host takes at most <c>ScryOptions.MaxCommandFileBytes</c> for all of one command's files together, and
/// refuses to start with a model that asks for more.
/// </para>
/// </remarks>
/// <param name="maxBytes">The largest the file may be.</param>
/// <param name="contentTypes">
/// The content types taken, each as <c>type/subtype</c> or <c>type/*</c>. None takes any.
/// </param>
[AttributeUsage(AttributeTargets.Property)]
public sealed class CommandFileAttribute(long maxBytes, params string[] contentTypes) :
    Attribute
{
    /// <summary>The largest the file may be, in bytes.</summary>
    public long MaxBytes { get; } = maxBytes;

    /// <summary>The content types taken. Empty where any is.</summary>
    // A null written for the array is none named, which is how the generator reads it too.
    public IReadOnlyList<string> ContentTypes { get; } = contentTypes ?? [];
}
