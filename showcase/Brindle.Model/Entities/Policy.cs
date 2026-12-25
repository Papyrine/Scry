namespace Brindle.Model;

public enum PolicyStatus
{
    Active,
    Lapsed,
    Cancelled
}

/// <summary>An insurance policy: what a policyholder is covered for, and for how much.</summary>
[Queryable]
public class Policy
{
    public int Id { get; set; }

    [StringLength(16)]
    public string Number { get; set; } = "";

    public int PolicyholderId { get; set; }
    public Policyholder? Policyholder { get; set; }

    public int CoverTypeId { get; set; }
    public CoverType? CoverType { get; set; }

    /// <summary>
    /// The most Brindle would pay. A repair firm reads the policy of a claim it is working, to quote
    /// its number on an invoice and to find whose it is, and reads neither sum.
    /// </summary>
    [Masked]
    public decimal SumInsured { get; set; }

    /// <summary>What the customer pays towards a claim before Brindle pays anything.</summary>
    [Masked]
    public decimal Excess { get; set; }

    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }

    public PolicyStatus Status { get; set; }

    [QueryableCollection]
    public List<Claim> Claims { get; set; } = [];
}
