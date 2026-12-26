namespace Brindle.Model;

/// <summary>Whether a kind of cover can still be bought.</summary>
public enum Availability
{
    OnSale,

    /// <summary>Not sold to new customers. A policy that carries it can still be renewed.</summary>
    Closed,

    /// <summary>Not sold and not renewed. Policies that already carry it keep it until they end.</summary>
    Retired
}

/// <summary>A kind of cover a policy can carry. Reference data.</summary>
[Queryable]
public class CoverType
{
    public int Id { get; set; }

    [StringLength(12)]
    public string Code { get; set; } = "";

    [StringLength(60)]
    public string Name { get; set; } = "";

    // begin-snippet: brindleObsoleteMembers
    /// <summary>
    /// What a quote started from. Pricing sets an excess for each policy now, and nothing at the
    /// desk reads this. On its way out: marked in the second contract, gone from the third.
    /// </summary>
    [Obsolete("Read the policy's own Excess. This leaves the contract in v3.")]
    public decimal DefaultExcess { get; set; }

    /// <summary>
    /// No longer sold. A yes or no, where there turned out to be three answers: see
    /// <see cref="Availability"/>, which replaces it.
    /// </summary>
    [Obsolete("Read Availability. This leaves the contract in v3.")]
    public bool Retired { get; set; }

    /// <summary>The member <see cref="Retired"/> became: the same fact, as one of three values.</summary>
    public Availability Availability { get; set; }
    // end-snippet
}
