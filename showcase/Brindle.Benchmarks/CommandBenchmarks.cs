/// <summary>
/// A command from send to outcome: bound, checked against its policy and its target, handled in
/// the request inside one transaction, and answered. Each one writes a note, and the run takes
/// them all away again when it ends: the database is kept between runs, and the dashboard's feed
/// of the newest notes would otherwise be reading through every note a run before had left.
/// </summary>
[Config(typeof(BrindleConfig))]
public class CommandBenchmarks
{
    const string text = "Called the customer back.";

    BenchApp app = null!;
    BenchDesk desk = null!;
    int claim;

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As("marcus");
        claim = await app.AssessingClaim(fullest: false);

        // And any a run that was stopped part way left behind.
        await app.RemoveNotes(claim, text);
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await app.RemoveNotes(claim, text);
        await app.DisposeAsync();
    }

    [Benchmark]
    public async Task<bool> AddANote()
    {
        var outcome = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = text});
        if (outcome.Status != ScryCommandStatus.Completed)
        {
            throw new InvalidOperationException($"The note was not written: {outcome.Status}.");
        }

        return true;
    }
}
