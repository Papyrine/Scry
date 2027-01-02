using System.Text.Json.Serialization;

/// <summary>
/// Writes what a command says of a file it carries, which is all of the file that is in the command: its
/// name, its content type and, where it is known, its length. Reads it back for a command read from the
/// mailbox, as an upload with nothing to send.
/// </summary>
sealed class UploadConverter :
    JsonConverter<ScryUpload>
{
    public override ScryUpload Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var described = document.RootElement;
        if (described.ValueKind != JsonValueKind.Object ||
            !described.TryGetProperty("name", out var name) ||
            name.ValueKind != JsonValueKind.String ||
            !described.TryGetProperty("contentType", out var contentType) ||
            contentType.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A file is described by its name and its content type.");
        }

        long? length = null;
        if (described.TryGetProperty("length", out var said) &&
            said.ValueKind == JsonValueKind.Number)
        {
            length = said.GetInt64();
        }

        return ScryUpload.Described(name.GetString()!, contentType.GetString()!, length);
    }

    public override void Write(Utf8JsonWriter writer, ScryUpload value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("name", value.Name);
        writer.WriteString("contentType", value.ContentType);
        if (value.Length is { } length)
        {
            writer.WriteNumber("length", length);
        }

        writer.WriteEndObject();
    }
}
