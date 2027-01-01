using Rebus.Bus;
using Rebus.Config;
using Rebus.Exceptions;
using Rebus.Handlers;
using Rebus.Messages;
using Rebus.Persistence.InMem;
using Rebus.Pipeline;
using Rebus.Retry.Simple;
using Rebus.Routing.TypeBased;
using Rebus.Transport;
using Rebus.Transport.InMem;

/// <summary>
/// Commands over a Rebus in-memory network between two hosts, as two processes would be: the server,
/// which sends and hears replies on an input queue of its own, and a worker, whose handlers are ordinary
/// Rebus handlers and whose replies leave inside each message's transaction.
/// </summary>
public class RebusCommandTests
{
    // One pair for each window rather than one a test: two hosts a test, all starting at once, is what
    // a starved runner spent its time on, until a command came close to the 60 seconds Send waits.
    static Pair pair = null!;
    static Pair pendingPair = null!;

    [Before(Class)]
    public static async Task StartPairs()
    {
        pair = await Pair.Start();
        pendingPair = await Pair.Start(window: TimeSpan.Zero);
    }

    [After(Class)]
    public static async Task StopPairs()
    {
        await pendingPair.DisposeAsync();
        await pair.DisposeAsync();
    }
    [Test]
    public async Task SendsThroughTheBusAndCompletesWithinTheWindow()
    {
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-within"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARemoteWorkerCompletesTheCommand()
    {
        var receipts = await ScryServer.Send(pendingPair.Server.Services, "ShipParcel", new {label = "rebus-pending"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CarriesTheHeaders()
    {
        var id = Guid.NewGuid();

        await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-headers"}, id, caller: "alice");

        await Assert.That(Seen.For("rebus-headers")).IsEqualTo((id.ToString("D"), "alice"));
    }

    [Test]
    public async Task ATypedResultTravelsBack()
    {
        var id = Guid.NewGuid();
        var receipts = await ScryServer.Send(pair.Server.Services, "WeighParcel", new {grams = 21}, id);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Result!.Value.GetProperty("grams").GetInt32()).IsEqualTo(42);
            await Assert.That(await ScryServer.ResultRows(pair.Server.Services, id)).IsEquivalentTo(["Parcel[21] via result"]);
        }
    }

    [Test]
    public async Task AHandlerThatExhaustsRetriesIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-failing", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // A handler that puts its own message off returns as any other does, having done none of the work.
    // With the headers, a deferred message is the command again as well, and not one of its own.
    [Test]
    [Arguments("rebus-put-off")]
    [Arguments("rebus-put-off-resent")]
    public async Task ACommandItsHandlerPutsOffIsReportedOnceItIsDone(string label)
    {
        var id = Guid.NewGuid();
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelHandler.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(Replies.For(id)).IsEquivalentTo([true]);
        }
    }

    [Test]
    public async Task ACommandThatFailsAfterBeingPutOffIsReportedAsFailed()
    {
        var id = Guid.NewGuid();
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-put-off-failing", fail = true}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelHandler.Attempts("rebus-put-off-failing")).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(Replies.For(id)).IsEquivalentTo([false]);
        }
    }

    // What a message was put off with is looked for both as it is sent and among what waits to be sent.
    // A broker's transport may hold what waits where nothing else can see it, and an outbox configured
    // after EnableScryCompletion keeps it from ever reaching the transport while the message is handled.
    [Test]
    [Arguments("rebus-put-off-unseen", true)]
    [Arguments("rebus-put-off-outbox", false)]
    public async Task ACommandPutOffIsSeenWhateverHoldsWhatWaitsToBeSent(string label, bool unseen)
    {
        await using var holding = await Pair.Start(
            before: _ =>
            {
                if (unseen)
                {
                    _.Decorate<ITransport>(_ => new HoldingTransport<Unseen>(_.Get<ITransport>(), (message, address) => new(message, address)));
                }
            },
            after: _ =>
            {
                if (!unseen)
                {
                    _.Decorate<ITransport>(_ => new HoldingTransport<OutgoingTransportMessage>(_.Get<ITransport>(), (message, address) => new(message, address)));
                }
            });

        var receipts = await ScryServer.Send(holding.Server.Services, "ShipParcel", new {label});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelHandler.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // A message of its own that a handler leaves for later says nothing of the command, which is done.
    [Test]
    public async Task ACommandWhoseHandlerDefersAnotherMessageIsCompleted()
    {
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-defers-another"});

        await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
    }

    // A handler can send its message to the error queue and return: that is a failure, which Rebus's
    // error handler is told of, and nothing else is to be said.
    [Test]
    public async Task ACommandItsHandlerDeadlettersIsReportedAsFailed()
    {
        var id = Guid.NewGuid();
        var receipts = await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-dead-lettered"}, id);

        // Sent when the message's own transaction is committed, which is after the failure is.
        await ScryServer.Send(pair.Server.Services, "ShipParcel", new {label = "rebus-after-dead-lettered"});
        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(Replies.For(id)).IsEquivalentTo([false]);
        }
    }

