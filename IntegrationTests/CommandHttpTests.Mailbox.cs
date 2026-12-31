/// <summary>
/// The command mailbox over HTTP, kept in SQL Server and in PostgreSQL: a command one of a caller's
/// clients sent is told to another, on the node that accepted it or on one that did not, and a node
/// that never saw the command accepted finishes it and answers for it. Two servers on one database
/// are two nodes; each test calls as a caller of its own, since the mailbox's table outlives the test.
/// The PostgreSQL runs need a server (see <see cref="PostgresMailbox"/>).
/// </summary>
public partial class CommandHttpTests
{
    public enum MailboxStore
    {
        SqlServer,
        PostgreSql
    }

    static Action<ScryCommandMailboxOptions> mailboxSettings = _ =>
    {
        _.Grace = TimeSpan.Zero;
        _.PollInterval = TimeSpan.FromMilliseconds(50);
    };

    static async Task<Server> Node(MailboxStore store)
    {
        var keep = await Mailbox(store);
        return await Server.Start(
            database,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.Zero;
                keep(_);
            },
            authenticate: true);
    }

    // Each store through the method a host turns it on with.
    static async Task<Action<ScryOptions>> Mailbox(MailboxStore store)
    {
        if (store == MailboxStore.SqlServer)
        {
            return _ => _.UseSqlServerCommandMailbox(database.ConnectionString, configure: mailboxSettings);
        }

        var connection = await PostgresMailbox.Connection();
        return _ => _.UsePostgreSqlCommandMailbox(connection, _ => _.Schema = PostgresMailbox.Schema, mailboxSettings);
    }

    [After(Class)]
    public static Task DropPostgresSchema() =>
        PostgresMailbox.Drop();

    static ScryClient Client(Server server, string user)
    {
        var client = server.Client(user);
        client.CommandWait = TimeSpan.FromMilliseconds(200);
        return client;
    }

    [Test]
    [Arguments(MailboxStore.SqlServer)]
    [Arguments(MailboxStore.PostgreSql)]
    public async Task AnotherClientOfTheCallerIsToldHowACommandEnded(MailboxStore store)
    {
        await using var server = await Node(store);
        var gate = server.Gate();
        var id = Guid.NewGuid();
        // The sender reads the server's own first answer, which comes only once the command is kept,
        // and then leaves. A client's Pending can come sooner, from its own wait running out, and a
        // client that left then would take the command with it.
        CommandReceipt sent;
        await using (var sender = await server.Stream(Command("RenameLedger", new
                     {
                         id = 1,
                         name = "Cash"
                     }, id), "ann-told"))
        {
            sent = ScryJson.DeserializeReceipt((await sender.Next()).Data);
        }

        // Another browser, for all the server knows; and somebody else, who is told nothing.
        await using var other = Client(server, "ann-told");
        await using var stranger = Client(server, "bob-told");
        await other.FollowMailboxAsync().WaitAsync(patience);
        await stranger.FollowMailboxAsync().WaitAsync(patience);
        var listed = other.PendingWork.Items.Single();
        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(CommandStatus.Pending);
            await Assert.That(listed.Id).IsEqualTo(id);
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
    [Arguments(MailboxStore.SqlServer)]
    [Arguments(MailboxStore.PostgreSql)]
    public async Task ANodeThatDidNotAcceptACommandFinishesItAndAnswersForIt(MailboxStore store)
    {
        var id = Guid.NewGuid();
        await using (var accepting = await Node(store))
        {
            accepting.Gate();
            await using var first = await accepting.Stream(Command("RenameLedger", new
            {
                id = 1,
                name = "Cash"
            }, id), "ann-restart");
            await Assert.That(ScryJson.DeserializeReceipt((await first.Next()).Data).Status).IsEqualTo(CommandStatus.Pending);

            // The node goes with the command still out: its worker's reply has nowhere here to land.
            accepting.Abandon();
        }

        await using var node = await Node(store);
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
    [Arguments(MailboxStore.SqlServer)]
    [Arguments(MailboxStore.PostgreSql)]
    public async Task AReaderOnOneNodeHearsOfACommandFinishedOnAnother(MailboxStore store)
    {
        await using var accepting = await Node(store);
        await using var reading = await Node(store);
        var gate = accepting.Gate();
        await using var reader = Client(reading, "ann-nodes");
        await reader.FollowMailboxAsync().WaitAsync(patience);

        await using var sender = Client(accepting, "ann-nodes");
        var sent = await sender.SendCommandAsync(new RenameLedgerRequest
        {
            Id = 2,
            Name = "Bank"
        });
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
    [Arguments(MailboxStore.SqlServer)]
    [Arguments(MailboxStore.PostgreSql)]
    public async Task TheMailboxIsReadAsEventsAndAcknowledgedWithNothing(MailboxStore store)
    {
        await using var server = await Node(store);
        var gate = server.Gate();
        var id = Guid.NewGuid();
        await using (var first = await server.Stream(Command("RenameLedger", new
                     {
                         id = 1,
                         name = "Cash"
                     }, id), "ann-wire"))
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

    // The PostgreSQL store a host is given, in the schema it is given, is where a kept command is written.
    [Test]
    public async Task APostgreSqlHostKeepsCommandsInTheSchemaItWasGiven()
    {
        await using var server = await Node(MailboxStore.PostgreSql);
        var gate = server.Gate();
        // The server's own first answer, which comes only once the command is kept: a client's
        // Pending can come sooner, from its own wait running out.
        await using var sent = await server.Stream(Command("RenameLedger", new
        {
            id = 1,
            name = "Cash"
        }), "ann-schema");
        var pending = ScryJson.DeserializeReceipt((await sent.Next()).Data);

        var kept = await PostgresMailbox.Kept("ann-schema");
        gate.SetResult();

        using (Assert.Multiple())
        {
            await Assert.That(pending.Status).IsEqualTo(CommandStatus.Pending);
            await Assert.That(kept).IsEqualTo(1);
            await Assert.That(server.Services.GetService<ScryPostgreSqlCommandStore>()).IsNotNull();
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
