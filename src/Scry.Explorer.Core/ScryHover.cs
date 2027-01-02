namespace Scry;

/// <summary>Hover (QuickInfo) text for the symbol at a position, plus the span it covers (editor coords).</summary>
/// <param name="Summary">What the model's comment says of it: plain text, or null where there is none.</param>
public sealed record ScryHover(string Text, int Start, int End, string? Summary = null);