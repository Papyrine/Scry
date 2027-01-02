using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// A command that asks to be held, as the Lens has a tab's commands ask. Where it waits depends on
/// where it is handled, and each place is a test: in its request, and in the worker.
/// </summary>
public class DelayedCommandTests
{
    static readonly Lazy<Task<BrindleApp>> delaying = new(async () => Stories.Remember(await BrindleApp.Start("Delaying")));

    /// <summary>A server that holds nothing, which is what one is outside Development unless told.</summary>
    internal static readonly Lazy<Task<BrindleApp>> Prompt = new(async () => Stories.Remember(await BrindleApp.Start("Prompt", _ => _[Brindle.Server.DelayedCommands.Setting] = "false")));

    [Test]
    public async Task ACommandHandledInItsRequestIsHeldBeforeItRuns()
    {
        var app = await delaying.Value;
        var claim = Stories.Roof(app);
        var desk = await app.As("priya");

        // Held for longer than this caller waits. Whoever leaves first has sent nothing: the
        // request ends with the command not begun.
        using var request = Note(desk, claim, "Never written.", seconds: 30);
        using var patience = new CancelSource(TimeSpan.FromSeconds(1));
        await Assert.That(async () => await desk.Http.SendAsync(request, patience.Token)).Throws<OperationCanceledException>();
        await Assert.That(await Noted(app, claim, "Never written.")).IsFalse();

        // And one whose sender stays is run once it has waited.
        var slow = await app.As("priya", above: Asking(seconds: 1));
        slow.Scry.CommandWait = TimeSpan.FromMinutes(1);
        var started = Stopwatch.StartNew();
        var outcome = await slow.Query.Commands.AddNote(new()
        {
            ClaimId = claim,
            Text = "Written late."
        });

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(started.Elapsed).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(0.9));
        await Assert.That(await Noted(app, claim, "Written late.")).IsTrue();
    }

    [Test]
    [Arguments(nameof(IssuePayment))]
    [Arguments(nameof(ScreenClaim))]
    [Arguments(nameof(ReassignClaims))]
    public async Task ACarriedCommandIsAcceptedAtOnceAndHeldByTheWorker(string command)
    {
        var app = await delaying.Value;
        var (login, send) = await Carried(app, command);

        // The same person twice, and only one of their windows asks for anything to be slow.
        var here = await app.As(login, above: Asking(seconds: 3));
        var there = await app.As(login);
        here.Scry.CommandWait = TimeSpan.FromMilliseconds(50);

        // The sender does not say it has seen the outcome, which could be before the other window
        // was told of it, and that window would then only know that somebody else had been.
        here.Scry.AcknowledgeOutcomes = false;
        _ = there.Scry.FollowMailboxAsync();

        var started = Stopwatch.StartNew();
        await send(here);

        // Listed in the other window while it waits, which it could not be if the wait came before
        // the server had accepted it.
        var elsewhere = await Eventually(() => there.Scry.PendingWork.Items.SingleOrDefault(_ => _.Command == command));
        await Assert.That(elsewhere.SentElsewhere).IsTrue();
        await Assert.That(elsewhere.Status).IsEqualTo(ScryCommandStatus.Pending);

        var ended = await elsewhere.Completion.WaitAsync(TimeSpan.FromMinutes(1));
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(started.Elapsed).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(2.9));
    }

    [Test]
    public async Task SomebodyNotSignedInIsRefusedAtOnce()
    {
        var app = await delaying.Value;
        using var nobody = app.Anonymous();
        nobody.Timeout = TimeSpan.FromSeconds(20);
        using var request = Note(await app.As("priya"), Stories.Roof(app), "Never written.", seconds: 30);

        using var response = await nobody.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    // begin-snippet: brindleDelayOff
    [Test]
    public async Task AServerNotToldToHoldCommandsHoldsNone()
    {
        var app = await Prompt.Value;
        var claim = Stories.Roof(app);

        // Half a minute asked for, of a client that gives up waiting well before that.
        var desk = await app.As("dana", above: Asking(seconds: 30));
        desk.Scry.CommandWait = TimeSpan.FromSeconds(20);

        var noted = await desk.Query.Commands.AddNote(new()
        {
            ClaimId = claim,
            Text = "Written at once."
        });
        await Assert.That(noted.Status).IsEqualTo(ScryCommandStatus.Completed);

        var screened = await desk.Query.Commands.ScreenClaim(new()
        {
            Id = claim
        });
        await Assert.That(screened.Status).IsEqualTo(ScryCommandStatus.Completed);
    }
    // end-snippet

    [Test]
    public async Task OnlyAServerThatHoldsCommandsSaysSo()
    {
        await Assert.That(await Offered(await delaying.Value)).IsTrue();
        await Assert.That(await Offered(await Prompt.Value)).IsFalse();

        // The two ends are in assemblies that do not see each other, so each has the name.
        await Assert.That(CommandDelay.Header).IsEqualTo(Brindle.Server.DelayedCommands.Header);

        static async Task<bool> Offered(BrindleApp app)
        {
            using var http = app.Anonymous();
            var client = new SessionClient(http);
            await client.Personas();
            return client.Delays;
        }
    }

    [Test]
    [Arguments(null, null)]
    [Arguments("", null)]
    [Arguments("0", null)]
    [Arguments("-5", null)]
    [Arguments("1.5", null)]
    [Arguments("soon", null)]
    [Arguments("5", 5)]
    [Arguments("30", 30)]
    [Arguments("9000", 30)]
    public async Task WhatIsAskedForIsWholeSecondsAndNoMoreThanHalfAMinute(string? asked, int? held)
    {
        TimeSpan? expected = held is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
        await Assert.That(Brindle.Server.DelayedCommands.Read(asked)).IsEqualTo(expected);
    }

    static CommandDelayHandler Asking(int seconds) =>
        new(new()
        {
            Seconds = seconds
        });

    // Who sends each, and how. A payment has to have been approved before it can be issued.
    static async Task<(string Login, Func<Desk, Task> Send)> Carried(BrindleApp app, string command)
    {
        switch (command)
        {
            case nameof(IssuePayment):
                var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));
                var supervisor = await app.As("marcus");
                await supervisor.Query.Commands.ApprovePayment(new()
                {
                    Id = payment
                });
                return ("felix", _ => _.Query.Commands.IssuePayment(new()
                {
                    Id = payment
                }));
            case nameof(ScreenClaim):
                var claim = Stories.Roof(app);
                return ("dana", _ => _.Query.Commands.ScreenClaim(new()
                {
                    Id = claim
                }));
            default:
                var from = Seeded.Staff(app, "priya");
                var to = Seeded.ColleagueOf(app, "priya");
                return ("sam", _ => _.Query.Commands.ReassignClaims(new()
                {
                    FromAdjusterId = from,
                    ToAdjusterId = to
                }));
        }
    }

    // A request of its own and not the client's, which goes on listening for an outcome after
    // whoever sent the command has stopped.
    static HttpRequestMessage Note(Desk desk, int claim, string text, int seconds)
    {
        var payload = JsonSerializer.SerializeToElement(new AddNote
        {
            ClaimId = claim,
            Text = text
        }, ScryJson.Options);
        var command = CommandRequest.Create(nameof(AddNote), Guid.NewGuid(), payload);
        return new(HttpMethod.Post, new Uri(desk.Http.BaseAddress!, $"{ApiHost.QueryRoute}/command"))
        {
            Headers =
            {
                {
                    CommandDelay.Header, seconds.ToString(CultureInfo.InvariantCulture)
                }
            },
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(command, ScryJson.Options))
            {
                Headers =
                {
                    ContentType = new MediaTypeHeaderValue("application/json")
                }
            }
        };
    }

    static async Task<bool> Noted(BrindleApp app, int claim, string text)
    {
        await using var data = app.NewContext();
        return await data.Claims
            .Where(_ => _.Id == claim)
            .AnyAsync(_ => _.Notes.Any(note => note.Text == text));
    }

    static async Task<T> Eventually<T>(Func<T?> read)
        where T : class
    {
        for (var attempt = 0; attempt < 400; attempt++)
        {
            if (read() is { } value)
            {
                return value;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Nothing arrived within ten seconds.");
    }
}
