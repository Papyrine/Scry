public class LensTests
{
    static readonly Feature[] features = [Features.TypedQueries, Features.RowPolicies];

    // begin-snippet: brindleLensOff
    [Test]
    public async Task OffARegionIsItsContentAndNothingElse()
    {
        await using var context = await PageHost.SignedIn("priya");

        var region = context.Render<LensRegion>(
            _ => _
                .Add(region => region.Name, "Anything")
                .Add(region => region.Features, features)
                .AddChildContent("<p>inside</p>"));

        // Not "close to": identical. A page wrapped in regions measures and looks exactly as it
        // would without them, which is what lets the Lens be left in every page.
        region.MarkupMatches("<p>inside</p>");
    }
    // end-snippet

    [Test]
    public async Task OnItNamesItsFeatures()
    {
        await using var context = await PageHost.SignedIn("priya", lens: true);

        var region = context.Render<LensRegion>(
            _ => _
                .Add(region => region.Name, "Anything")
                .Add(region => region.Features, features)
                .AddChildContent("<p>inside</p>"));

        await Verify(region);
    }

    [Test]
    public async Task WhatAFeatureSaysEndsInALinkToItsDocs()
    {
        await using var context = await PageHost.SignedIn("priya");

        foreach (var feature in Features.All)
        {
            var text = context.Render<FeatureText>(_ => _.Add(text => text.Feature, feature));

            var link = text.Find("a");
            await Assert.That(link.GetAttribute("href")).IsEqualTo($"https://github.com/WebScry/Scry/blob/main/docs/{feature.Doc}");
            await Assert.That(link.GetAttribute("target")).IsEqualTo("_blank");
            await Assert.That(text.Nodes.Aggregate("", (said, node) => said + node.TextContent).Trim()).IsEqualTo($"{feature.Summary} docs");
        }
    }

    [Test]
    public async Task TogglingRedrawsEveryRegion()
    {
        await using var context = await PageHost.SignedIn("priya");
        var region = context.Render<LensRegion>(
            _ => _
                .Add(region => region.Name, "Anything")
                .Add(region => region.Features, features)
                .AddChildContent("<p>inside</p>"));
        var toggle = context.Render<LensToggle>();

        await toggle.Find("button").ClickAsync(new());

        await Assert.That(region.FindAll(".lens-region").Count).IsEqualTo(1);
        await Assert.That(toggle.Find("button").GetAttribute("aria-pressed")).IsEqualTo("true");
    }

    [Test]
    public async Task EveryFeatureHasAKeyOfItsOwnAndADocThatExists()
    {
        var docs = Path.Combine(Root(), "docs");

        await Assert.That(Features.All.Select(_ => _.Key).Distinct().Count()).IsEqualTo(Features.All.Count);
        foreach (var feature in Features.All)
        {
            await Assert.That(File.Exists(Path.Combine(docs, feature.Doc))).IsTrue();
        }
    }

    // The repository's root: the folder above showcase/, found from where this file was compiled.
    static string Root([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));
}
