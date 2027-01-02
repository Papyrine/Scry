namespace Sample.Model;

/// <summary>How someone is employed.</summary>
public enum Status
{
    FullTime,
    PartTime,

    /// <summary>Paid by invoice, and not on the payroll.</summary>
    Contractor
}