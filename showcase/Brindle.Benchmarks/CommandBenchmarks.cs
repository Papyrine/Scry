/// <summary>
/// A command from send to outcome: bound, checked against its policy and its target, handled in
/// the request inside one transaction, and answered. Each one writes a note, so the claim it is
/// written on has more notes at the end of a run than at its start.
/// </summary>
[Config(typeof(BrindleConfig))]
public class CommandBenchmarks
{
    BenchApp app = null!;
    BenchDesk desk = null!;
    int claim;

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As("marcus");
        claim = await app.AssessingClaim(fullest: false);
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    [Benchmark]
    public async Task<bool> AddANote()
    {
        var outcome = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Called the customer back."});
        if (outcome.Status != ScryCommandStatus.Completed)
        {
            throw new InvalidOperationException($"The note was not written: {outcome.Status}.");
        }

        return true;
    }
}
