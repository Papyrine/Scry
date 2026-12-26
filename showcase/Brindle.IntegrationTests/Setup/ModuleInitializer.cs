using System.Runtime.CompilerServices;

public static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        // Downloads the Chromium build on first run, so the browser tests work on a clean machine.
        VerifyPlaywright.Initialize(installPlaywright: true);

        // A screenshot is compared by how it looks and not byte for byte: the same page rasterises a
        // pixel or two differently from one machine to the next. Held much closer than the default
        // all the same. These are the pictures the docs show, and against the default a page that
        // had gained a whole chip in its Lens bar scored 0.994 and passed as the picture of itself.
        VerifierSettings.UseSsimForPng(0.999);
        VerifierSettings.InitializePlugins();
    }
}
