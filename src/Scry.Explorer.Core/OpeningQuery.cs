namespace Scry;

/// <summary>
/// What a fresh tab opens with: an unfinished filter over a source, with the caret where completion
/// lists the source's members.
/// </summary>
public static class OpeningQuery
{
    /// <summary>
    /// The opening before the schema has arrived. A tab needs one from the start, so it is written for
    /// the sample model, whose <c>Employee</c> it names.
    /// </summary>
    public const string Default = "Query.Employee.Where(_ => _.";

    /// <summary>
    /// The opening for this schema: <see cref="Default"/> where it has an <c>Employee</c> source, else the
    /// same over its first source, so another model does not open on a source it lacks. Null where it
    /// has no source.
    /// </summary>
    public static string? For(ScryIntrospection introspection)
    {
        if (introspection.Sources.Any(_ => _.Name == "Employee"))
        {
            return Default;
        }

        if (introspection.Sources.Count == 0)
        {
            return null;
        }

        return $"Query.{introspection.Sources[0].Name}.Where(_ => _.";
    }
}
