namespace Brindle.Model;

/// <summary>
/// Whether the desk is frozen, and why. One row at most: there, the desk takes no command that the
/// freeze is about; absent, it takes them all. In the database so that every node agrees.
/// </summary>
/// <remarks>
/// Readable by anyone signed in, like the rest of the reference data: it is what the banner across
/// every page says, and a live query over it is how a page learns the desk has frozen.
/// <para>
/// The source was <c>DeskFreeze</c> until the second contract. Its table still is: a name in the
/// contract is not a name in the database, and only one of them had to change.
/// </para>
/// </remarks>
// begin-snippet: brindleRenamedSource
[Queryable]
[PreviousNames("DeskFreeze")]
public class Freeze
// end-snippet
{
    /// <summary>Always 1. The key is what makes a second freeze impossible.</summary>
    public int Id { get; set; }

    [StringLength(120)]
    public string Reason { get; set; } = "";

    [StringLength(80)]
    public string StartedBy { get; set; } = "";

    public DateTimeOffset StartedAt { get; set; }
}
