namespace Brindle.Model;

/// <summary>Something a member of staff wrote on a claim's file.</summary>
[Queryable]
public class ClaimNote
{
    public int Id { get; set; }

    public int ClaimId { get; set; }
    public Claim? Claim { get; set; }

    public int AuthorId { get; set; }
    public StaffMember? Author { get; set; }

    public DateTimeOffset WrittenAt { get; set; }

    [StringLength(2000)]
    public string Text { get; set; } = "";

    /// <summary>Legal advice. Read by supervisors and the fraud team only.</summary>
    public bool Privileged { get; set; }
}
