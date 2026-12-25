namespace Brindle.Model;

/// <summary>A kind of cover a policy can carry. Reference data.</summary>
[Queryable]
public class CoverType
{
    public int Id { get; set; }

    [StringLength(12)]
    public string Code { get; set; } = "";

    [StringLength(60)]
    public string Name { get; set; } = "";

    public decimal DefaultExcess { get; set; }

    /// <summary>No longer sold. Policies that already carry it keep it.</summary>
    public bool Retired { get; set; }
}
