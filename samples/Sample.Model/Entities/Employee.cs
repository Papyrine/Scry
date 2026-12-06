namespace Sample.Model;

// begin-snippet: queryableEntity
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }
    public bool Active { get; set; }
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // Never returned by a query: a client fetches the bytes by row key, under a check the server registers.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // Queryable, but its values never travel in a URL or sit in a cache.
    [Sensitive]
    public string Password { get; set; } = "";
}
// end-snippet