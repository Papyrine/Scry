/// <summary>
/// The one file client usage is carried in, between what recorded it and the test that checks it. It is
/// committed, so it is laid out to be read as a difference: everything in a fixed order, and one line
/// for each query, condition and member.
/// </summary>
static class UsageFile
{
    const int version = 1;

    public static JsonWriterOptions Layout { get; } = new()
    {
        Indented = true,
        // The same bytes on every machine, whatever it ends a line with.
        NewLine = "\n"
    };

    public static byte[] Write(ScryClientUsage usage)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer, Layout))
        {
            json.WriteStartObject();
            json.WriteNumber("version"u8, version);
            json.WriteStartArray("clients"u8);
            foreach (var client in usage.Clients)
            {
                WriteClient(json, client);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return [.. buffer.WrittenMemory.Span, (byte) '\n'];
    }

    static void WriteClient(Utf8JsonWriter json, ScryUsageClient client)
    {
        json.WriteStartObject();
        if (client.Release is { } release)
        {
            json.WriteString("release"u8, release);
        }

        json.WriteString("stamp"u8, client.Stamp);
        if (client.Incomplete)
        {
            json.WriteBoolean("incomplete"u8, true);
        }

        WriteShapes(json, "queries"u8, client.Shapes.Where(_ => _.Kind == ScryUsageKind.Query));
        WriteShapes(json, "commands"u8, client.Shapes.Where(_ => _.Kind == ScryUsageKind.Command));
        WriteShapes(json, "attachments"u8, client.Shapes.Where(_ => _.Kind == ScryUsageKind.Attachment));

        // Last, since it is the longest and the least often read.
        json.WritePropertyName("description"u8);
        using var description = JsonDocument.Parse(ScryJson.Serialize(client.Description));
        WriteReadably(json, description.RootElement);
        json.WriteEndObject();
    }

    public static void WriteShapes(Utf8JsonWriter json, ReadOnlySpan<byte> property, IEnumerable<ScryUsageShape> shapes)
    {
        json.WriteStartArray(property);
        foreach (var shape in shapes.OrderBy(_ => _.Shape, StringComparer.Ordinal))
        {
            json.WriteStartObject();
            json.WritePropertyName("sent"u8);
            json.WriteRawValue(shape.Shape);
            WriteNumber(json, "rows"u8, shape.Rows);
            WriteNumber(json, "inValues"u8, shape.InValues);
            WriteNumber(json, "nodes"u8, shape.Nodes);
            WriteSeen(json, shape.Seen);
            if (shape.Conditions.Count > 0)
            {
                json.WriteStartArray("conditions"u8);
                foreach (var condition in shape.Conditions.OrderBy(_ => _.Condition, StringComparer.Ordinal))
                {
                    json.WriteRawValue(Line(condition));
                }

                json.WriteEndArray();
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    // A condition is short, so what is known of it goes on the line with it.
    [ReturnSyntax(Syntax.Json)]
    static byte[] Line(ScryUsageCondition condition)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WritePropertyName("sent"u8);
            json.WriteRawValue(condition.Condition);
            WriteSeen(json, condition.Seen);
            json.WriteEndObject();
        }

        return buffer.WrittenMemory.ToArray();
    }

    static void WriteNumber(Utf8JsonWriter json, ReadOnlySpan<byte> property, long value)
    {
        if (value != 0)
        {
            json.WriteNumber(property, value);
        }
    }

    static void WriteSeen(Utf8JsonWriter json, ScryUsageSeen seen)
    {
        if (seen.First is { } first)
        {
            json.WriteString("first"u8, first.ToString("O", CultureInfo.InvariantCulture));
        }

        if (seen.Last is { } last)
        {
            json.WriteString("last"u8, last.ToString("O", CultureInfo.InvariantCulture));
        }

        WriteNumber(json, "count"u8, seen.Count);
    }

    // An object or a list that nests nothing is one line, so a member of the description is one.
    static void WriteReadably(Utf8JsonWriter json, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object when element.EnumerateObject().Any(_ => Nests(_.Value)):
                json.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    json.WritePropertyName(property.Name);
                    WriteReadably(json, property.Value);
                }

                json.WriteEndObject();
                break;

            case JsonValueKind.Array when element.EnumerateArray().Any(Nests):
                json.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteReadably(json, item);
                }

                json.WriteEndArray();
                break;

            default:
                json.WriteRawValue(Compact(element));
                break;
        }
    }

    static bool Nests(JsonElement element) =>
        element.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    // As the serializer writes it with nothing between its tokens, which is how a shape is told from
    // another: so a file somebody reformatted reads back as what was recorded.
    [ReturnSyntax(Syntax.Json)]
    static string Compact(JsonElement element) =>
        JsonSerializer.Serialize(element);

    public static ScryClientUsage Read([Json] string content, string path)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (TrustedFile.IsMarked(root))
            {
                throw new InvalidDataException(TrustedFile.NotUsage(path));
            }

            var written = root.GetProperty("version").GetInt32();
            if (written != version)
            {
                throw new InvalidDataException($"The client usage in '{path}' is version {written}, and this server reads version {version}.");
            }

            return new([.. root.GetProperty("clients").EnumerateArray().Select(ReadClient)]);
        }
        catch (Exception exception)
            when (IsUnreadable(exception))
        {
            throw new InvalidDataException($"'{path}' does not hold client usage that can be read: {exception.Message}", exception);
        }
    }

    /// <summary>Whether this is what reading a file says of one that holds something else.</summary>
    public static bool IsUnreadable(Exception exception) =>
        exception is
            JsonException or
            KeyNotFoundException or
            InvalidOperationException or
            FormatException or
            ScryWireException;

    static ScryUsageClient ReadClient(JsonElement element)
    {
        var description = ScryJson.DeserializeIntrospection(element.GetProperty("description").GetRawText());
        return new(
            description,
            [
                .. ReadShapes(element, "queries", ScryUsageKind.Query),
                .. ReadShapes(element, "commands", ScryUsageKind.Command),
                .. ReadShapes(element, "attachments", ScryUsageKind.Attachment)
            ])
        {
            Release = element.TryGetProperty("release", out var release) ? release.GetString() : null,
            Incomplete = element.TryGetProperty("incomplete", out var incomplete) && incomplete.GetBoolean()
        };
    }

    public static IEnumerable<ScryUsageShape> ReadShapes(JsonElement client, string property, ScryUsageKind kind)
    {
        foreach (var shape in client.GetProperty(property).EnumerateArray())
        {
            List<ScryUsageCondition> conditions = [];
            if (shape.TryGetProperty("conditions", out var listed))
            {
                conditions.AddRange(listed.EnumerateArray().Select(_ => new ScryUsageCondition(Compact(_.GetProperty("sent")), ReadSeen(_))));
            }

            yield return new(kind, Compact(shape.GetProperty("sent")), ReadSeen(shape))
            {
                Rows = (int) ReadNumber(shape, "rows"),
                InValues = (int) ReadNumber(shape, "inValues"),
                Nodes = (int) ReadNumber(shape, "nodes"),
                Conditions = conditions
            };
        }
    }

    static ScryUsageSeen ReadSeen(JsonElement element) =>
        new(ReadDay(element, "first"), ReadDay(element, "last"), ReadNumber(element, "count"));

    static long ReadNumber(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value))
        {
            return value.GetInt64();
        }

        return 0;
    }

    static Date? ReadDay(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value))
        {
            return Date.ParseExact(value.GetString()!, "O", CultureInfo.InvariantCulture);
        }

        return null;
    }
}
