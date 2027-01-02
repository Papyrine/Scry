namespace Scry;

/// <summary>One client version: the model it was generated from, and what it has sent.</summary>
/// <param name="Description">The server's description of the model it was generated from.</param>
/// <param name="Shapes">What it has sent.</param>
public sealed record ScryUsageClient(ScryIntrospection Description, IReadOnlyList<ScryUsageShape> Shapes)
{
    /// <summary>
    /// The label the server had when it first served this version. Null where it was given none. See
    /// <see cref="ScryClientUsageOptions.Release"/>.
    /// </summary>
    public string? Release { get; init; }

    /// <summary>
    /// Whether something it sent was left out because a limit had been reached, so that what is missing
    /// from <see cref="Shapes"/> is not known to be unused.
    /// </summary>
    public bool Incomplete { get; init; }

    // One known only by its description has sent nothing, and a file has nothing to say of it.
    internal bool WasSeen => Shapes.Count > 0 || Incomplete;

    /// <summary>The schema stamp its requests carry.</summary>
    public string Stamp => Description.SchemaStamp;

    /// <summary>What a person knows it as: its <see cref="Release"/>, or its <see cref="Stamp"/> where it has none.</summary>
    public string Name => Release ?? Stamp;
}
