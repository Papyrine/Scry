namespace Scry;

/// <summary>
/// A completion offered by Roslyn: its label, Roslyn tag (kind), the span it replaces, and what the
/// model's comment says of it, as plain text and null where there is none.
/// </summary>
public sealed record ScryCompletion(string Label, string Kind, int ReplaceStart, int ReplaceEnd, string? Summary = null);