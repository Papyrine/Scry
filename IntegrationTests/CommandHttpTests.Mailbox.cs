/// <summary>
/// The command mailbox over HTTP, kept in SQL Server: a command one of a caller's clients sent is told
/// to another, on the node that accepted it or on one that did not, and a node that never saw the
/// command accepted finishes it and answers for it. Two servers on one database are two nodes; each
/// test calls as a caller of its own, since the mailbox's table outlives the test.
/// </summary>
public partial class CommandHttpTests
{
    static Task<Server> Node() =>
        Server.Start(
            database,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.Zero;
                _.UseSqlServerCommandMailbox(
                    database.ConnectionString,
                    configure: _ =>
                    {
                        _.Grace = TimeSpan.Zero;
                        _.PollInterval = TimeSpan.FromMilliseconds(50);
                    });
            },
            authenticate: true);

    static ScryClient Client(Server server, string user)
    {
        var client = server.Client(user);
        client.CommandWait = TimeSpan.FromMilliseconds(200);
        return client;
    }

    [Test]
    public async Task AnotherClientOfTheCallerIsToldHowACommandEnded()
    {
        await using var server = await Node();
        var gate = server.Gate();
        ScryCommandOutcome sent;
        await using (var sender = Client(server, "ann-told"))
        {
            sent = await sender.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Cash"});
        }

        // Another browser, for all the server knows; and somebody else, who is told nothing.
        await using var other = Client(server, "ann-told");
        await using var stranger = Client(server, "bob-told");
        await other.FollowMailboxAsync().WaitAsync(patience);
        await stranger.FollowMailboxAsync().WaitAsync(patience);
        var listed = other.PendingWork.Items.Single();
        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(listed.Id).IsEqualTo(sent.Id);
            await Assert.That(listed.SentElsewhere).IsTrue();
            await Assert.That(listed.Command).IsEqualTo("RenameLedger");
            await Assert.That(listed.Target).IsEqualTo("Ledger");
            await Assert.That(listed.Keys.Single()).IsEqualTo("1");
            await Assert.That(stranger.PendingWork.Items).IsEmpty();
        }

        gate.SetResult();
        var outcome = await listed.Completion.WaitAsync(patience);
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);

        // Acknowledged by the client it reached, so a page loaded after that is told nothing.
        await Until(async () =>
        {
            await using var later = Client(server, "ann-told");
            await later.FollowMailboxAsync().WaitAsync(patience);
            return later.PendingWork.Items.Count == 0;
        });
    }

    [Test]
    public async Task ANodeThatDidNotAcceptACommandFinishesItAndAnswersForIt()
    {
        var id = Guid.NewGuid();
        await using (var accepting = await Node())
        {
            accepting.Gate();
            await using var first = await accepting.Stream(Command("RenameLedger", new {id = 1, name = "Cash"}, id), "ann-restart");
            await Assert.That(ScryJson.DeserializeReceipt((await first.Next()).Data).Status).IsEqualTo(CommandStatus.Pending);

            // The node goes with the command still out: its worker's reply has nowhere here to land.
            accepting.Abandon();
        }

        await using var node = await Node();
        var completed = await node.Services.GetRequiredService<ScryProcessor>().FailCommandAsync(id, "Out of stock.", node.Services, Cancel.None);
        using var asked = await node.Get($"/api/query/command/{id:D}", "ann-restart");
        using var stranger = await node.Get($"/api/query/command/{id:D}", "bob-restart");
        var receipt = ScryJson.DeserializeReceipt(await asked.Content.ReadAsStringAsync());

        await using var client = Client(node, "ann-restart");
        await client.FollowMailboxAsync().WaitAsync(patience);
        var outcome = await client.PendingWork.Items.Single().Completion.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(completed).IsTrue();
            await Assert.That(asked.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("Out of stock.");
            await Assert.That(stranger.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("Out of stock.");
        }
    }

    [Test]
    public async Task AReaderOnOneNodeHearsOfACommandFinishedOnAnother()
    {
        await using var accepting = await Node();
        await using var reading = await Node();
        var gate = accepting.Gate();
        await using var reader = Client(reading, "ann-nodes");
        await reader.FollowMailboxAsync().WaitAsync(patience);

        await using var sender = Client(accepting, "ann-nodes");
        var sent = await sender.SendCommandAsync(new RenameLedgerRequest {Id = 2, Name = "Bank"});
        await Until(() => Task.FromResult(reader.PendingWork.Items.Count == 1));
        var listed = reader.PendingWork.Items.Single();
        await Assert.That(listed.Status).IsEqualTo(ScryCommandStatus.Pending);

        gate.SetResult();
        var theirs = await listed.Completion.WaitAsync(patience);
        var own = await sent.Completion.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(listed.Id).IsEqualTo(sent.Id);
            await Assert.That(theirs.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(own.Status).IsEqualTo(ScryCommandStatus.Completed);
        }
    }

    [Test]
    public async Task TheMailboxIsReadAsEventsAndAcknowledgedWithNothing()
    {
        await using var server = await Node();
        var gate = server.Gate();
        var id = Guid.NewGuid();
        await using (var first = await server.Stream(Command("RenameLedger", new {id = 1, name = "Cash"}, id), "ann-wire"))
        {
            await first.Next();
        }

        using var response = await server.Open("/api/query/command/mailbox", "ann-wire");
        await using var mailbox = await Events.Open(response);
        var whole = ScryJson.DeserializeMailbox(Encoding.UTF8.GetBytes((await mailbox.Next()).Data));
        gate.SetResult();
        var landed = ScryJson.DeserializeMailbox(Encoding.UTF8.GetBytes((await mailbox.Next()).Data));

        using var acknowledged = await server.PostTo(
            "/api/query/command/mailbox/ack",
            ScryJson.SerializeToUtf8(CommandAcknowledgement.Create([id])),
            "ann-wire");
        var gone = ScryJson.DeserializeMailbox(Encoding.UTF8.GetBytes((await mailbox.Next()).Data));

        using var nameless = await server.Get("/api/query/command/mailbox");
        using var capabilities = await server.Get("/api/query/capabilities", "ann-wire");
        using var anonymous = await server.Get("/api/query/capabilities");

        using (Assert.Multiple())
        {
            await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
            await Assert.That(whole.Whole).IsTrue();
            await Assert.That(whole.Entries.Single().Id).IsEqualTo(id);
            await Assert.That(whole.Entries.Single().Receipt!.Status).IsEqualTo(CommandStatus.Pending);
            await Assert.That(landed.Whole).IsNull();
            await Assert.That(landed.Entries.Single().Receipt!.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(acknowledged.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
            await Assert.That(gone.Entries.Single().Acknowledged).IsTrue();
            await Assert.That(nameless.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
            await Assert.That(ScryJson.DeserializeCapabilities(await capabilities.Content.ReadAsStringAsync()).Mailbox).IsTrue();
            await Assert.That(ScryJson.DeserializeCapabilities(await anonymous.Content.ReadAsStringAsync()).Mailbox).IsNull();
        }
    }

    // A server with no mailbox maps neither route, so it answers them as it answers any path it has not.
    [Test]
    public async Task WithNoMailboxNeitherRouteIsMapped()
    {
        await using var server = await Server.Start(database, authenticate: true);

        using var mailbox = await server.Get("/api/query/command/mailbox", "ann-off");
        using var acknowledged = await server.PostTo(
            "/api/query/command/mailbox/ack",
            ScryJson.SerializeToUtf8(CommandAcknowledgement.Create([Guid.NewGuid()])),
            "ann-off");
        using var capabilities = await server.Get("/api/query/capabilities", "ann-off");
        await using var client = server.Client("ann-off");

        using (Assert.Multiple())
        {
            await Assert.That(mailbox.IsSuccessStatusCode).IsFalse();
            await Assert.That(acknowledged.IsSuccessStatusCode).IsFalse();
            await Assert.That(ScryJson.DeserializeCapabilities(await capabilities.Content.ReadAsStringAsync()).Mailbox).IsNull();
            await Assert.That(() => client.FollowMailboxAsync()).Throws<NotSupportedException>();
        }
    }

    static async Task Until(Func<Task<bool>> reached)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!await reached())
        {
            await Assert.That(System.Diagnostics.Stopwatch.GetElapsedTime(started)).IsLessThan(patience).Because("Waited too long.");
            await Task.Delay(20);
        }
    }
}
