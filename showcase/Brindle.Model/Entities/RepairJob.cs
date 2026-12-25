namespace Brindle.Model;

public enum JobStatus
{
    Offered,
    Accepted,
    Booked,
    Completed,
    Cancelled
}

/// <summary>Work sent to a supplier on a claim.</summary>
[Queryable]
public class RepairJob
{
    public int Id { get; set; }

    public int ClaimId { get; set; }
    public Claim? Claim { get; set; }

    public int SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    [StringLength(200)]
    public string Scope { get; set; } = "";

    public JobStatus Status { get; set; }

    public decimal Quote { get; set; }

    public DateOnly? BookedFor { get; set; }
}
