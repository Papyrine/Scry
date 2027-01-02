namespace Scry;

/// <summary>
/// Something a client sent, with every value taken out of it. Two requests that differ only in their
/// values, or in which filters they had, are one shape.
/// </summary>
/// <param name="Kind">What was sent.</param>
/// <param name="Shape">
/// What was sent, as JSON: a query's wire request without its values, its filters or its stamp, a
/// command's name and the names of the properties sent, or an attachment's source, member and key
/// names. To be kept and handed back as it is, since it is also what one shape is told from another by.
/// </param>
/// <param name="Seen">When it was sent, and how often.</param>
/// <remarks>
/// The names a projection gives its results are the client's own, so text of its choosing can be in
/// <paramref name="Shape"/>. Anything that shows it treats it as untrusted.
/// </remarks>
public sealed record ScryUsageShape(ScryUsageKind Kind, [Json] [property: Json] string Shape, ScryUsageSeen Seen)
{
    /// <summary>The filters it was sent with, in any combination. None for a command or an attachment.</summary>
    public IReadOnlyList<ScryUsageCondition> Conditions { get; init; } = [];

    /// <summary>The most rows it asked for. Held to <see cref="ScryOptions.MaxPageSize"/>.</summary>
    public int Rows { get; init; }

    /// <summary>The most values in one <c>Contains</c>. Held to <see cref="ScryOptions.MaxInValues"/>.</summary>
    public int InValues { get; init; }

    /// <summary>The most expression nodes. Held to <see cref="ScryOptions.MaxExpressionNodes"/>.</summary>
    public int Nodes { get; init; }
}
