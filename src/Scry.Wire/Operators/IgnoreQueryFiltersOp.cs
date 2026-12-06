namespace Scry;

/// <summary>
/// Asks for the rows the model's query filters hide — the soft-deleted ones, typically — as well as
/// the rest. Applies to the whole query, as EF Core's <c>IgnoreQueryFilters</c> does: every source it
/// reads, every navigation and every side. So it is written once, first in the outer pipeline, and
/// never on a join's inner side or a set operation's operand.
/// </summary>
/// <remarks>
/// A server lifts only the filters its host allows lifting, and only for the callers its host's
/// policy allows; it refuses the query otherwise, rather than answering it filtered. Row policies are
/// not query filters: they still apply.
/// </remarks>
public sealed record IgnoreQueryFiltersOp :
    QueryOp;
