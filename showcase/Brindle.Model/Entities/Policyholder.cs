namespace Brindle.Model;

/// <summary>Where someone lives. A value, not a row: it has no key and is reached only through its owner.</summary>
[QueryableComplex]
public class Address
{
    [StringLength(120)]
    public string Line1 { get; set; } = "";

    [StringLength(60)]
    public string Town { get; set; } = "";

    [StringLength(12)]
    public string Postcode { get; set; } = "";
}

/// <summary>A customer. The most personal row in the system, and the one the disclosure audit exists for.</summary>
[Queryable]
public class Policyholder
{
    public int Id { get; set; }

    /// <summary>What the customer signs in to the portal as. The sign-in reads it, and no query does.</summary>
    [QueryIgnore]
    [StringLength(40)]
    public string Login { get; set; } = "";

    [StringLength(80)]
    public string Name { get; set; } = "";

    /// <summary>Read by the desk, to tell two customers of one name apart, and by the customer.</summary>
    [Masked]
    public DateOnly DateOfBirth { get; set; }

    [StringLength(120)]
    public string Email { get; set; } = "";

    [StringLength(24)]
    public string Phone { get; set; } = "";

    public Address Address { get; set; } = new();

    /// <summary>
    /// A government identifier. Never sent in a URL or kept in a cache, and read only by the people
    /// whose work is to check one: the fraud team and the privacy officer.
    /// </summary>
    [Sensitive]
    [Masked]
    [StringLength(16)]
    public string NationalId { get; set; } = "";

    /// <summary>Where settlements are paid. Read by finance, who pay into it, and by the customer.</summary>
    [Masked]
    [StringLength(34)]
    public string BankAccount { get; set; } = "";

    [QueryableCollection]
    public List<Policy> Policies { get; set; } = [];
}
