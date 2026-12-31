/// <summary>
/// Why each reflective read in this assembly is one a trimmed application survives. The assembly is
/// marked trimmable so that what an application never calls is dropped from its download; what it
/// reflects over is never its own, and these say whose it is to keep.
/// </summary>
static class Trimmed
{
    /// <summary>
    /// A query model, a projection's type, a command or a command's result: declared in the
    /// application, or generated into it. An application that trims its own assemblies keeps the
    /// members of the types it reads rows into and sends commands from, as it would for any serializer.
    /// </summary>
    public const string Model = "The type is the application's own: a query model, a projection, a command or its result. An application that trims its own assemblies keeps their members; this assembly cannot name them.";

    /// <summary>
    /// Asking a collection type for the <see cref="IEnumerable{T}"/> it implements. A trimmer drops an
    /// interface from a type only where nothing uses the type through it, and a collection a query is
    /// written over is used through this one.
    /// </summary>
    public const string Enumerable = "Only IEnumerable<T> is looked for, on a collection the query being translated is written over, which keeps it.";
}
