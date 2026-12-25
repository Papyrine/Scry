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
}
