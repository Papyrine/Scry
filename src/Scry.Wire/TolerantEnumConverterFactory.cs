/// <summary>
/// Wraps <see cref="JsonStringEnumConverter"/> for every enum, byte-identical on write and on every
/// successful read. On an unrecognised value name it consults <see cref="EnumAliasScope"/>: inside a
/// payload read, the name is resolved through the response's enum aliases to a previous name this
/// client's enum does have; failing that it reports a stale client instead of a bare JsonException.
/// Outside a payload the original exception propagates, so request parsing keeps failing closed.
/// </summary>
sealed class TolerantEnumConverterFactory :
    JsonConverterFactory
{
    // Integers stay readable: a payload carries a computed value as its number (a day of the week read
    // as an int) and a batch entry its status. A request's enums are checked for range by the
    // validator instead, which is where an undefined value is a rejection rather than a fault.
    static JsonStringEnumConverter inner = new();

    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsEnum;

    // Made by reflection because the enum is whatever the consumer's model declares. The dependency
    // keeps the converter's constructor in a trimmed application, which is all the reflection reaches,
    // and an enum needs no constructor of its own to be read.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(TolerantEnumConverter<>))]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "The converter is kept by the DynamicDependency above; its argument is an enum, which needs nothing kept.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "The argument is an enum: the constructor the struct constraint asks for is one every value type has.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "The converter's constructors are kept by the DynamicDependency above.")]
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(
            typeof(TolerantEnumConverter<>).MakeGenericType(typeToConvert),
            inner.CreateConverter(typeToConvert, options))!;

    sealed class TolerantEnumConverter<T>(JsonConverter innerConverter) :
        JsonConverter<T>
        where T : struct, Enum
    {
        JsonConverter<T> inner = (JsonConverter<T>)innerConverter;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            // A number is read as the built-in converter reads it; a name is read here, exactly as
            // spelled. The built-in read matches names case-insensitively, which would make "equal"
            // and "Equal" two byte-strings for one query — and the ETag, the URL, and the audit
            // fingerprint are all over the bytes. A name is part of the wire contract, so one spelling.
            if (reader.TokenType != JsonTokenType.String)
            {
                return inner.Read(ref reader, typeToConvert, options);
            }

            var name = reader.GetString()!;
            if (TryName(name, out var exact))
            {
                return exact;
            }

            // A code from a server newer than this client is one it cannot act on, and is read as
            // that. Failing the read would lose the error's own words, and inside a batch every
            // other entry's answer with them.
            if (typeof(T) == typeof(ScryErrorCode))
            {
                return default;
            }

            if (EnumAliasScope.Current is not { } aliases)
            {
                throw new JsonException($"'{name}' is not a value of enum '{typeToConvert.Name}'. Enum names are case-sensitive on the wire.");
            }

            foreach (var alias in aliases)
            {
                if (alias.EnumName != typeToConvert.Name ||
                    alias.ValueName != name)
                {
                    continue;
                }

                foreach (var previous in alias.PreviousNames)
                {
                    if (TryName(previous, out var value))
                    {
                        return value;
                    }
                }
            }

            throw new ScryStaleClientException(
                $"'{name}' is not a value of enum '{typeToConvert.Name}' in this client's generated model. The server's model has changed — regenerate the client, or reload the deployed app.");
        }

        // A declared name, exactly; for a flags enum, declared names joined as the writer joins them.
        // Enum.TryParse alone would also take a number in a string, padding, and any join — each a
        // second spelling of one value, which the bytes everything keys off cannot have.
        static bool TryName(string name, out T value)
        {
            if (Enum.IsDefined(typeof(T), name))
            {
                value = Enum.Parse<T>(name);
                return true;
            }

            value = default;
            if (!typeof(T).IsDefined(typeof(FlagsAttribute), false))
            {
                return false;
            }

            foreach (var part in name.Split(", "))
            {
                if (!Enum.IsDefined(typeof(T), part))
                {
                    return false;
                }
            }

            return Enum.TryParse(name, ignoreCase: false, out value);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            inner.Write(writer, value, options);
    }
}
