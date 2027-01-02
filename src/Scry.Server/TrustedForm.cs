/// <summary>
/// One query as the trusted list compares it: what client usage keeps of it, less what two requests
/// written by one line of a client's code may differ in.
/// </summary>
/// <param name="Shape">The query without its values and its filters.</param>
/// <param name="Conditions">Each filter, in the order it was sent.</param>
/// <remarks>
/// A query being asked and one read from the list both come through here, so what one of them leaves
/// out the other does too.
/// </remarks>
sealed record TrustedForm(TrustedText Shape, IReadOnlyList<TrustedText> Conditions)
{
    public static TrustedForm Of(QueryRequest request)
    {
        var strip = new Strip();
        return new(strip.Shape(request), strip.Filters);
    }

    /// <summary>
    /// The shape without its orderings: what the conditions of a query are pooled by, so that a filter
    /// recorded under one ordering is known under each of them.
    /// </summary>
    [ReturnSyntax(Syntax.Json)]
    public static string Unordered(QueryRequest request) =>
        new Strip(ordered: false).Shape(request).Text;

    sealed class Strip(bool ordered = true) :
        QueryStrip
    {
        // Which constant of the text being written each null is, by its place among them: a null is
        // told apart from a value, and one text is compared with another without regard to either.
        List<int> nulls = [];
        int constants;

        static ConstNode any = new(null, ClrTypeTag.Null);

        public List<TrustedText> Filters { get; } = [];

        // The version is left out by being the same one always. Whether this server speaks the one
        // that was sent has been settled by then.
        public TrustedText Shape(QueryRequest request)
        {
            var pipeline = Pipeline(request.Pipeline);
            return new(ScryJson.Serialize(new QueryRequest(WireFormat.Version, request.Root, pipeline)), nulls);
        }

        // A filter that stood before an ordering and one that stood after it ask one thing.
        protected override int Place(List<QueryOp> before) =>
            before.Count(_ => !IsOrdering(_));

        protected override bool Keeps(QueryOp op) =>
            ordered ||
            !IsOrdering(op);

        static bool IsOrdering(QueryOp op) =>
            op is OrderByOp or ThenByOp;

        // Counted from its own start, since each filter is looked up by itself.
        protected override void Condition(Node predicate, int? outer, int index)
        {
            var (shapeNulls, shapeConstants) = (nulls, constants);
            nulls = [];
            constants = 0;
            var condition = new StrippedCondition(outer, index, Node(predicate));
            Filters.Add(new(UsageForm.Write(condition.Write), nulls));
            (nulls, constants) = (shapeNulls, shapeConstants);
        }

        // The type goes: the same value is sent as one type where the compiler folded it and as
        // another where a variable held it.
        protected override Node Constant(ConstNode constant)
        {
            if (constant.Tag == ClrTypeTag.Null)
            {
                nulls.Add(constants);
            }

            constants++;
            return any;
        }

        // However many there are, none included. One that is not a constant is no value, and the
        // validator refuses it: it is left standing, so that no list has it either.
        protected override IReadOnlyList<Node> Values(IReadOnlyList<Node> values) =>
            [.. values.Where(_ => _ is not ConstNode).Select(_ => Node(_))];

        // A page with no size asks for the server's own.
        protected override int? PageSize(int? size) =>
            null;
    }
}

/// <summary>A shape or a condition as text, with the places in it where a null stood.</summary>
/// <param name="Text">The JSON, a null and a value written alike.</param>
/// <param name="Nulls">Which of its constants were null, in order, counted from nought.</param>
readonly record struct TrustedText([Json] [property: Json] string Text, IReadOnlyList<int> Nulls);
