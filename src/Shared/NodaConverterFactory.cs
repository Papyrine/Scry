// Linked into Scry.Wire, whose options read and write every answer, and into Scry.Server, whose command
// binder reads a payload with options of its own.

/// <summary>
/// Reads and writes the NodaTime types <see cref="NodaTypes"/> lists as the text of
/// <see cref="NodaText"/>. Without it the serializer would write each as an object of its properties.
/// </summary>
sealed class NodaConverterFactory :
    JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        NodaTypes.Display(typeToConvert) is not null;

    // Made by reflection because this assembly does not reference NodaTime. The dependency keeps the
    // converter's constructor in a trimmed application, which is all the reflection reaches.
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicConstructors, typeof(NodaConverter<>))]
    [UnconditionalSuppressMessage("Trimming", "IL2055", Justification = "The converter is kept by the DynamicDependency above; its argument is a value type, which needs nothing kept.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "The argument is a value type: the constructor the struct constraint asks for is one every value type has.")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "The converter's constructors are kept by the DynamicDependency above.")]
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter) Activator.CreateInstance(typeof(NodaConverter<>).MakeGenericType(typeToConvert))!;

    sealed class NodaConverter<T> :
        JsonConverter<T>
        where T : struct
    {
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(NodaText.Write(value));

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected the text of a {typeof(T).Name}.");
            }

            var text = reader.GetString()!;
            try
            {
                return (T) NodaText.Read(text, typeof(T));
            }
            catch (FormatException exception)
            {
                throw new JsonException($"'{text}' is not a {typeof(T).Name}.", exception);
            }
        }
    }
}
