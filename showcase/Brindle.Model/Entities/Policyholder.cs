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

    /// <summary>What the customer signs in to the portal as.</summary>
    [StringLength(40)]
    public string Login { get; set; } = "";

    [StringLength(80)]
    public string Name { get; set; } = "";

    public DateOnly DateOfBirth { get; set; }

    [StringLength(120)]
    public string Email { get; set; } = "";

    [StringLength(24)]
    public string Phone { get; set; } = "";

    public Address Address { get; set; } = new();

    /// <summary>A government identifier. Searchable by staff, and never sent in a URL or kept in a cache.</summary>
    [Sensitive]
    [StringLength(16)]
    public string NationalId { get; set; } = "";

    /// <summary>Where settlements are paid.</summary>
    [StringLength(34)]
    public string BankAccount { get; set; } = "";

    [QueryableCollection]
    public List<Policy> Policies { get; set; } = [];
}
