namespace Scry;

/// <summary>
/// Combines the pipeline with a second source. <see cref="Root"/> names that source exactly as a
/// request's own root does, so it is resolved — and <b>policy-filtered</b> — independently before the
/// two are combined, the same way a <see cref="JoinOp"/> resolves its second side.
/// </summary>
/// <remarks>
/// Both sides must produce the same shape, so this carries the second side's own projection: its
/// members are matched by name against the pipeline's <c>Select</c>, and the two must agree on the
/// type of each. Only a terminal may follow, because the combined rows have no single root left for a
/// later operator to read.
/// </remarks>
public sealed record SetOp(
    SetKind Kind,
    string Root,
    Projection Projection) :
    QueryOp
{
    /// <summary>
    /// The operand's own pipeline: filters, then an ordering bounded by Skip/Take. Absent where the
    /// operand is the whole source.
    /// </summary>
    public IReadOnlyList<QueryOp>? OperandOps { get; init; }
}