    [Test]
    public async Task TheAdapterClaimsOnlyWhatItWasTold()
    {
        var dispatcher = pair.Server.Services.GetRequiredService<RebusDispatcher>();

        using (Assert.Multiple())
        {
            await Assert.That(dispatcher.CanDispatch(typeof(ShipParcel))).IsTrue();
            await Assert.That(dispatcher.CanDispatch(typeof(LocalChore))).IsFalse();
        }
    }

    [Test]
    public async Task TwoAdaptersClaimingOneCommandRefuseStartup()
    {
        await using var second = await Pair.Start(second: true);

        var exception = Assert.ThrowsExactly<Exception>(() => ScryServer.EnsureDispatchable(second.Server.Services));

        await Assert.That(exception.Message).Contains("claimed by");
    }

    sealed class Pair(IHost server, IHost worker) :
        IAsyncDisposable
    {
        public IHost Server => server;

        // What is done to the worker's options before and after the completion is enabled.
        public static async Task<Pair> Start(
            TimeSpan? window = null,
            bool second = false,
            Action<OptionsConfigurer>? before = null,
            Action<OptionsConfigurer>? after = null)
        {
            var network = new InMemNetwork();
            var queue = $"scry-server-{Guid.NewGuid():N}";
            var workerQueue = $"scry-worker-{Guid.NewGuid():N}";

            var serverBuilder = Host.CreateApplicationBuilder();
            serverBuilder.Logging.ClearProviders();
            ScryServer.Add(serverBuilder.Services, window, _ => _.UseRebusCommands(_ => _.For<ShipParcel>().For<WeighParcel>()), second);
            serverBuilder.Services.AddRebusHandler<Replies>();
            serverBuilder.Services.AddRebusHandler<RebusCommandCompletedHandler>();
            serverBuilder.Services.AddRebus(
                configure => configure
                    .Logging(_ => _.None())
                    .Transport(_ => _.UseInMemoryTransport(network, queue))
                    .Routing(
                        _ => _.TypeBased()
                            .Map<ShipParcel>(workerQueue)
                            .Map<WeighParcel>(workerQueue)));

            var workerBuilder = Host.CreateApplicationBuilder();
            workerBuilder.Logging.ClearProviders();
            workerBuilder.Services.AddRebusHandler<ShipParcelHandler>();
            workerBuilder.Services.AddRebusHandler<WeighParcelHandler>();
            workerBuilder.Services.AddRebus(
                configure => configure
                    .Logging(_ => _.None())
                    .Transport(_ => _.UseInMemoryTransport(network, workerQueue))
                    .Timeouts(_ => _.StoreInMemory())
                    .Options(
                        _ =>
                        {
                            _.SetDueTimeoutsPollInterval(TimeSpan.FromMilliseconds(50));
                            before?.Invoke(_);
                            _.EnableScryCompletion();
                            after?.Invoke(_);

                            // One delivery: a test about a failure is over when the handler has thrown once.
                            _.RetryStrategy(maxDeliveryAttempts: 1);
                        }));

            var serverHost = serverBuilder.Build();
            var workerHost = workerBuilder.Build();
            await serverHost.StartAsync();
            await workerHost.StartAsync();
            return new(serverHost, workerHost);
        }

        public async ValueTask DisposeAsync()
        {
            await worker.StopAsync();
            await server.StopAsync();
            worker.Dispose();
            server.Dispose();
        }
    }
}

