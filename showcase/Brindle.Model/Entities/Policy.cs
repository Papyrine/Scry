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

    public decimal SumInsured { get; set; }
    public decimal Excess { get; set; }

    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }

    public PolicyStatus Status { get; set; }

    [QueryableCollection]
    public List<Claim> Claims { get; set; } = [];
}
