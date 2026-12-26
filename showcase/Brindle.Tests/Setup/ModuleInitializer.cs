public static class ModuleInitializer
{
    // Blazor's component boundary marker, and the indentation after it. It says nothing about what
    // was rendered, and there is one per binding.
    static readonly Regex componentMarkers = new("<!--!-->\\s*", RegexOptions.Compiled);

    // A picture written into the page as a data address. That it is there is worth a line of a
    // snapshot, and its bytes are not: they are held by the tests that open them.
    static readonly Regex pictures = new("(data:[a-z]+/[a-z+.-]+;base64,)[A-Za-z0-9+/=]+", RegexOptions.Compiled);

    [ModuleInitializer]
    public static void Init()
    {
        // The markup alone. With the component beside it a snapshot would walk every service a page
        // injects, and a Scry query refuses to be enumerated.
        VerifyBunit.Initialize(excludeComponent: true);
        VerifierSettings.AddScrubber("html", Scrub);
        VerifierSettings.InitializePlugins();

        // Bytes, as how many there are.
        VerifierSettings.AddExtraSettings(_ => _.Converters.Add(new BytesConverter()));

        // Scry's own: cursors and schema stamps, which a snapshot can assert nothing useful about.
        SnapshotScrubbers.Register();
    }

    static void Scrub(StringBuilder builder)
    {
        var scrubbed = componentMarkers.Replace(builder.ToString(), "");
        scrubbed = pictures.Replace(scrubbed, "$1{picture}");
        builder.Clear();
        builder.Append(scrubbed);
    }
}

sealed class BytesConverter :
    WriteOnlyJsonConverter<byte[]>
{
    public override void Write(VerifyJsonWriter writer, byte[] value) =>
        writer.WriteValue($"{value.Length} bytes");
}
