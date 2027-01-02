public static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        VerifierSettings.AddExtraSettings(_ => _.OmitTrailingIndentSpace = true);
        VerifierSettings.InitializePlugins();

        // A database per fixture, each a copy of the template's files whose first login waits for the
        // attach. Several at once on a CI runner's disk can take longer than the default 15 seconds.
        LocalDbSettings.ConnectionBuilder(_ => _.ConnectTimeout = 300);
    }
}
