/// <summary>
/// Queries held open: the server answers once, and again whenever the answer changes. Each test
/// reads the answers as a stream, one at a time, so that it can say which write produced which.
/// An application of its own, since every test here writes.
/// </summary>
[NotInParallel(nameof(LiveTests))]
public class LiveTests
{
    static readonly Lazy<Task<BrindleApp>> live = new(async () => Stories.Remember(await BrindleApp.Start("Live")));

    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    // begin-snippet: brindleLiveTest
    [Test]
    public async Task AClaimHeldOpenIsToldOfANoteAddedByAnotherDesk()
    {
        var app = await live.Value;
        var claim = Stories.Kitchen(app);

        // Priya has the claim open. The first answer is what a query asked once would have got.
        var reading = await app.As("priya");
        await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
        var first = await Next(answers);

        // Somebody else writes on the file.
        var writing = await app.As("marcus");
        await writing.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang about the kitchen units."});

        // Nothing asked again: the server ran her query for her, found the answer had changed,
        // and sent it.
        var second = await Next(answers);
        await Assert.That(second!.Notes).IsEqualTo(first!.Notes + 1);
    }
    // end-snippet

    // begin-snippet: brindleLivePolicyTest
    [Test]
    public async Task ALiveQuerySaysNothingOfWhatItsCallerMayNotRead()
    {
        var app = await live.Value;
        var claim = Stories.Roof(app);

        // The same query, held open by an adjuster and by a fraud analyst, who may read legal advice.
        var adjuster = await app.As("priya");
        var analyst = await app.As("dana");
        await using var hers = adjuster.Query.ClaimNow(claim).GetAsyncEnumerator();
        await using var theirs = analyst.Query.ClaimNow(claim).GetAsyncEnumerator();
        var before = await Next(hers);
        var seen = await Next(theirs);

        var supervisor = await app.As("marcus");
        await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Counsel advises settling.", Privileged = true});

        // The analyst is told there is one more note.
        var told = await Next(theirs);
        await Assert.That(told!.Notes).IsEqualTo(seen!.Notes + 1);

        // The adjuster's query ran again too, through her row policies, and came to the answer
        // she already had. So she was sent nothing: not the note, and not that there was one.
        var next = hers.MoveNextAsync().AsTask();
        await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(3)));
        await Assert.That(next.IsCompleted).IsFalse();

        // The next thing she is sent is the next thing she may read.
        await supervisor.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Roofer booked for Thursday."});
        await next.WaitAsync(patience);
        await Assert.That(hers.Current!.Notes).IsEqualTo(before!.Notes + 1);
    }
    // end-snippet

    // begin-snippet: brindleLiveWorkerTest
    [Test]
    public async Task WorkDoneAfterTheRequestReachesAClaimHeldOpen()
    {
        var app = await live.Value;
        var claim = Stories.Burglary(app);
        var payment = Seeded.NewPayment(app, claim);
        var supervisor = await app.As("marcus");
        await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});

        var reading = await app.As("marcus");
        await using var answers = reading.Query.ClaimNow(claim).GetAsyncEnumerator();
        var first = await Next(answers);
        await Assert.That(first!.Issued).IsEqualTo(0);

        // Sent to the bank by finance, and done by the worker some time after the request ended.
        var finance = await app.As("felix");
        await finance.Query.Commands.IssuePayment(new() {Id = payment});

        // Nobody told the page. The worker saved, and the claim's pulse moved.
        var pulse = await Next(answers);
        while (pulse!.Issued == 0)
        {
            pulse = await Next(answers);
        }

        await Assert.That(pulse.Issued).IsEqualTo(1);
    }
    // end-snippet

    // begin-snippet: brindleLiveFreezeTest
    [Test]
    public async Task TheFreezeReachesEveryoneWithAPageOpen()
    {
        var app = await live.Value;
        var desk = await app.As("priya");
        await using var answers = desk.Query.FreezeNow().GetAsyncEnumerator();
        await Assert.That(await Next(answers)).IsNull();

        var finance = await app.As("felix");
        await finance.Query.Commands.StartFreeze(new() {Reason = "May's books are closing."});
        try
        {
            var frozen = await Next(answers);
            await Assert.That(frozen!.Reason).IsEqualTo("May's books are closing.");
            await Assert.That(frozen.StartedBy).IsEqualTo("Felix Hartmann");
        }
        finally
        {
            await finance.Query.Commands.EndFreeze(new());
        }

        await Assert.That(await Next(answers)).IsNull();
    }
    // end-snippet

    [Test]
    public async Task TheTopOfTheBoardIsHeldOpenForItsCallerOnly()
    {
        var app = await live.Value;

        // A customer's board is her own claims, held open or not.
        var customer = await app.As("harriet");
        await using var answers = customer.Query.BoardNow(new()).GetAsyncEnumerator();
        var hers = await Next(answers);
        var asked = await Scry.Linq.ScryQueryableExtensions.ToListAsync(customer.Query.Board(new()));

        await Assert.That(hers.Select(_ => _.Id)).IsEquivalentTo(asked.Select(_ => _.Id));
    }

    [Test]
    public async Task NobodyHoldsAQueryOpenWithoutSigningIn()
    {
        var app = await live.Value;
        using var anonymous = app.Anonymous();
        using var response = await anonymous.PostAsync($"{Routes.Query}/subscribe", new StringContent("{}", Encoding.UTF8, "application/json"));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // The client's address for the hub is a constant of its own, since no client references the API.
    [Test]
    public async Task TheHubIsWhereEveryClientLooksForIt() =>
        await Assert.That(Routes.Hub).IsEqualTo(ApiHost.HubRoute);

    static async Task<T> Next<T>(IAsyncEnumerator<T> answers)
    {
        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        return answers.Current;
    }
}
