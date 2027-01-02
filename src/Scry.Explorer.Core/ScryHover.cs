namespace Scry;

/// <summary>
/// Hover (QuickInfo) text for the symbol at a position, plus the span it covers (editor coords), and what
/// the model's comment says of it, as plain text and null where there is none.
/// </summary>
public sealed record ScryHover(string Text, int Start, int End, string? Summary = null);