namespace Brindle.Model;

/// <summary>An outside firm Brindle sends repair work to. Its people sign in too, and see only their own jobs.</summary>
[Queryable]
public class Supplier
{
    public int Id { get; set; }

    /// <summary>What the firm's users sign in as. The sign-in reads it, and no query does.</summary>
    [QueryIgnore]
    [StringLength(40)]
    public string Login { get; set; } = "";

    [StringLength(80)]
    public string Name { get; set; } = "";

    [StringLength(40)]
    public string Trade { get; set; } = "";

    public int RegionId { get; set; }
    public Region? Region { get; set; }

    /// <summary>On the panel of firms an adjuster is offered first.</summary>
    public bool Preferred { get; set; }

    [QueryableCollection]
    public List<RepairJob> Jobs { get; set; } = [];
}
