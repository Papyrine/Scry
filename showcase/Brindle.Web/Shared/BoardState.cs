namespace Brindle.Web.Shared;

/// <summary>
/// What the workboard was last narrowed to, kept for as long as the app is open: coming back from a
/// claim finds the board as it was left. Signing in as someone else reloads the page, and this with it.
/// </summary>
public sealed class BoardState
{
    public BoardFilter Filter { get; set; } = new();
}
