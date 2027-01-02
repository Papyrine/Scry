namespace Scry;

/// <summary>
/// Where a database puts null in an ascending order. A descending order is the reverse of it, which
/// is so of every database whose order is null as the smallest value or as the largest.
/// </summary>
public enum ScryNullOrder
{
    /// <summary>Before every value, as SQL Server, SQLite, MySQL and .NET itself do.</summary>
    First,

    /// <summary>After every value, as PostgreSQL and Oracle do.</summary>
    Last
}
