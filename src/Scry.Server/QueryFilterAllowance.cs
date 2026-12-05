/// <summary>
/// What a host lets be lifted of the model's query filters: the filters, by the key the model declares
/// them under, or every one of them where none is named; and the policy deciding which callers may lift
/// them in a query, or null where every caller may.
/// </summary>
sealed class QueryFilterAllowance(IReadOnlyList<string> filters, Type? policy)
{
    /// <summary>The keys of the filters lifted. Empty lifts every filter, the model's unnamed ones too.</summary>
    public IReadOnlyList<string> Filters { get; } = filters;

    /// <summary>The <see cref="IQueryFilterPolicy"/> asked per query, or null where any caller may.</summary>
    public Type? Policy { get; } = policy;

    public static QueryFilterAllowance Of(string[] filters, Type? policy)
    {
        foreach (var filter in filters)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                throw new ArgumentException("A query filter to lift is named by the key the model declares it under, as HasQueryFilter(\"SoftDelete\", ...) does. Name none to lift every filter.");
            }
        }

        return new([.. filters.Distinct(StringComparer.Ordinal)], policy);
    }

    /// <summary>Whether the caller may lift the filters in a query.</summary>
    public bool Allows(ScryPolicyContext context)
    {
        if (Policy is null)
        {
            return true;
        }

        var instance = context.Services.GetService(Policy) ??
                       Activator.CreateInstance(Policy) ??
                       throw new($"Could not create query filter policy '{Policy.Name}'.");
        return ((IQueryFilterPolicy) instance).Allow(context);
    }

    /// <summary>
    /// The query, past the filters lifted. EF applies the lifting to the whole query it is composed
    /// into, so a source composed into another inherits it; a source read as a query of its own does
    /// not, so each is lifted where it is resolved. A source EF does not answer — rows supplied from
    /// memory — has no filters to lift and is handed back as it is.
    /// </summary>
    public IQueryable Lift(IQueryable query)
    {
        if (query.Provider is not IAsyncQueryProvider ||
            !query.ElementType.IsClass)
        {
            return query;
        }

        return lifters.GetOrAdd(query.ElementType, Lifter)(query, Filters);
    }

    static ConcurrentDictionary<Type, Func<IQueryable, IReadOnlyList<string>, IQueryable>> lifters = new();

    static Func<IQueryable, IReadOnlyList<string>, IQueryable> Lifter(Type element) =>
        typeof(QueryFilterAllowance)
            .GetMethod(nameof(LiftTyped), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(element)
            .CreateDelegate<Func<IQueryable, IReadOnlyList<string>, IQueryable>>();

    static IQueryable LiftTyped<T>(IQueryable query, IReadOnlyList<string> filters)
        where T : class
    {
        var typed = (IQueryable<T>) query;
        if (filters.Count == 0)
        {
            return typed.IgnoreQueryFilters();
        }

        return typed.IgnoreQueryFilters(filters);
    }
}
