namespace Brindle.Model;

public enum PaymentStatus
{
    Proposed,
    Approved,
    Issued,
    Failed
}

/// <summary>Money leaving Brindle against a claim. Proposed by an adjuster, approved within someone's authority, issued by the bank.</summary>
[Queryable]
public class Payment
{
    public int Id { get; set; }

    public int ClaimId { get; set; }
    public Claim? Claim { get; set; }

    public decimal Amount { get; set; }

    [StringLength(80)]
    public string Payee { get; set; } = "";

    public PaymentStatus Status { get; set; }

    public int? ApprovedById { get; set; }
    public StaffMember? ApprovedBy { get; set; }

    public DateTimeOffset ProposedAt { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }

    /// <summary>The bank's reference, once issued.</summary>
    [StringLength(40)]
    public string? Reference { get; set; }
}
