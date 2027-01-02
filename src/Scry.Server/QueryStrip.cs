/// <summary>
/// Copies a pipeline without its values and without its filters. Every operator, node and projection
/// value is named, and each hierarchy is closed, so one the wire gains does not compile here until
/// somebody has said what of it is a value.
/// </summary>
/// <remarks>
/// <para>
/// This is the form client usage keeps. What the trusted list compares is the same walk with the
/// members a subclass may change, so that a place the one knows of is never missing from the other.
/// </para>
/// <para>
/// It takes any request the wire's reader accepts and not only one the validator has passed, since the
/// trusted list asks before the validator does. What bounds it is what was read already: it is one
/// walk, as deep as the reader lets JSON be.
/// </para>
/// </remarks>
class QueryStrip
{
    public List<StrippedCondition> Conditions { get; } = [];

    // The most rows one Take or page asked for, on either side of a join or a set operation: each
    // of them is held to MaxPageSize.
    public int Rows { get; private set; }

    public IReadOnlyList<QueryOp> Pipeline(IReadOnlyList<QueryOp> pipeline) =>
        Pipeline(pipeline, outer: null);

    // Where outer is given, this is the pipeline of a join's inner side or of a set operand, and
    // outer is the place of the operator that carries it.
    List<QueryOp> Pipeline(IReadOnlyList<QueryOp> pipeline, int? outer)
    {
        var kept = new List<QueryOp>(pipeline.Count);
        foreach (var op in pipeline)
        {
            if (op is WhereOp where)
            {
                Split(where.Predicate, outer, Place(kept));
                continue;
            }

            if (Keeps(op))
            {
                kept.Add(Operator(op, Place(kept)));
            }
        }

        return kept;
    }

    /// <summary>Whether an operator that is not a filter is written.</summary>
    protected virtual bool Keeps(QueryOp op) =>
        true;

    /// <summary>Where the next operator stands among those before it.</summary>
    protected virtual int Place(List<QueryOp> before) =>
        before.Count;

    // A side left with nothing but the filters it had is written without the list: the validator
    // refuses an empty one.
    IReadOnlyList<QueryOp>? Side(IReadOnlyList<QueryOp>? pipeline, int outer)
    {
        if (pipeline is null)
        {
            return null;
        }

        var kept = Pipeline(pipeline, outer);
        if (kept.Count == 0)
        {
            return null;
        }

        return kept;
    }

    // At the top-level && alone: each side of one narrows the rows by itself, which neither side of
    // an || does.
    void Split(Node predicate, int? outer, int index)
    {
        while (predicate is BinaryNode {Op: BinaryOp.AndAlso} both)
        {
            Split(both.Left, outer, index);
            predicate = both.Right;
        }

        Condition(predicate, outer, index);
    }

    /// <summary>Takes one filter out.</summary>
    protected virtual void Condition(Node predicate, int? outer, int index) =>
        Conditions.Add(new(outer, index, Node(predicate)));

    QueryOp Operator(QueryOp op, int index) =>
        op switch
        {
            WhereOp where => where with {Predicate = Node(where.Predicate)},
            OrderByOp orderBy => orderBy with {Key = Node(orderBy.Key)},
            ThenByOp thenBy => thenBy with {Key = Node(thenBy.Key)},
            SkipOp skip => skip with {Count = 0},
            TakeOp take => take with {Count = Asked(take.Count)},
            SelectOp select => select with {Projection = Projection(select.Projection)},
            GroupByOp groupBy => groupBy with {Keys = Each(groupBy.Keys)},
            JoinOp join => join with
            {
                OuterKey = Node(join.OuterKey),
                InnerKey = Node(join.InnerKey),
                Result = [.. join.Result.Select(_ => _ with {Aggregate = Aggregate(_.Aggregate)})],
                InnerOps = Side(join.InnerOps, index)
            },
            SetOp set => set with
            {
                Projection = Projection(set.Projection),
                OperandOps = Side(set.OperandOps, index)
            },
            CountOp count => count with {Predicate = Node(count.Predicate)},
            LongCountOp longCount => longCount with {Predicate = Node(longCount.Predicate)},
            AnyOp any => any with {Predicate = Node(any.Predicate)},
            AllOp all => all with {Predicate = Node(all.Predicate)},
            FirstOp first => first with {Predicate = Node(first.Predicate)},
            SingleOp single => single with {Predicate = Node(single.Predicate)},
            LastOp last => last with {Predicate = Node(last.Predicate)},
            AggregateOp aggregate => aggregate with {Selector = Node(aggregate.Selector)},
            // A cursor is a place in one reading of the list, and a later page is the same query.
            PageOp page => page with
            {
                Size = PageSize(page.Size),
                Cursor = null
            },
            // Their names and paths are the model's, and there is nothing else to them.
            OfTypeOp or SelectManyOp or DistinctOp or ReverseOp or IgnoreQueryFiltersOp => op
        };

