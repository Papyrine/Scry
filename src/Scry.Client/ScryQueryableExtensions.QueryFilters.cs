namespace Scry.Linq;

// In this class rather than one of its own: the analyzer tells Scry's own operators from anything
// else by the type that declares them.
public static partial class ScryQueryableExtensions
{
    // begin-snippet: ignoreQueryFilters
    /// <summary>
    /// Reads the rows the server's query filters hide — the soft-deleted ones, typically — as well as
    /// the rest. Applies to the whole query wherever it is written, as EF Core's does: every source the
    /// query reads, every navigation it steps through.
    /// </summary>
    /// <remarks>
    /// The server lifts only the filters its host allows lifting, and only for the callers its host
    /// allows; any other caller's query is refused, as a 403, rather than answered without the hidden
    /// rows. Row policies are not query filters: they still apply. Written on the query itself, never on
    /// the inner side of a join, a set operation's operand or a membership test's source.
    /// </remarks>
    public static IQueryable<T> IgnoreQueryFilters<T>(this IQueryable<T> source) =>
        Scry(source).Provider.CreateQuery<T>(
            Expression.Call(
                null,
                new Func<IQueryable<T>, IQueryable<T>>(IgnoreQueryFilters).Method,
                source.Expression));
    // end-snippet
}
