namespace Scry;

/// <summary>What one client version sent since it was last written to a <see cref="IScryUsageStore"/>.</summary>
/// <param name="Stamp">The schema stamp its requests carried.</param>
/// <param name="Shapes">What it sent.</param>
public sealed record ScryUsageEntries(string Stamp, IReadOnlyList<ScryUsageShape> Shapes)
{
    /// <summary>
    /// Whether something it sent was left out because a limit had been reached. A store keeps this once
    /// it has been true.
    /// </summary>
    public bool Incomplete { get; init; }
}
