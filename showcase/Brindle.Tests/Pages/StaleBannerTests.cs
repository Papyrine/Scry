using Brindle.Web.Layout;
using Scry.Linq;

/// <summary>
/// The banner that says a newer version of the app is there to be loaded, rendered over a client
/// asking the real API. Every answer carries the server's stamp of its model, and the banner is
/// what the app makes of one that is not its own.
/// </summary>
public class StaleBannerTests
{
    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    [Test]
    public async Task NothingIsShownWhileTheAppIsTheOneTheServerDescribes()
    {
        await using var context = await PageHost.SignedIn("priya");
        var query = context.Services.GetRequiredService<ScryQuery>();
        var client = context.Services.GetRequiredService<ScryClient>();
        var banner = context.Render<StaleBanner>();

        await query.Regions().ToListAsync();

        // Asked and answered, so the server's stamp has been read, and it is this client's own.
        await Assert.That(client.ServerSchemaStamp).IsEqualTo(ScryQuery.SchemaStamp);
        await Assert.That(client.SchemaStale).IsFalse();
        await Assert.That(banner.FindAll("[data-testid='stale']").Count).IsEqualTo(0);
    }

    [Test]
    public async Task AnAppOlderThanItsServerSaysSoAfterTheNextAnswer()
    {
        await using var context = await PageHost.SignedIn("priya");

        // The entry point first: making it is what gives the client its stamp, and it would
        // write over the one set below.
        var query = context.Services.GetRequiredService<ScryQuery>();
        var client = context.Services.GetRequiredService<ScryClient>();
        var banner = context.Render<StaleBanner>();
        await Assert.That(banner.FindAll("[data-testid='stale']").Count).IsEqualTo(0);

        // A page left open across a deployment: generated against a model the server no longer has.
        client.SchemaStamp = "an-older-release";

        // What it asks is still answered.
        var regions = await query.Regions().ToListAsync();
        await Assert.That(regions.Count).IsGreaterThan(0);

        // The banner is told on the thread that read the answer, and draws on the renderer's.
        await banner.WaitForStateAsync(() => banner.FindAll("[data-testid='stale']").Count == 1, patience);

        var shown = banner.Find("[data-testid='stale']");
        await Assert.That(shown.GetAttribute("role")).IsEqualTo("alert");
        await Assert.That(shown.TextContent).Contains("Brindle has been updated since this page was opened.");
        await Assert.That(banner.Find("[data-testid='stale-reload']").TextContent).IsEqualTo("Reload");
    }

    [Test]
    public async Task AnAppAlreadyKnownToBeOlderSaysSoAtOnce()
    {
        await using var context = await PageHost.SignedIn("priya");
        var query = context.Services.GetRequiredService<ScryQuery>();
        var client = context.Services.GetRequiredService<ScryClient>();
        client.SchemaStamp = "an-older-release";
        await query.Regions().ToListAsync();

        // The client says it once, and that was before anything was listening.
        var banner = context.Render<StaleBanner>();

        await Assert.That(banner.FindAll("[data-testid='stale']").Count).IsEqualTo(1);
    }
}
