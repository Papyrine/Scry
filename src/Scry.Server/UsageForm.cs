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
        var strip = new QueryStrip();
        var shape = Write(request, strip);
        var measured = RequestBudget.Measure(request);
        return new(ScryUsageKind.Query, shape, [.. strip.Conditions.Select(_ => Write(_.Write)).Distinct(StringComparer.Ordinal)])
        {
            Rows = strip.Rows,
            InValues = measured.InValues,
            Nodes = measured.Nodes
        };
    }

    /// <summary>A query's shape as the file spells it. Its filters are left in <paramref name="strip"/>.</summary>
    [ReturnSyntax(Syntax.Json)]
    public static string Write(QueryRequest request, QueryStrip strip) =>
        ScryJson.Serialize(new QueryRequest(request.Version, request.Root, strip.Pipeline(request.Pipeline)));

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
    public static string Write(Action<Utf8JsonWriter> body)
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
}

/// <summary>A command as it was sent: its name, and the names of the properties its payload carried.</summary>
readonly record struct SentCommand(string Command, IReadOnlyList<string> Properties);

/// <summary>An attachment as it was fetched: its source, its member, and the names of the key it was asked for by.</summary>
readonly record struct FetchedAttachment(string Source, string Member, IReadOnlyList<string> Keys);
