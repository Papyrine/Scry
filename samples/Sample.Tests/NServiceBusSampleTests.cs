using Sample.Model;

/// <summary>
/// The NServiceBus sample, both halves, hosted here: a Scry server and a worker that are two processes
/// when run for real, joined only by a database and a transport. What is pinned is the sample's whole
/// point — a write the server never made and no interceptor of its could see reaches a live query it
/// holds, because the worker said what it saved.
/// </summary>
/// <remarks>
/// The server's live queries are configured never to poll, so an answer can only have arrived because
/// the change did. A LocalDB instance of its own, for the reason the F# tests have one: the projects
/// of this solution are tested in parallel, and two of them rebuilding one template at once deadlock.
/// </remarks>
[NotInParallel]
public class NServiceBusSampleTests
{
    static SqlInstance<SampleContext> sqlInstance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: _ =>
        {
            SampleContext.Initialize(_);
            return Task.CompletedTask;
        },
        storage: Storage.FromSuffix<SampleContext>("NServiceBus"));

    [Test]
    public async Task AWriteMadeByTheWorkerReachesALiveQueryOnTheServer()
    {
        await using var database = await sqlInstance.Build();
        var transport = Path.Combine(Path.GetTempPath(), $"scry-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(transport);
        string[] shared = ["--database", database.ConnectionString, "--transport-storage", transport];

        await using var server = await NServiceBusServerHost.Build([.. shared, "--urls", "http://127.0.0.1:0"]);
        await server.StartAsync();
        using var worker = NServiceBusWorkerHost.Build(shared);
        await worker.StartAsync();
        try
        {
            using var http = new HttpClient
            {
                BaseAddress = new(server.Urls.First())
            };
            var query = new ScryQuery(ScryClient.ForHttp(http, "/api/query"));
            await using var answers = query.Order
                .Where(_ => _.Id == 1)
                .Select(_ => new {_.Amount})
                .Live()
                // ReSharper disable once MethodSupportsCancellation
                .GetAsyncEnumerator();

            await Assert.That(await Next(answers)).IsTrue();
            var before = answers.Current.Single().Amount;

            // The server writes nothing here: it sends the command on, and the worker saves. The
            // learning transport's round trip usually outlasts the server's sync window, so this is the
            // streamed receipt too, over a real bus: pending, then finished by the worker's reply.
            var outcome = await query.Commands
                .RepriceOrder(
                    new()
                    {
                        Id = 1
                    });
            var final = await outcome.Completion.WaitAsync(TimeSpan.FromSeconds(60));
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Completed);

            await Assert.That(await Next(answers)).IsTrue();
            await Assert.That(answers.Current.Single().Amount).IsEqualTo(before + 1);
        }
        finally
        {
            await worker.StopAsync();
            await server.StopAsync();
            try
            {
                Directory.Delete(transport, recursive: true);
            }
            catch (IOException)
            {
                // The transport may still hold a file for a moment; the folder is a temporary one.
            }
        }
    }

    // Nodes behind one address share an endpoint's name, and so its queue: a reply left there could be
    // taken by the node that did not send the command, which holds nothing for it and drops it. Here
    // both listen on port 0, so both are Sample.Web.0, and each names itself with --instance for a
    // queue of its own. Several commands, alternating between the nodes and one at a time, so that no
    // two reprices race: were the replies left on the shared queue, each would have about an even
    // chance of reaching the wrong node, and its command would never finish.
    [Test]
    public async Task NodesSharingAnEndpointNameEachFinishTheirOwnCommands()
    {
        await using var database = await sqlInstance.Build();
        var transport = Path.Combine(Path.GetTempPath(), $"scry-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(transport);
        string[] shared = ["--database", database.ConnectionString, "--transport-storage", transport];

        await using var first = await NServiceBusServerHost.Build([.. shared, "--urls", "http://127.0.0.1:0", "--instance", "first"]);
        await first.StartAsync();
        await using var second = await NServiceBusServerHost.Build([.. shared, "--urls", "http://127.0.0.1:0", "--instance", "second"]);
        await second.StartAsync();
        using var worker = NServiceBusWorkerHost.Build(shared);
        await worker.StartAsync();
        try
        {
            // What the test is about: one endpoint, two nodes.
            await Assert.That(Addresses(second).MainReceiveAddress).IsEqualTo(Addresses(first).MainReceiveAddress);

            using var firstHttp = new HttpClient
            {
                BaseAddress = new(first.Urls.First())
            };
            using var secondHttp = new HttpClient
            {
                BaseAddress = new(second.Urls.First())
            };
            await using var firstClient = ScryClient.ForHttp(firstHttp, "/api/query");
            await using var secondClient = ScryClient.ForHttp(secondHttp, "/api/query");
            ScryQuery[] nodes = [new(firstClient), new(secondClient)];

            for (var sent = 0; sent < 6; sent++)
            {
                var outcome = await nodes[sent % 2].Commands
                    .RepriceOrder(
                        new()
                        {
                            Id = 1
                        });
                var final = await outcome.Completion.WaitAsync(TimeSpan.FromSeconds(60));
                await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Completed);
            }
        }
        finally
        {
            await worker.StopAsync();
            await second.StopAsync();
            await first.StopAsync();
            try
            {
                Directory.Delete(transport, recursive: true);
            }
            catch (IOException)
            {
                // The transport may still hold a file for a moment; the folder is a temporary one.
            }
        }
    }

    // The mailbox: what a caller sent from one client, through one node, is told to another of their
    // clients on the other node, and to nobody else. The sender never says it heard, as a browser
    // closed before the outcome never does, so it is the other client that is told.
    [Test]
    public async Task ACommandSentThroughOneNodeIsToldToTheCallersOtherClientOnTheOther()
    {
        await using var database = await sqlInstance.Build();
        var transport = Path.Combine(Path.GetTempPath(), $"scry-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(transport);
        string[] shared = ["--database", database.ConnectionString, "--transport-storage", transport];

        await using var first = await NServiceBusServerHost.Build([.. shared, "--urls", "http://127.0.0.1:0", "--instance", "first"]);
        await first.StartAsync();
        await using var second = await NServiceBusServerHost.Build([.. shared, "--urls", "http://127.0.0.1:0", "--instance", "second"]);
        await second.StartAsync();
        using var worker = NServiceBusWorkerHost.Build(shared);
        await worker.StartAsync();
        try
        {
            using var senderHttp = Http(first, "alice");
            using var readerHttp = Http(second, "alice");
            using var strangerHttp = Http(second, "bob");
            await using var sender = ScryClient.ForHttp(senderHttp, "/api/query");
            await using var reader = ScryClient.ForHttp(readerHttp, "/api/query");
            await using var stranger = ScryClient.ForHttp(strangerHttp, "/api/query");
            sender.AcknowledgeOutcomes = false;
            await reader.FollowMailboxAsync().WaitAsync(patience);
            await stranger.FollowMailboxAsync().WaitAsync(patience);

            var sent = await new ScryQuery(sender).Commands
                .RepriceOrder(
                    new()
                    {
                        Id = 1
                    });

            var listed = await Listed(reader, sent.Id);
            var theirs = await listed.Completion.WaitAsync(patience);
            var own = await sent.Completion.WaitAsync(patience);

            using (Assert.Multiple())
            {
                await Assert.That(listed.SentElsewhere).IsTrue();
                await Assert.That(listed.Command).IsEqualTo("RepriceOrder");
                await Assert.That(theirs.Status).IsEqualTo(ScryCommandStatus.Completed);
                await Assert.That(own.Status).IsEqualTo(ScryCommandStatus.Completed);
                await Assert.That(stranger.PendingWork.Items).IsEmpty();
            }
        }
        finally
        {
            await worker.StopAsync();
            await second.StopAsync();
            await first.StopAsync();
            Delete(transport);
        }
    }

    // A node that goes down with a command still out. The worker's reply waits in the node's queue,
    // the node that comes back holds nothing in memory for the command, and finishes it from the
    // mailbox's store all the same: the caller, connecting afterwards, is told how it ended.
    [Test]
    public async Task ANodeRestartedWithACommandStillOutFinishesIt()
    {
        await using var database = await sqlInstance.Build();
        var transport = Path.Combine(Path.GetTempPath(), $"scry-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(transport);
        string[] shared = ["--database", database.ConnectionString, "--transport-storage", transport];
        string[] node = [.. shared, "--urls", "http://127.0.0.1:0", "--instance", "first"];
        try
        {
            // Started and stopped, so that its queue is there to be sent to while nobody reads it.
            using (var idle = NServiceBusWorkerHost.Build(shared))
            {
                await idle.StartAsync();
                await idle.StopAsync();
            }

            Guid id;
            await using (var accepting = await NServiceBusServerHost.Build(node))
            {
                await accepting.StartAsync();
                using var http = Http(accepting, "alice");
                await using var sender = ScryClient.ForHttp(http, "/api/query");
                var sent = await new ScryQuery(sender).Commands
                    .RepriceOrder(
                        new()
                        {
                            Id = 1
                        });
                await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
                id = sent.Id;
                await accepting.StopAsync();
            }

            using var worker = NServiceBusWorkerHost.Build(shared);
            await worker.StartAsync();
            await using var restarted = await NServiceBusServerHost.Build(node);
            await restarted.StartAsync();
            try
            {
                using var http = Http(restarted, "alice");
                await using var later = ScryClient.ForHttp(http, "/api/query");
                await later.FollowMailboxAsync().WaitAsync(patience);

                var listed = await Listed(later, id);
                var outcome = await listed.Completion.WaitAsync(patience);

                await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            }
            finally
            {
                await worker.StopAsync();
                await restarted.StopAsync();
            }
        }
        finally
        {
            Delete(transport);
        }
    }

    static TimeSpan patience = TimeSpan.FromSeconds(60);

    // A client of the node, calling as the named caller: the sample takes a header's word for it.
    static HttpClient Http(WebApplication server, string caller)
    {
        var http = new HttpClient
        {
            BaseAddress = new(server.Urls.First())
        };
        http.DefaultRequestHeaders.Add("X-Demo-User", caller);
        return http;
    }

    static async Task<ScryPendingCommand> Listed(ScryClient client, Guid id)
    {
        var started = DateTime.UtcNow;
        while (true)
        {
            if (client.PendingWork.Items.FirstOrDefault(_ => _.Id == id) is { } listed)
            {
                return listed;
            }

            await Assert.That(DateTime.UtcNow - started).IsLessThan(patience).Because("The mailbox never listed the command.");
            await Task.Delay(50);
        }
    }

    static void Delete(string transport)
    {
        try
        {
            Directory.Delete(transport, recursive: true);
        }
        catch (IOException)
        {
            // The transport may still hold a file for a moment; the folder is a temporary one.
        }
    }

    static ReceiveAddresses Addresses(WebApplication server) =>
        server.Services.GetRequiredService<ReceiveAddresses>();

    static Task<bool> Next<T>(IAsyncEnumerator<T> answers) =>
        answers.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(60));
}
