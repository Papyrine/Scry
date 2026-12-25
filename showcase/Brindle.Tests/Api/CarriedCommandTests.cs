using Microsoft.EntityFrameworkCore;
using PaymentStatus = Brindle.Model.PaymentStatus;

/// <summary>
/// The commands that outlast a request: the API checks them and hands them to Wolverine, and a
/// worker does the work. Here the worker is the API's own process and the queue is in memory; the
/// integration tests run the same handlers in a process of their own over SQL Server's queues.
/// </summary>
public class CarriedCommandTests
{
    static readonly Lazy<Task<BrindleApp>> carried = new(async () => Stories.Remember(await BrindleApp.Start("Carried")));

    // begin-snippet: brindleCarriedTest
    [Test]
    public async Task APaymentGoesToTheBankAfterTheRequestThatSentItHasEnded()
    {
        var app = await carried.Value;
        var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));
        var supervisor = await app.As("marcus");
        await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});

        // Finance, with a client that waits no time at all for slow work.
        var finance = await app.As("felix");
        finance.Scry.CommandWait = TimeSpan.FromMilliseconds(50);

        var outcome = await finance.Query.Commands.IssuePayment(new() {Id = payment});

        // Accepted, which is every check passed, and not yet done. It is listed as work in hand.
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);
        var listed = finance.Scry.PendingWork.Items.Single();
        await Assert.That(listed.Command).IsEqualTo(nameof(IssuePayment));

        // The same outcome object says how it ended, whenever that is.
        var ended = await outcome.Completion;
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

        await using var data = app.NewContext();
        var stored = await data.Payments.SingleAsync(_ => _.Id == payment);
        await Assert.That(stored.Status).IsEqualTo(PaymentStatus.Issued);
        await Assert.That(stored.Reference).IsEqualTo($"BACS-260601-{payment:000000}");
    }
    // end-snippet

    [Test]
    public async Task APaymentNotYetApprovedIsRefusedBeforeAnythingIsQueued()
    {
        // The row's reason is decided by the API, in the request. The worker never hears of it.
        var app = await carried.Value;
        var finance = await app.As("felix");
        var waiting = Seeded.NewPayment(app, Stories.Burglary(app));

        var outcome = await finance.Query.Commands.IssuePayment(new() {Id = waiting});

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(outcome.Error).IsEqualTo("It has not been approved.");
    }

    // begin-snippet: brindleMailboxTest
    [Test]
    public async Task WorkSentFromOneWindowIsListedInAnother()
    {
        var app = await carried.Value;
        var claim = Stories.Roof(app);

        // Dana, twice: two browser windows, or a laptop and a phone.
        var here = await app.As("dana");
        var there = await app.As("dana");
        here.Scry.CommandWait = TimeSpan.FromMilliseconds(50);
        var following = there.Scry.FollowMailboxAsync();

        var outcome = await here.Query.Commands.ScreenClaim(new() {Id = claim});
        var ended = await outcome.Completion;
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

        // The other window was told by the server, which keeps each caller's commands for them.
        var elsewhere = await Eventually(() => there.Scry.PendingWork.Items.SingleOrDefault(_ => _.Id == outcome.Id));
        await Assert.That(elsewhere.SentElsewhere).IsTrue();
        await Assert.That(elsewhere.Command).IsEqualTo(nameof(ScreenClaim));
        var seen = await elsewhere.Completion;
        await Assert.That(seen.Status).IsEqualTo(ScryCommandStatus.Completed);

        await using var data = app.NewContext();
        var score = await data.Claims.Where(_ => _.Id == claim).Select(_ => _.FraudScore).SingleAsync();
        await Assert.That(score).IsGreaterThan(0);
        _ = following;
    }
    // end-snippet

    [Test]
    public async Task AWorkersResultReachesWhoeverSentTheCommand()
    {
        var app = await carried.Value;
        var operations = await app.As("sam");
        var from = Seeded.Staff(app, "priya");
        var to = Seeded.ColleagueOf(app, "priya");

        int open;
        await using (var before = app.NewContext())
        {
            open = await before.Claims.CountAsync(
                _ => _.AdjusterId == from &&
                     (_.Status == Brindle.Model.ClaimStatus.Lodged ||
                      _.Status == Brindle.Model.ClaimStatus.Assessing ||
                      _.Status == Brindle.Model.ClaimStatus.Approved));
        }

        // Usually quick enough that the client is still waiting when it ends. Either way the
        // outcome ends with the result the worker handed back.
        var sent = await operations.Query.Commands.ReassignClaims(
            new()
            {
                FromAdjusterId = from,
                ToAdjusterId = to
            });
        var outcome = await sent.Completion;

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(open).IsGreaterThan(0);
        await Assert.That(outcome.Value.Count).IsEqualTo(open);
    }

    [Test]
    public async Task ClaimsAreNotMovedToSomeoneWhoDoesNotWorkThem()
    {
        var app = await carried.Value;
        var operations = await app.As("sam");

        var outcome = await operations.Query.Commands.ReassignClaims(
            new()
            {
                FromAdjusterId = Seeded.Staff(app, "priya"),
                ToAdjusterId = Seeded.Staff(app, "felix")
            });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(outcome.Errors!.Single().Member).IsEqualTo(nameof(ReassignClaims.ToAdjusterId));
    }

    static async Task<T> Eventually<T>(Func<T?> read)
        where T : class
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (read() is { } value)
            {
                return value;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Nothing arrived within five seconds.");
    }
}
