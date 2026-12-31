/// <summary>Why <see cref="ScryQueryRenderer.TryRender(QueryRequest, out string?, out RenderRefusal)"/> declined to render a request.</summary>
enum RenderRefusal
{
    None,

    /// <summary>
    /// The request compares a <c>[Sensitive]</c> member against a constant. The constant is the
    /// secret, and a rendered snippet is made to be shared — so it is never produced.
    /// </summary>
    SensitiveConstants,

    /// <summary>The terminal has no explorer spelling that produces the same wire bytes.</summary>
    UnsupportedTerminal,

    /// <summary>An operator or expression shape the snippet dialect cannot faithfully re-spell.</summary>
    UnsupportedShape,

    /// <summary>
    /// The request needs a registered query model — an enum constant's type, a nullable member's
    /// <c>.Value</c>, an <c>OfType</c> target — and no model for the source is known here.
    /// </summary>
    UnresolvedModel
}
