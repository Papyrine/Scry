/// <summary>
/// The queries a server's own clients were built to ask, as its lists say: what a query is looked up in
/// before the validator reads a member of it.
/// </summary>
/// <remarks>
/// <para>
/// It stands beside the validator and never in place of it. A query that is listed is validated, bound
/// and policed as any other, so a fault here can refuse too much or too little and cannot let through
/// what would otherwise be refused.
/// </para>
/// <para>
/// Every release of every list counts together. The stamp a request carries is not asked for a narrower
/// answer: it is the caller's to write.
/// </para>
/// </remarks>
sealed class TrustedQueries
{
    /// <summary>
    /// What a caller is told, whatever was unknown and in every environment: which part it was would let
    /// one find the list a piece at a time. The audit entry says.
    /// </summary>
    public const string Refusal = "This server answers only the queries its clients were built with, and this is not one of them.";

    // By the whole text, and never by a hash of it: a caller is trying to get round this one.
    Dictionary<string, Listed> shapes = new(StringComparer.Ordinal);

    TrustedQueries(bool reportOnly) =>
        ReportOnly = reportOnly;

    public bool ReportOnly { get; }

    /// <summary>
    /// A hash of what the lists hold, for the tag a cached answer is confirmed by. Null where nothing is
    /// refused, since an answer is then the same whatever the lists say.
    /// </summary>
    public string? Hash { get; private set; }

    public static TrustedQueries Load(ScryTrustedQueryOptions options)
    {
        var trusted = new TrustedQueries(options.ReportOnly);
        Dictionary<string, Dictionary<string, Nulls>> pools = new(StringComparer.Ordinal);
        foreach (var path in options.Paths)
        {
            trusted.Add(path, pools);
        }

        if (!options.ReportOnly)
        {
            trusted.Hash = trusted.Hashed();
        }

        return trusted;
    }

    void Add(string path, Dictionary<string, Dictionary<string, Nulls>> pools)
    {
        IReadOnlyList<TrustedRelease> releases;
        try
        {
            releases = TrustedFile.Load(path);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The list of trusted queries at '{Path.GetFullPath(path)}' could not be read, and without it this server would refuse every query: {exception.Message}", exception);
        }

        if (releases.All(_ => _.Queries.Count == 0))
        {
            throw new InvalidOperationException($"The list of trusted queries in '{path}' holds no query, so this server would refuse every one its client sends.");
        }

        foreach (var query in releases.SelectMany(_ => _.Queries))
        {
            try
            {
                Add(query, pools);
            }
            catch (Exception exception)
                when (UsageFile.IsUnreadable(exception))
            {
                throw new InvalidDataException($"The list of trusted queries in '{path}' holds one that cannot be read: {exception.Message}", exception);
            }
        }
    }

    void Add(ScryUsageShape query, Dictionary<string, Dictionary<string, Nulls>> pools)
    {
        var recorded = ScryJson.DeserializeRequest(query.Shape);

        // One pool for the shapes that differ only in how they are ordered, whichever release or list
        // each came from.
        var unordered = TrustedForm.Unordered(recorded);
        if (!pools.TryGetValue(unordered, out var conditions))
        {
            pools[unordered] = conditions = new(StringComparer.Ordinal);
        }

        var shape = TrustedForm.Of(recorded).Shape;
        if (!shapes.TryGetValue(shape.Text, out var listed))
        {
            shapes[shape.Text] = listed = new(conditions);
        }

        listed.Nulls.Add(shape.Nulls);

        // Put back where it was taken from, and taken out again the way a request's is.
        foreach (var condition in query.Conditions)
        {
            foreach (var filter in TrustedForm.Of(UsageForm.Restore(recorded, condition.Condition)).Conditions)
            {
                if (!conditions.TryGetValue(filter.Text, out var nulls))
                {
                    conditions[filter.Text] = nulls = new();
                }

                nulls.Add(filter.Nulls);
            }
        }
    }

