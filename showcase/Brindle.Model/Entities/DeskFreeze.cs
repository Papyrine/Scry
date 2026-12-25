namespace Brindle.Model;

/// <summary>
/// Whether the desk is frozen, and why. One row at most: there, the desk takes no command that the
/// freeze is about; absent, it takes them all. In the database so that every node agrees.
/// </summary>
public class DeskFreeze
{
    /// <summary>Always 1. The key is what makes a second freeze impossible.</summary>
    public int Id { get; set; }

    [StringLength(120)]
    public string Reason { get; set; } = "";

    [StringLength(80)]
    public string StartedBy { get; set; } = "";

    public DateTimeOffset StartedAt { get; set; }
}
