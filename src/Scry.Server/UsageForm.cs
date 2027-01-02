/// <summary>
/// One request as client usage keeps it: what it asked, with every value it carried taken out. Built
/// from the request and holding nothing of it, so no value reaches memory that outlives the request.
/// </summary>
/// <param name="Kind">What was sent.</param>
/// <param name="Shape">The request as JSON, its values and its filters taken out.</param>
/// <param name="Conditions">Each filter taken out of it, as JSON, with the place it goes back to.</param>
sealed record UsageForm(ScryUsageKind Kind, [Json] [property: Json] string Shape, IReadOnlyList<string> Conditions)
{
    static JsonTypeInfo<Node> nodeInfo = (JsonTypeInfo<Node>) ScryJson.Options.GetTypeInfo(typeof(Node));

    /// <summary>The rows the request asked for, where it named how many.</summary>
    public int Rows { get; init; }

    /// <summary>The values in the largest <c>Contains</c> set.</summary>
    public int InValues { get; init; }

    /// <summary>The expression nodes the request carried, its filters included.</summary>
    public int Nodes { get; init; }

    public static UsageForm Of(QueryRequest request)
    {
        var strip = new Strip();
        var shape = new QueryRequest(request.Version, request.Root, strip.Pipeline(request.Pipeline, outer: null));
        var measured = RequestBudget.Measure(request);
        return new(ScryUsageKind.Query, ScryJson.Serialize(shape), [.. strip.Conditions.Distinct(StringComparer.Ordinal)])
        {
            Rows = strip.Rows,
            InValues = measured.InValues,
            Nodes = measured.Nodes
        };
    }

    public static UsageForm Of(CommandRequest request)
    {
        // A payload is an object, or the command was refused before this was asked.
        var names = request.Payload
            .EnumerateObject()
            .Select(_ => _.Name)
            .Order(StringComparer.Ordinal);
        return Of(new SentCommand(request.Command, [.. names]));
    }

    public static UsageForm Of(SentCommand command) =>
        new(
            ScryUsageKind.Command,
            Write(json =>
            {
                json.WriteString("command"u8, command.Command);
                WriteNames(json, "properties"u8, command.Properties);
            }),
            []);

    /// <param name="request">The fetch.</param>
    /// <param name="keys">
    /// The names of the key members, in the order the request carries their values. Given apart because
    /// the request does not say: a key's values are positional.
    /// </param>
    public static UsageForm Of(AttachmentRequest request, IReadOnlyList<string> keys) =>
        new(
            ScryUsageKind.Attachment,
            Write(json =>
            {
                json.WriteString("source"u8, request.Root);
                json.WriteString("member"u8, request.Member);
                WriteNames(json, "keys"u8, keys);
            }),
            []);

    /// <summary>What a command's shape says was sent.</summary>
    public static SentCommand ReadCommand([Json] string shape)
    {
        using var document = JsonDocument.Parse(shape);
        var root = document.RootElement;
        return new(Text(root, "command"), Names(root, "properties"));
    }

    /// <summary>What an attachment's shape says was fetched.</summary>
    public static FetchedAttachment ReadAttachment([Json] string shape)
    {
        using var document = JsonDocument.Parse(shape);
        var root = document.RootElement;
        return new(Text(root, "source"), Text(root, "member"), Names(root, "keys"));
    }

    /// <summary>
    /// A shape with one of its conditions back where it was taken from: the query its client would
    /// send with that filter alone.
    /// </summary>
    public static QueryRequest Restore(QueryRequest shape, [Json] string condition)
    {
        using var document = JsonDocument.Parse(condition);
        var root = document.RootElement;
        if (!root.TryGetProperty("at", out var at) ||
            !root.TryGetProperty("where", out var where))
        {
            throw Unreadable();
        }

        List<int> place = [.. at.EnumerateArray().Select(_ => _.GetInt32())];
        var node = where.Deserialize(nodeInfo) ?? throw Unreadable();
        return shape with
        {
            Pipeline = Insert(shape.Pipeline, place, node)
        };
    }

    static IReadOnlyList<QueryOp> Insert(IReadOnlyList<QueryOp> pipeline, ReadOnlySpan<int> place, Node predicate)
    {
        if (place is not [var index, .. var rest] ||
            index < 0 ||
            index > pipeline.Count)
        {
            throw Unreadable();
        }

        var inserted = new List<QueryOp>(pipeline);
        if (rest.IsEmpty)
        {
            inserted.Insert(index, new WhereOp(predicate));
            return inserted;
        }

        if (index == pipeline.Count)
        {
            throw Unreadable();
        }

        inserted[index] = pipeline[index] switch
        {
            JoinOp join => join with {InnerOps = Insert(join.InnerOps ?? [], rest, predicate)},
            SetOp set => set with {OperandOps = Insert(set.OperandOps ?? [], rest, predicate)},
            _ => throw Unreadable()
        };
        return inserted;
    }