    /// <summary>
    /// Why a query is on no list, to be read by whoever runs the server. Null where it is on one.
    /// </summary>
    public string? Missing(QueryRequest request)
    {
        var form = TrustedForm.Of(request);
        if (!shapes.TryGetValue(form.Shape.Text, out var listed))
        {
            return Spelled("Its shape is not on the list:", request);
        }

        if (!listed.Nulls.Take(form.Shape.Nulls))
        {
            return Spelled("Its shape is on the list only with a null where this has a value:", request);
        }

        List<int>? unknown = null;
        for (var i = 0; i < form.Conditions.Count; i++)
        {
            if (!listed.Conditions.TryGetValue(form.Conditions[i].Text, out var nulls) ||
                !nulls.Take(form.Conditions[i].Nulls))
            {
                (unknown ??= []).Add(i);
            }
        }

        if (unknown is null)
        {
            return null;
        }

        // As the list's file spells them, each with its place in the query.
        var strip = new QueryStrip();
        strip.Pipeline(request.Pipeline);
        var builder = new StringBuilder("Its shape is on the list, and not with every filter it was sent with:");
        foreach (var index in unknown)
        {
            builder.Append(' ').Append(UsageForm.Write(strip.Conditions[index].Write));
            if (listed.Conditions.ContainsKey(form.Conditions[index].Text))
            {
                builder.Append(" (listed only with a null where this has a value)");
            }

            if (builder.Length > ScryValidationException.MaxMessageLength)
            {
                break;
            }
        }

        return Cut(builder);
    }

    // As the list's file spells it, which is where somebody will look for it, and with no value: what
    // reads this may be keeping it where the request could not be kept.
    static string Spelled(string said, QueryRequest request) =>
        Cut(new StringBuilder(said).Append(' ').Append(UsageForm.Write(request, new())));

    // One as long as a request may be is a caller's doing, and what is said of it is kept.
    static string Cut(StringBuilder builder)
    {
        if (builder.Length > ScryValidationException.MaxMessageLength)
        {
            builder.Length = ScryValidationException.MaxMessageLength;
            builder.Append('…');
        }

        return builder.ToString();
    }

    string Hashed()
    {
        var builder = new StringBuilder();
        foreach (var (shape, listed) in shapes.OrderBy(_ => _.Key, StringComparer.Ordinal))
        {
            builder.Append(shape).Append(listed.Nulls).Append('\n');
            foreach (var (condition, nulls) in listed.Conditions.OrderBy(_ => _.Key, StringComparer.Ordinal))
            {
                builder.Append(' ').Append(condition).Append(nulls).Append('\n');
            }
        }

        return Fingerprint.Of(builder.ToString());
    }

    /// <summary>A shape on a list, and the filters known of it under any ordering.</summary>
    sealed class Listed(Dictionary<string, Nulls> conditions)
    {
        public Dictionary<string, Nulls> Conditions => conditions;

        public Nulls Nulls { get; } = new();
    }

    /// <summary>
    /// The places a text was recorded with a null in. A place recorded with a value takes a null, which
    /// is what an optional filter sends on the day it is empty. One recorded with a null takes only a
    /// null: with a value there it asks something else.
    /// </summary>
    sealed class Nulls
    {
        // One for each way it was recorded, and few: none of them holds all of another's places.
        List<IReadOnlyList<int>> recorded = [];

        public void Add(IReadOnlyList<int> places)
        {
            if (Take(places))
            {
                return;
            }

            recorded.RemoveAll(_ => Within(places, _));
            recorded.Add(places);
        }

        public bool Take(IReadOnlyList<int> places)
        {
            foreach (var known in recorded)
            {
                if (Within(known, places))
                {
                    return true;
                }
            }

            return false;
        }

        // Both are in order, since each was written down as the text was.
        static bool Within(IReadOnlyList<int> some, IReadOnlyList<int> all)
        {
            if (some.Count > all.Count)
            {
                return false;
            }

            var next = 0;
            foreach (var place in some)
            {
                while (next < all.Count && all[next] < place)
                {
                    next++;
                }

                if (next == all.Count || all[next] != place)
                {
                    return false;
                }
            }

            return true;
        }

        public override string ToString() =>
            string.Concat(
                recorded
                    .Select(_ => $"[{string.Join(',', _)}]")
                    .Order(StringComparer.Ordinal));
    }
}
