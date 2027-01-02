/// <summary>
/// Where the order a query's rows come back in puts null, which the seek past a cursor has to agree
/// with: databases differ, and a comparison with null is never true.
/// </summary>
/// <remarks>
/// The order itself is left as the query wrote it. Forcing one — ordering by whether the key is null,
/// then by the key — would be right on every database and is an expression no ordinary index is sorted
/// by, so every page would read and sort every row that matched.
/// </remarks>
static class NullPlacement
{
    /// <summary>
    /// The order, or null where it is not known. It is never guessed: a seek written for the wrong one
    /// does not fail, it ends the list early.
    /// </summary>
    public static ScryNullOrder? For(SourceKind kind, DbContext db, ScryOptions options)
    {
        // Rows supplied in memory are ordered by .NET's comparers, whatever the context's provider is.
        if (kind == SourceKind.Poco)
        {
            return ScryNullOrder.First;
        }

        return options.NullOrder ??
               ForProvider(db.Database.ProviderName);
    }

    // By the name each provider gives itself, which EF Core itself holds: nothing here references a
    // provider, or Relational. A provider left out is one whose order nobody has looked up.
    public static ScryNullOrder? ForProvider(string? provider) =>
        provider switch
        {
            "Microsoft.EntityFrameworkCore.SqlServer" or
                "Microsoft.EntityFrameworkCore.Sqlite" or
                "Microsoft.EntityFrameworkCore.InMemory" or
                "Pomelo.EntityFrameworkCore.MySql" or
                "MySql.EntityFrameworkCore" => ScryNullOrder.First,
            "Npgsql.EntityFrameworkCore.PostgreSQL" or
                "Oracle.EntityFrameworkCore" => ScryNullOrder.Last,
            _ => null
        };
}
