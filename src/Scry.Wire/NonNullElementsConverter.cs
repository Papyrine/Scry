/// <summary>
/// Reads every <see cref="IReadOnlyList{T}"/> a request carries, refusing a null element.
/// <c>RespectNullableAnnotations</c> refuses a null where a member is declared to hold a value, but
/// says nothing about the elements of a collection, so <c>"pipeline": [null]</c> would otherwise
/// arrive as a list holding a null for the validator to dereference. Writing is byte-identical to the
/// serializer's own.
/// </summary>
sealed class NonNullElementsConverterFactory :
    JsonConverterFactory
{
    // The request vocabulary only. A response is the server's own, and a batch response's entries are
    // read with a range scope that needs the reader they arrived on rather than one scoped to a value.
    // Each with the converter made for it by name, not through MakeGenericType: a trimmed application
    // keeps what is named, and a constructor reached only by reflection is one it may drop.
    static Dictionary<Type, Func<JsonConverter>> elements = new()
    {
        [typeof(QueryOp)] = () => new NonNullElementsConverter<QueryOp>(),
        [typeof(Node)] = () => new NonNullElementsConverter<Node>(),
        [typeof(JoinMember)] = () => new NonNullElementsConverter<JoinMember>(),
        [typeof(ProjectionMember)] = () => new NonNullElementsConverter<ProjectionMember>(),
        [typeof(QueryRequest)] = () => new NonNullElementsConverter<QueryRequest>(),
        [typeof(AttachmentKey)] = () => new NonNullElementsConverter<AttachmentKey>()
    };

    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType &&
        typeToConvert.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) &&
        elements.ContainsKey(typeToConvert.GetGenericArguments()[0]);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        elements[typeToConvert.GetGenericArguments()[0]]();

    sealed class NonNullElementsConverter<T> :
        JsonConverter<IReadOnlyList<T>>
        where T : class
    {
        public override IReadOnlyList<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                throw new JsonException($"Expected an array of {typeof(T).Name}.");
            }

            // Asked of the options, which answer the wire's own types from the generated set: the
            // serializer's untyped entry points would have it reflect over T, which trimming cannot follow.
            var element = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
            var items = new List<T>();
            while (reader.Read() &&
                   reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType == JsonTokenType.Null)
                {
                    throw new JsonException($"An element of an array of {typeof(T).Name} cannot be null.");
                }

                items.Add(JsonSerializer.Deserialize(ref reader, element)!);
            }

            return items;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<T> value, JsonSerializerOptions options)
        {
            var element = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
            writer.WriteStartArray();
            foreach (var item in value)
            {
                JsonSerializer.Serialize(writer, item, element);
            }

            writer.WriteEndArray();
        }
    }
}
