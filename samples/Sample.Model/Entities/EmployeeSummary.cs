namespace Sample.Model;

// begin-snippet: queryableView
/// <summary>How many people work in each department.</summary>
/// <remarks>A keyless EF Core entity mapped to a database view.</remarks>
[QueryableView]
public class EmployeeSummary
{
    public string Department { get; set; } = "";
    public int Headcount { get; set; }
}
// end-snippet