public sealed class ShipParcelHandler(IBus bus) :
    IHandleMessages<ShipParcel>
{
    // Long enough that the attempt before has been answered for, where it is going to be.
    static readonly TimeSpan later = TimeSpan.FromMilliseconds(500);

    static ConcurrentDictionary<string, int> attempts = new();

    public static int Attempts(string label) =>
        attempts.GetValueOrDefault(label);

    public async Task Handle(ShipParcel message)
    {
        var label = message.Label;
        var headers = MessageContext.Current.Headers;
        Seen.Add(label, headers.GetValueOrDefault(ScryCommandHeaders.CommandId), headers.GetValueOrDefault(ScryCommandHeaders.Caller));
        if (attempts.AddOrUpdate(label, 1, (_, count) => count + 1) == 1)
        {
            switch (label)
            {
                case "rebus-put-off-resent":
                    await bus.DeferLocal(later, message, headers);
                    return;
                case "rebus-defers-another":
                    await bus.DeferLocal(TimeSpan.FromDays(1), new ParcelShipped());
                    return;
                case "rebus-dead-lettered":
                    await bus.Advanced.TransportMessage.Deadletter("The parcel is lost.");
                    return;
            }

            if (label.StartsWith("rebus-put-off", StringComparison.Ordinal))
            {
                await bus.Advanced.TransportMessage.Defer(later);
                return;
            }
        }

        if (message.Fail)
        {
            throw new InvalidOperationException("The parcel could not be shipped.");
        }
    }
}

/// <summary>Whether each reply a server was sent for a command said that it succeeded.</summary>
public sealed class Replies :
    IHandleMessages<RebusCommandCompleted>
{
    static ConcurrentDictionary<Guid, ConcurrentQueue<bool>> replies = new();

    public static IEnumerable<bool> For(Guid command) =>
        replies.GetValueOrDefault(command) ?? [];

    public Task Handle(RebusCommandCompleted message)
    {
        replies.GetOrAdd(message.Id, _ => new()).Enqueue(message.Succeeded);
        return Task.CompletedTask;
    }
}

/// <summary>What a broker's own transport holds until the transaction is committed: no type of Rebus's.</summary>
sealed record Unseen(TransportMessage Message, string Address);

/// <summary>
/// Holds what is sent while a message is handled until its transaction is committed, and only then hands
/// it to the transport beneath, in a transaction of its own: as an outbox does, or a broker's transport.
/// </summary>
sealed class HoldingTransport<T>(ITransport inner, Func<TransportMessage, string, T> hold) :
    ITransport
{
    public string Address => inner.Address;

    public void CreateQueue(string address) =>
        inner.CreateQueue(address);

    public Task<TransportMessage> Receive(ITransactionContext context, Cancel cancel) =>
        inner.Receive(context, cancel);

    public Task Send(string address, TransportMessage message, ITransactionContext context)
    {
        context
            .GetOrAdd(
                "held",
                () =>
                {
                    ConcurrentQueue<T> held = new();
                    context.OnCommit(_ => Release(context));
                    return held;
                })
            .Enqueue(hold(message, address));
        context
            .GetOrAdd("release", () => new ConcurrentQueue<Func<ITransactionContext, Task>>())
            .Enqueue(_ => inner.Send(address, message, _));
        return Task.CompletedTask;
    }

    static async Task Release(ITransactionContext context)
    {
        using var scope = new RebusTransactionScope();
        foreach (var send in context.GetOrNull<ConcurrentQueue<Func<ITransactionContext, Task>>>("release"))
        {
            await send(scope.TransactionContext);
        }

        await scope.CompleteAsync();
    }
}

// begin-snippet: rebusResult
public sealed class WeighParcelHandler :
    IHandleMessages<WeighParcel>
{
    public Task Handle(WeighParcel message)
    {
        MessageContext.Current.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
        return Task.CompletedTask;
    }
}
// end-snippet
