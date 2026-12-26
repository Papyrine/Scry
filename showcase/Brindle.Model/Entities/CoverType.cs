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

    // begin-snippet: brindleRemovedMembers
    /// <summary>
    /// What a quote started from. Marked obsolete in the second contract and out of the third:
    /// no client can ask for it. The column stays for as long as a node of the second release
    /// may still be running, since that node reads it.
    /// </summary>
    [QueryIgnore]
    [Obsolete("Out of the contract since v3. The column goes once no v2 node is left.")]
    public decimal DefaultExcess { get; set; }

    /// <summary>
    /// No longer sold. A yes or no, where there turned out to be three answers:
    /// <see cref="Availability"/> replaced it in the second contract, and the third took it out.
    /// </summary>
    [QueryIgnore]
    [Obsolete("Out of the contract since v3. The column goes once no v2 node is left.")]
    public bool Retired { get; set; }

    /// <summary>The member <see cref="Retired"/> became: the same fact, as one of three values.</summary>
    public Availability Availability { get; set; }
    // end-snippet
}
