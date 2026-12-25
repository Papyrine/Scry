namespace Brindle.Model;

/// <summary>A part of the country a claim is handled from. Reference data: read often, changed rarely.</summary>
[Queryable]
public class Region
{
    public int Id { get; set; }

    [StringLength(8)]
    public string Code { get; set; } = "";

    [StringLength(60)]
    public string Name { get; set; } = "";
}
