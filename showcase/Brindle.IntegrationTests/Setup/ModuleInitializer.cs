using System.Runtime.CompilerServices;

public static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        // Downloads the Chromium build on first run, so the browser tests work on a clean machine.
        VerifyPlaywright.Initialize(installPlaywright: true);

        // A screenshot is compared by how it looks and not byte for byte: the same page rasterises a
        // pixel or two differently from one machine to the next.
        VerifierSettings.UseSsimForPng();
        VerifierSettings.InitializePlugins();
    }
}
