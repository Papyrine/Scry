namespace Scry;

/// <summary>A completion offered by Roslyn: its label, Roslyn tag (kind), and the span it replaces.</summary>
/// <param name="Summary">What the model's comment says of it: plain text, or null where there is none.</param>
public sealed record ScryCompletion(string Label, string Kind, int ReplaceStart, int ReplaceEnd, string? Summary = null);