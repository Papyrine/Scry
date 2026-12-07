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
            using var firstClient = ScryClient.ForHttp(firstHttp, "/api/query");
            using var secondClient = ScryClient.ForHttp(secondHttp, "/api/query");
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

    static ReceiveAddresses Addresses(WebApplication server) =>
        server.Services.GetRequiredService<ReceiveAddresses>();

    static Task<bool> Next<T>(IAsyncEnumerator<T> answers) =>
        answers.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(60));
}
