/// <summary>
/// The member paths whose values a request sends back to its client, as opposed to those it only
/// filters, orders or computes by. What a client reads is the only thing a value it has no name for can
/// go wrong in.
/// </summary>
static class ReturnedPaths
{
    /// <summary>
    /// The paths, as the lists the request holds: a member filtered by and returned is two lists, and
    /// only the second is here.
    /// </summary>
    public static HashSet<object> Of(QueryRequest request)
    {
        var walk = new Walk();
        walk.Pipeline(request.Pipeline);
        return walk.Paths;
    }

    sealed class Walk
    {
        IReadOnlyList<Node> groupKeys = [];

        public HashSet<object> Paths { get; } = new(ReferenceEqualityComparer.Instance);

        public void Pipeline(IReadOnlyList<QueryOp> pipeline)
        {
            foreach (var op in pipeline)
            {
                switch (op)
                {
                    case GroupByOp groupBy:
                        groupKeys = groupBy.Keys;
                        break;

                    case SelectOp select:
                        Projection(select.Projection);
                        break;

                    case SetOp set:
                        Projection(set.Projection);
                        break;

                    case JoinOp join:
                        foreach (var member in join.Result)
                        {
                            if (member.Aggregate is { } folded)
                            {
                                Result(folded);
                                continue;
                            }

                            Paths.Add(member.Path);
                        }

                        break;

                    case AggregateOp {Function: AggregateFn.Min or AggregateFn.Max} aggregate:
                        Result(aggregate.Selector);
                        break;
                }
            }
        }

        void Projection(Projection projection)
        {
            foreach (var member in projection.Members)
            {
                switch (member.Value)
                {
                    case NodeValue value:
                        Result(value.Node);
                        break;

                    case NestedValue nested:
                        Projection(nested.Projection);
                        break;

                    case CollectionValue collection:
                        // A collection of values is what its path reads.
                        Paths.Add(collection.Path);
                        if (collection.Selector is { } selector)
                        {
                            Result(selector);
                        }

                        if (collection.Projection is { } elements)
                        {
                            Projection(elements);
                        }

                        break;
                }
            }
        }

        // What an expression answers with a member's own value: the member, or whatever picks one value
        // out of several. Everything else computes something new from it.
        void Result(Node node)
        {
            switch (node)
            {
                case MemberNode member:
                    Paths.Add(member.Path);

                    // Over a group this names one of its keys, which was resolved where the query grouped.
                    foreach (var key in groupKeys.OfType<MemberNode>())
                    {
                        if (key.Path.SequenceEqual(member.Path, StringComparer.Ordinal))
                        {
                            Paths.Add(key.Path);
                        }
                    }

                    break;

                case GroupKeyNode key when key.Index >= 0 && key.Index < groupKeys.Count:
                    Result(groupKeys[key.Index]);
                    break;

                case ConditionalNode conditional:
                    Result(conditional.IfTrue);
                    Result(conditional.IfFalse);
                    break;

                case BinaryNode {Op: BinaryOp.Coalesce} coalesce:
                    Result(coalesce.Left);
                    Result(coalesce.Right);
                    break;

                case CollateNode collate:
                    Result(collate.Target);
                    break;

                case AggregateNode {Function: AggregateFn.Min or AggregateFn.Max, Selector: { } selector}:
                    Result(selector);
                    break;

                case SubqueryNode {Function: SubqueryFn.Min or SubqueryFn.Max, Selector: { } selector} subquery:
                    Paths.Add(subquery.Path);
                    Result(selector);
                    break;
            }
        }
    }
}
