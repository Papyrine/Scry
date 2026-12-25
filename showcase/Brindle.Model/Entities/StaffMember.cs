namespace Brindle.Model;

public enum StaffRole
{
    Adjuster,
    Supervisor,
    FraudAnalyst,
    Finance,
    PrivacyOfficer,
    OpsAdmin
}

/// <summary>Someone who works at Brindle. What they may see and do follows from their role and region.</summary>
[Queryable]
public class StaffMember
{
    public int Id { get; set; }

    /// <summary>What they sign in as. The caller name every policy, mailbox and audit record is kept under.</summary>
    [StringLength(40)]
    public string Login { get; set; } = "";

    [StringLength(80)]
    public string Name { get; set; } = "";

    [StringLength(120)]
    public string Email { get; set; } = "";

    public StaffRole Role { get; set; }

    public int RegionId { get; set; }
    public Region? Region { get; set; }

    /// <summary>The largest reserve or payment this person may approve alone.</summary>
    public decimal AuthorityLimit { get; set; }

    public bool Active { get; set; }
}
