namespace Brindle.Model;

/// <summary>
/// Someone involved in a claim. One table for the three kinds, told apart by a discriminator, which
/// is what a query narrows on with <c>OfType</c>.
/// </summary>
[Queryable]
public abstract class Party
{
    public int Id { get; set; }

    public int ClaimId { get; set; }
    public Claim? Claim { get; set; }

    [StringLength(80)]
    public string Name { get; set; } = "";

    [StringLength(24)]
    public string? Phone { get; set; }
}

/// <summary>The person claiming, where that is not the policyholder.</summary>
[Queryable]
public class Claimant : Party
{
    [StringLength(40)]
    public string Relationship { get; set; } = "";
}

/// <summary>Someone the claim is against, or whose insurer Brindle recovers from.</summary>
[Queryable]
public class ThirdParty : Party
{
    [StringLength(80)]
    public string? Insurer { get; set; }

    [StringLength(12)]
    public string? VehicleRegistration { get; set; }
}

/// <summary>Someone who saw what happened.</summary>
[Queryable]
public class Witness : Party
{
    [StringLength(1000)]
    public string? Statement { get; set; }
}