    /// <summary>What stands for the size a page asked for, where it asked for one.</summary>
    protected virtual int? PageSize(int? size) =>
        size is { } asked ? Asked(asked) : null;

    // Nought says that there was one, and is a count every limit allows.
    int Asked(int count)
    {
        Rows = Math.Max(Rows, count);
        return 0;
    }

    Projection Projection(Projection projection) =>
        projection with
        {
            Members = [.. projection.Members.Select(_ => _ with {Value = Value(_.Value)})]
        };

    ProjectionValue Value(ProjectionValue value) =>
        value switch
        {
            NodeValue node => node with {Node = Node(node.Node)},
            NestedValue nested => nested with {Projection = Projection(nested.Projection)},
            CollectionValue collection => collection with
            {
                Predicate = Node(collection.Predicate),
                Selector = Node(collection.Selector),
                Projection = collection.Projection is { } projection ? Projection(projection) : null
            }
        };

    List<Node> Each(IReadOnlyList<Node> nodes) =>
        [.. nodes.Select(_ => Node(_))];

    [return: NotNullIfNotNull(nameof(aggregate))]
    AggregateNode? Aggregate(AggregateNode? aggregate) =>
        aggregate is null
            ? null
            : aggregate with
            {
                Selector = Node(aggregate.Selector),
                Predicate = Node(aggregate.Predicate),
                // Empty in place of gone, since the validator refuses a join with none.
                Separator = aggregate.Separator is null ? null : ""
            };

    // As deep as the request, which the reader has bounded.
    [return: NotNullIfNotNull(nameof(node))]
    protected Node? Node(Node? node) =>
        node switch
        {
            null => null,
            ConstNode constant => Constant(constant),
            BinaryNode binary => binary with
            {
                Left = Node(binary.Left),
                Right = Node(binary.Right)
            },
            UnaryNode unary => unary with {Operand = Node(unary.Operand)},
            CallNode {Function: KnownFunction.In} membership => membership with
            {
                Target = Node(membership.Target),
                Arguments = Values(membership.Arguments)
            },
            CallNode call => call with
            {
                Target = Node(call.Target),
                Arguments = Each(call.Arguments)
            },
            ConditionalNode conditional => conditional with
            {
                Test = Node(conditional.Test),
                IfTrue = Node(conditional.IfTrue),
                IfFalse = Node(conditional.IfFalse)
            },
            SubqueryNode subquery => subquery with
            {
                Predicate = Node(subquery.Predicate),
                Selector = Node(subquery.Selector)
            },
            CollateNode collate => collate with {Target = Node(collate.Target)},
            InSourceNode inSource => inSource with
            {
                Value = Node(inSource.Value),
                Selector = Node(inSource.Selector),
                Predicate = Node(inSource.Predicate)
            },
            AggregateNode aggregate => Aggregate(aggregate),
            CompositeKeyNode composite => composite with {Parts = Each(composite.Parts)},
            MemberNode or ElementNode or GroupKeyNode => node
        };

    /// <summary>What stands for a constant: its type, which says a null from a value.</summary>
    protected virtual Node Constant(ConstNode constant) =>
        constant with {Value = null};

    /// <summary>
    /// What stands for the values of a <c>Contains</c>. A set of any size is one query, so one value
    /// stands for all of them: the first that has a type, since a null beside typed values says nothing
    /// of what the set holds. A set of none is left as it is, having no value to keep the type of.
    /// </summary>
    protected virtual IReadOnlyList<Node> Values(IReadOnlyList<Node> values)
    {
        if (values.Count == 0)
        {
            return [];
        }

        var typed = values.FirstOrDefault(_ => _ is ConstNode {Tag: not ClrTypeTag.Null});
        return [Node(typed ?? values[0])];
    }
}

/// <summary>A filter as <see cref="QueryStrip"/> took it out of a query, with the place it was taken from.</summary>
/// <param name="Outer">
/// The place of the join or the set operation whose side it was taken from. Null where it was the query's own.
/// </param>
/// <param name="Index">How many operators stood before it there, filters not counted.</param>
/// <param name="Where">The filter, without its values.</param>
readonly record struct StrippedCondition(int? Outer, int Index, Node Where)
{
    static JsonTypeInfo<Node> nodeInfo = (JsonTypeInfo<Node>) ScryJson.Options.GetTypeInfo(typeof(Node));

    public void Write(Utf8JsonWriter json)
    {
        json.WriteStartArray("at"u8);
        if (Outer is { } outer)
        {
            json.WriteNumberValue(outer);
        }

        json.WriteNumberValue(Index);
        json.WriteEndArray();
        json.WritePropertyName("where"u8);
        JsonSerializer.Serialize(json, Where, nodeInfo);
    }
}
