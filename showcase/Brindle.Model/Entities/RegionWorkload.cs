namespace Brindle.Model;

/// <summary>How much each region has open. A database view: keyless, and computed where the data is.</summary>
[QueryableView]
public class RegionWorkload
{
    public string Region { get; set; } = "";
    public int Open { get; set; }
    public int Unassigned { get; set; }
    public int Overdue { get; set; }
    public decimal Reserve { get; set; }
}
