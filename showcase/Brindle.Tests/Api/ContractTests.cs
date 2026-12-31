/// <summary>
/// The contract, approved. This snapshot is everything a client can ask of Brindle: every source,
/// every member, every limit. A change to the model that moves it shows up here as a diff to be read
/// and accepted, which is the review a contract change should get. See docs/contracts.md.
/// </summary>
public class ContractTests
{
    // begin-snippet: brindleContractTest
    [Test]
    public async Task TheSurfaceAClientCanAskOf()
    {
        var app = await SharedApp.Instance;
        var processor = app.Services.GetRequiredService<ScryProcessor>();

        await Verify(ContractText.Render(processor.Describe()));
    }
    // end-snippet

    /// <summary>
    /// The customer portal is generated from a description that Brindle.Api's build writes out of
    /// the model's DLL, with no server running. This holds that file to what a server says of
    /// itself, byte for byte: a limit set in <c>BrindleScry.Configure</c> and not said again in
    /// that build target would otherwise be a portal built against a model no node has.
    /// </summary>
    [Test]
    public async Task ThePortalIsBuiltFromWhatANodeSaysOfItself()
    {
        var app = await SharedApp.Instance;
        var processor = app.Services.GetRequiredService<ScryProcessor>();

        // .../showcase/Brindle.Tests/bin/<configuration>/<framework>/
        var written = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "brindle-portal", "scry.description.json"));

        await Assert.That(File.Exists(written)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(written)).IsEqualTo(ScryJson.Serialize(processor.Describe()));
    }
}
