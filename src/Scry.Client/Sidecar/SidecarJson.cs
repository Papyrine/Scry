/// <summary>Pretty-printing for the sidecar's request and response panes.</summary>
static class SidecarJson
{
    static JsonWriterOptions indented = new()
    {
        Indented = true
    };

    // Written by the document itself: the serializer's entry point for a value it has no generated
    // description of reflects, which a trimmed application cannot be promised.
    static string Indent(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, indented))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Re-serializes JSON with indentation for display. Anything that does not parse — a proxy's
    /// HTML error page, say — is shown as it arrived rather than hidden behind a failure.
    /// </summary>
    [return: Json]
    public static string Prettify(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Indent(document.RootElement);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    [return: Json]
    public static string Prettify(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8);
            using var document = JsonDocument.ParseValue(ref reader);
            return Indent(document.RootElement);
        }
        catch (JsonException)
        {
            return Encoding.UTF8.GetString(utf8);
        }
    }
}
