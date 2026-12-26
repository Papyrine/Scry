namespace Brindle.Model;

/// <summary>
/// How much each region has open. A database view: keyless, computed where the data is, and with a
/// line for a region that has nothing open, which a query grouping the claims would leave out.
/// </summary>
/// <remarks>
/// It holds nothing that depends on the time. A view that reads the server's clock answers
/// differently from one minute to the next, and no test can hold it to a moment.
/// </remarks>
[QueryableView]
public class RegionWorkload
{
    public string Region { get; set; } = "";
    public int Open { get; set; }
    public int Unassigned { get; set; }
    public decimal Reserve { get; set; }
}
