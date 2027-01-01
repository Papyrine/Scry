/// <summary>
/// A claim's page: twelve queries. Sent as the page sends them, eleven in one request and the one no
/// cache may keep beside it, and sent one at a time, which is what the page would cost without a batch.
/// </summary>
[Config(typeof(BrindleConfig))]
public class ClaimFileBenchmarks
{
    const int most = 100;

    BenchApp app = null!;
    BenchDesk desk = null!;
    int claim;

    [GlobalSetup]
    public async Task Setup()
    {
        app = await BenchApp.Start();
        desk = await app.As("marcus");

        // The claim being assessed with the most written on it: a file worth the reading.
        claim = await app.AssessingClaim(fullest: true);
    }

    [GlobalCleanup]
    public ValueTask Cleanup() =>
        app.DisposeAsync();

    [Benchmark(Baseline = true)]
    public Task<ClaimFile?> OneRoundTrip() =>
        desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All);

    [Benchmark]
    public async Task<int> ARequestEach()
    {
        var query = desk.Query;
        var detail = await query.ClaimById(claim).SingleOrDefaultAsync();
        var actions = await query.ActionsOn(claim).SingleOrDefaultAsync();
        var policy = await query.PolicyOf(claim).SingleOrDefaultAsync();
        var customer = await query.CustomerOf(claim).SingleOrDefaultAsync();
        var identity = await query.IdentityOf(claim).SingleOrDefaultAsync();
        var notes = await query.NotesOn(claim).Take(most).ToListAsync();
        var documents = await query.DocumentsOn(claim).Take(most).ToListAsync();
        var payments = await query.PaymentsOn(claim).Take(most).ToListAsync();
        var jobs = await query.JobsOn(claim).Take(most).ToListAsync();
        var thirdParties = await query.ThirdPartiesOn(claim).Take(most).ToListAsync();
        var witnesses = await query.WitnessesOn(claim).Take(most).ToListAsync();
        var claimants = await query.ClaimantsOn(claim).Take(most).ToListAsync();
        GC.KeepAlive((detail, actions, policy, customer, identity));
        return notes.Count + documents.Count + payments.Count + jobs.Count + thirdParties.Count + witnesses.Count + claimants.Count;
    }
}
