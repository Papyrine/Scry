public static class ModuleInitializer
{
    // Blazor's component boundary marker, and the indentation after it. It says nothing about what
    // was rendered, and there is one per binding.
    static readonly Regex componentMarkers = new("<!--!-->\\s*", RegexOptions.Compiled);

    [ModuleInitializer]
    public static void Init()
    {
        // The markup alone. With the component beside it a snapshot would walk every service a page
        // injects, and a Scry query refuses to be enumerated.
        VerifyBunit.Initialize(excludeComponent: true);
        VerifierSettings.AddScrubber("html", Scrub);
        VerifierSettings.InitializePlugins();

        // Scry's own: cursors and schema stamps, which a snapshot can assert nothing useful about.
        SnapshotScrubbers.Register();
    }

    static void Scrub(StringBuilder builder)
    {
        var scrubbed = componentMarkers.Replace(builder.ToString(), "");
        builder.Clear();
        builder.Append(scrubbed);
    }
}
