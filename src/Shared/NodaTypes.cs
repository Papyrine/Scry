// Linked into Scry.Server, Scry.Client, Scry.Wire and Scry.SourceGenerator, so that everything that reads
// a model agrees on which NodaTime types a member may be typed as, with none of them referencing
// NodaTime: an application that does not use it gets no dependency from Scry.
//
// The list is closed, as BclEnums is, and for the same reason: the generator sees only a type reference
// and can only trust a name it was told about. A type is listed only if it has one text form that reads
// back as the same value, a column on every provider, and an equality the database and .NET agree on
// well enough to filter by. design/nodatime.md says why each of the others is not.
//
// A name is not enough by itself. The assembly has to be NodaTime's too, so a model's own type of the
// same name is never mistaken for one.

/// <summary>The NodaTime types a model member may be typed as.</summary>
static class NodaTypes
{
    const string library = "NodaTime";

    static HashSet<string> names =
    [
        "Instant",
        "LocalDate",
        "LocalTime",
        "LocalDateTime",
        "OffsetDateTime"
    ];

    /// <summary>
    /// How a listed type is spelled in generated code, fully qualified, or null for a type that is not
    /// listed. By name, for the generator, which has only a type reference and the name of the
    /// assembly it points at.
    /// </summary>
    public static string? Display(string space, string name, string? assembly)
    {
        if (space == library &&
            assembly == library &&
            names.Contains(name))
        {
            return $"global::{library}.{name}";
        }

        return null;
    }

    /// <summary>The same spelling, or null, of the type itself.</summary>
    public static string? Display(Type type)
    {
        // The namespace first, since this is asked of every type a query reads, and of few that pass.
        if (type.Namespace == library &&
            !type.IsNested)
        {
            return Display(library, type.Name, type.Assembly.GetName().Name);
        }

        return null;
    }

    /// <summary>Whether a type is one of the listed ones, or the nullable of one.</summary>
    public static bool Contains(Type type) =>
        Display(Nullable.GetUnderlyingType(type) ?? type) is not null;

    /// <summary>
    /// Whether two values of a listed type can be told apart as earlier and later. Every one but
    /// <c>OffsetDateTime</c>, which NodaTime gives no order: by moment and by wall clock are both
    /// reasonable, and it makes its caller say which.
    /// </summary>
    public static bool IsOrdered(Type type) =>
        (Nullable.GetUnderlyingType(type) ?? type).Name != "OffsetDateTime";
}