    static IReadOnlyList<QueryOp> Insert(IReadOnlyList<QueryOp> pipeline, List<int> place, Node predicate) =>
        Insert(pipeline, place.ToArray(), predicate);

    static JsonException Unreadable() =>
        new("A condition names a place its query does not have.");

    static string Text(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ??
        throw new JsonException($"Expected '{name}' to be a string.");

    static List<string> Names(JsonElement element, string name) =>
        [.. element.GetProperty(name).EnumerateArray().Select(_ => _.GetString() ?? throw new JsonException($"Expected '{name}' to hold strings."))];

    static void WriteNames(Utf8JsonWriter json, ReadOnlySpan<byte> property, IReadOnlyList<string> names)
    {
        json.WriteStartArray(property);
        foreach (var name in names)
        {
            json.WriteStringValue(name);
        }

        json.WriteEndArray();
    }

    [ReturnSyntax(Syntax.Json)]
    static string Write(Action<Utf8JsonWriter> body)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            body(json);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenMemory.Span);
    }

    // Copies a pipeline without its values and without its filters. Every operator, node and projection
    // value is named, and each hierarchy is closed, so one the wire gains does not compile here until
    // somebody has said what of it is a value.
    sealed class Strip
    {
        public List<string> Conditions { get; } = [];

        // The most rows one Take or page asked for, on either side of a join or a set operation: each
        // of them is held to MaxPageSize.
        public int Rows { get; private set; }

        // Where outer is given, this is the pipeline of a join's inner side or of a set operand, and
        // outer is the place of the operator that carries it.
        public IReadOnlyList<QueryOp> Pipeline(IReadOnlyList<QueryOp> pipeline, int? outer)
        {
            var kept = new List<QueryOp>(pipeline.Count);
            foreach (var op in pipeline)
            {
                if (op is WhereOp where)
                {
                    Split(where.Predicate, outer, kept.Count);
                    continue;
                }

                kept.Add(Operator(op, kept.Count));
            }

            return kept;
        }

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

            var stripped = Node(predicate);
            Conditions.Add(
                Write(json =>
                {
                    json.WriteStartArray("at"u8);
                    if (outer is { } carrier)
                    {
                        json.WriteNumberValue(carrier);
                    }

                    json.WriteNumberValue(index);
                    json.WriteEndArray();
                    json.WritePropertyName("where"u8);
                    JsonSerializer.Serialize(json, stripped, nodeInfo);
                }));
        }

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
                    Size = page.Size is { } size ? Asked(size) : null,
                    Cursor = null
                },
                // Their names and paths are the model's, and there is nothing else to them.
                OfTypeOp or SelectManyOp or DistinctOp or ReverseOp or IgnoreQueryFiltersOp => op
            };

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

        // As deep as the request, which the reader and then the validator have bounded.
        [return: NotNullIfNotNull(nameof(node))]
        Node? Node(Node? node) =>
            node switch
            {
                null => null,
                ConstNode constant => constant with {Value = null},
                BinaryNode binary => binary with
                {
                    Left = Node(binary.Left),
                    Right = Node(binary.Right)
                },
                UnaryNode unary => unary with {Operand = Node(unary.Operand)},
                CallNode {Function: KnownFunction.In} membership => membership with
                {
                    Target = Node(membership.Target),
                    Arguments = One(membership.Arguments)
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

        // A set of any size is one query, so one value stands for all of them: the first that has a
        // type, since a null beside typed values says nothing of what the set holds. A set of none is
        // left as it is, having no value to keep the type of.
        List<Node> One(IReadOnlyList<Node> values)
        {
            if (values.Count == 0)
            {
                return [];
            }

            var typed = values.FirstOrDefault(_ => _ is ConstNode {Tag: not ClrTypeTag.Null});
            return [Node(typed ?? values[0])];
        }
    }
}

/// <summary>A command as it was sent: its name, and the names of the properties its payload carried.</summary>
readonly record struct SentCommand(string Command, IReadOnlyList<string> Properties);

/// <summary>An attachment as it was fetched: its source, its member, and the names of the key it was asked for by.</summary>
readonly record struct FetchedAttachment(string Source, string Member, IReadOnlyList<string> Keys);
