/// <summary>
/// What a kept command's <see cref="ScryStoredCommand.Detail"/> holds: everything the server needs to
/// answer for the command later, on a node that never saw it.
/// </summary>
/// <remarks>
/// Names and text, never types: the command and its target are resolved against the model at the
/// moment they are used, so an entry outlives a deployment that renamed or removed either.
/// </remarks>
/// <param name="Request">The command as it arrived, for the audit trail's second entry and the disclosure audit.</param>
/// <param name="Target">The wire name of the source its target is a row of, or null where it has none.</param>
/// <param name="Keys">The target's key values as a JSON array, each written as a response writes it. Null where it has no target.</param>
/// <param name="DisclosureKey">The target's key as the disclosure audit records keys, where the audit is on.</param>
/// <param name="Carried">Whether a dispatcher carried it, rather than its being handled in the request that sent it.</param>
sealed record CommandDetail(CommandRequest Request, string? Target, [Json] string? Keys, [Json] string? DisclosureKey, bool Carried)
{
    public string Command => Request.Command;
}

/// <summary>What a kept command's <see cref="ScryStoredCommand.Outcome"/> holds: how it ended.</summary>
/// <param name="Receipt">The final receipt, without a schema stamp: whichever node tells it stamps it.</param>
/// <param name="Rows">The rows its handler said the result was made from, as the disclosure audit names rows.</param>
/// <param name="Failure">The real failure, for the audit trail, where the client was shown a fixed message.</param>
sealed record CommandOutcome(CommandReceipt Receipt, IReadOnlyList<ScryDisclosureEntity> Rows, string? Failure);

/// <summary>
/// Reads and writes what a store keeps of a command. Plain JSON, written by hand: the format is the
/// one thing two versions of the server, running side by side through a deployment, have to agree on.
/// </summary>
static class StoredCommands
{
    // Raised when a member's meaning changes. A reader refuses a format it does not know rather than
    // guess at it: the entry is then answered as one this server does not hold.
    const int format = 1;

    [return: Json]
    public static byte[] Write(CommandDetail detail)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("format"u8, format);
            json.WritePropertyName("request"u8);
            json.WriteRawValue(ScryJson.SerializeToUtf8(detail.Request), skipInputValidation: true);
            if (detail.Target is { } target)
            {
                json.WriteString("target"u8, target);
            }

            if (detail.Keys is { } keys)
            {
                json.WritePropertyName("keys"u8);
                json.WriteRawValue(keys, skipInputValidation: true);
            }

            if (detail.DisclosureKey is { } key)
            {
                json.WriteString("disclosureKey"u8, key);
            }

            json.WriteBoolean("carried"u8, detail.Carried);
            json.WriteEndObject();
        }

        return buffer.WrittenMemory.ToArray();
    }

    public static CommandDetail ReadDetail([Json] ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = Known(document);
        return new(
            ScryJson.DeserializeCommandRequest(Raw(root.GetProperty("request"u8))),
            Text(root, "target"u8),
            RawText(root, "keys"u8),
            Text(root, "disclosureKey"u8),
            root.GetProperty("carried"u8).GetBoolean());
    }

    // `by` names the attempt that wrote it, and is read by nobody: it is there so that no two attempts
    // write the same bytes, which is how a store tells the write that finished a command, made again
    // because its answer was lost, from another's.
    public static byte[] Write(CommandOutcome outcome, Guid by)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("format"u8, format);
            json.WriteString("by"u8, by);
            json.WritePropertyName("receipt"u8);
            json.WriteRawValue(
                ScryJson.SerializeToUtf8(
                    outcome.Receipt with
                    {
                        Stamp = null
                    }),
                skipInputValidation: true);
            if (outcome.Rows.Count > 0)
            {
                json.WriteStartArray("rows"u8);
                foreach (var row in outcome.Rows)
                {
                    json.WriteStartObject();
                    json.WriteString("source"u8, row.Source);
                    json.WriteString("key"u8, row.Key);
                    json.WriteString("via"u8, row.Via);
                    if (row.Version is { } version)
                    {
                        json.WriteString("version"u8, version);
                    }

                    json.WriteEndObject();
                }

                json.WriteEndArray();
            }

            if (outcome.Failure is { } failure)
            {
                json.WriteString("failure"u8, failure);
            }

            json.WriteEndObject();
        }

        return buffer.WrittenMemory.ToArray();
    }

    public static CommandOutcome ReadOutcome([Json] ReadOnlyMemory<byte> bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = Known(document);
        List<ScryDisclosureEntity> rows = [];
        if (root.TryGetProperty("rows"u8, out var listed))
        {
            foreach (var row in listed.EnumerateArray())
            {
                rows.Add(
                    new(Ordinal: 0, Slot: 0, row.GetProperty("source"u8).GetString()!, row.GetProperty("key"u8).GetString()!, row.GetProperty("via"u8).GetString()!)
                    {
                        Version = Text(row, "version"u8)
                    });
            }
        }

        return new(
            ScryJson.DeserializeReceipt(Raw(root.GetProperty("receipt"u8))),
            rows,
            Text(root, "failure"u8));
    }

    /// <summary>A kept command's key values as the wire carries them, or null where it has no target.</summary>
    public static IReadOnlyList<JsonElement>? Keys([Json] string? keys)
    {
        if (keys is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(keys);
        return [.. document.RootElement.EnumerateArray().Select(_ => _.Clone())];
    }

    static JsonElement Known(JsonDocument document)
    {
        var root = document.RootElement;
        if (root.GetProperty("format"u8).GetInt32() != format)
        {
            throw new NotSupportedException("A kept command is in a format this server does not read.");
        }

        return root;
    }

    [return: Json]
    static byte[] Raw(JsonElement element) =>
        Encoding.UTF8.GetBytes(element.GetRawText());

    [ReturnSyntax(Syntax.Any)]
    static string? Text(JsonElement owner, ReadOnlySpan<byte> name)
    {
        if (owner.TryGetProperty(name, out var value))
        {
            return value.GetString();
        }

        return null;
    }

    [return: Json]
    static string? RawText(JsonElement owner, ReadOnlySpan<byte> name)
    {
        if (owner.TryGetProperty(name, out var value))
        {
            return value.GetRawText();
        }

        return null;
    }
}
