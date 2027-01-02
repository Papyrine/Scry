/// <summary>
/// Commands over NServiceBus between real endpoints in this process, over the learning transport: a
/// Scry server that dispatches, and a worker that handles and replies. What is pinned is the round
/// trip — sent with its headers, handled by an ordinary handler, finished on the server by the reply —
/// and when the reply leaves: after the handlers, with what they published, and never for an attempt
/// that failed.
/// </summary>
/// <remarks>
/// The server's commands are untargeted, so its context is never opened: its model is all it is for.
/// </remarks>
[NotInParallel]
public partial class NServiceBusCommandTests
{
    const string workerName = "ScryTests.CommandWorker";

    static string storage = null!;
    static Worker worker = null!;

    [Before(Class)]
    public static async Task StartWorker()
    {
        storage = Path.Combine(Path.GetTempPath(), $"scry-commands-{Guid.NewGuid():N}");
        Directory.CreateDirectory(storage);
        worker = await Worker.Start(storage);
    }

    [After(Class)]
    public static async Task StopWorker()
    {
        await worker.DisposeAsync();
        try
        {
            Directory.Delete(storage, recursive: true);
        }
        catch (IOException)
        {
            // The transport may still hold a file for a moment; the folder is a temporary one.
        }
    }

    [Test]
    public async Task SendsThroughTheBusAndCompletesWithinTheWindow()
    {
        await using var server = await Server.Start("ScryTests.CommandsWithinWindow", storage, window: TimeSpan.FromSeconds(20));

        var receipts = await server.Send("ShipParcel", new {label = "Within"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
    }

    // Past the window: pending at once, and finished when the reply comes in.
    [Test]
    public async Task ARemoteWorkerCompletesTheCommand()
    {
        await using var server = await Server.Start("ScryTests.CommandsPending", storage, window: TimeSpan.Zero);

        var receipts = await server.Send("ShipParcel", new {label = "Pending"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CarriesTheHeaders()
    {
        await using var server = await Server.Start("ScryTests.CommandsHeaders", storage);
        var id = Guid.NewGuid();

        await server.Send("ShipParcel", new {label = "Headers"}, id, caller: "alice");

        var seen = ShipParcelHandler.Seen.Single(_ => _.Label == "Headers");
        using (Assert.Multiple())
        {
            await Assert.That(seen.CommandId).IsEqualTo(id.ToString("D"));
            await Assert.That(seen.Caller).IsEqualTo("alice");
        }
    }

    [Test]
    public async Task ATypedResultTravelsBack()
    {
        await using var server = await Server.Start("ScryTests.CommandsResult", storage);

        var id = Guid.NewGuid();
        var receipts = await server.Send("WeighParcel", new {grams = 21}, id);

        var final = receipts.Last();
        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(final.Result!.Value.GetProperty("grams").GetInt32()).IsEqualTo(42);
            await Assert.That(await server.ResultRows(id)).IsEquivalentTo(["Parcel[21] via result"]);
        }
    }

    // Every attempt spent, the message goes to the error queue — and the server is told it failed,
    // in the fixed words, rather than left waiting until it gives up.
    [Test]
    public async Task AHandlerThatExhaustsRetriesIsReportedAsFailed()
    {
        await using var server = await Server.Start("ScryTests.CommandsFailing", storage);

        var receipts = await server.Send("ShipParcel", new {label = "Failing", fail = true});

        var final = receipts.Last();
        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(final.Error).IsEqualTo("Command execution failed.");
        }
    }

    // Nodes sharing an endpoint's name share its queue, and a reply left there could be taken by the
    // node that did not send the command, which drops it. Made uniquely addressable, each asks for its
    // replies on a queue of its own, and a failure, sent where the reply would have gone, follows it.
    [Test]
    public async Task NodesSharingANameEachHearTheirOwnReplies()
    {
        const string name = "ScryTests.CommandsShared";
        await using var first = await Server.Start(name, storage, window: TimeSpan.Zero, instance: "first");
        await using var second = await Server.Start(name, storage, window: TimeSpan.Zero, instance: "second");

        var completed = await first.Send("ShipParcel", new {label = "SharedFirst"});
        var failed = await second.Send("ShipParcel", new {label = "SharedSecond", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(first.InstanceAddress).IsNotNull();
            await Assert.That(ShipParcelHandler.Seen.Single(_ => _.Label == "SharedFirst").ReplyTo).IsEqualTo(first.InstanceAddress);
            await Assert.That(ShipParcelHandler.Seen.Single(_ => _.Label == "SharedSecond").ReplyTo).IsEqualTo(second.InstanceAddress);
            await Assert.That(completed.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(failed.Last().Status).IsEqualTo(CommandStatus.Failed);
        }
    }

    // The reply and the change leave through the same context, after the same handlers.
    [Test]
    public async Task TheReplyAndTheChangeLeaveTogether()
    {
        await using var server = await Server.Start("ScryTests.CommandsChanges", storage);

        var receipts = await server.Send("ShipParcel", new {label = "Together"});
        var change = await server.Heard.Next();

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(change.Entities).IsEquivalentTo(["Parcel"], CollectionOrdering.Matching);
        }
    }

    // By default, what the endpoint calls a command by marker; beside that, only what it was told.
    [Test]
    public async Task TheAdapterClaimsOnlyWhatItWasTold()
    {
        await using var bare = await Server.Start("ScryTests.CommandsClaimsBare", storage);
        await using var told = await Server.Start("ScryTests.CommandsClaimsTold", storage, claims: _ => _.For<NamedChore>());

        using (Assert.Multiple())
        {
            await Assert.That(bare.Claims(typeof(ShipParcel))).IsTrue();
            await Assert.That(bare.Claims(typeof(NamedChore))).IsFalse();
            await Assert.That(bare.Claims(typeof(LocalChore))).IsFalse();
            await Assert.That(told.Claims(typeof(NamedChore))).IsTrue();
            await Assert.That(told.Claims(typeof(LocalChore))).IsFalse();
        }
    }

    // What no dispatcher claims stays with its in-process handler.
    [Test]
    public async Task AnUnclaimedCommandIsHandledInProcess()
    {
        await using var server = await Server.Start("ScryTests.CommandsLocal", storage);

        var receipts = await server.Send("LocalChore", new { });

        await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
    }

    [Test]
    public async Task TwoAdaptersClaimingOneCommandRefuseStartup()
    {
        await using var server = await Server.Start("ScryTests.CommandsTwoClaims", storage, second: true);

        var exception = Assert.ThrowsExactly<Exception>(server.EnsureDispatchable);

        await Assert.That(exception.Message).Contains("claimed by");
    }

    /// <summary>The worker: handles the commands, replies, and publishes what it saved.</summary>
    sealed class Worker(IHost host) :
        IAsyncDisposable
    {
        public static async Task<Worker> Start(string storage, string name = workerName, Action<EndpointConfiguration>? configure = null)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddScryNServiceBusBackplane();
            var endpoint = Endpoint(name, storage);
            configure?.Invoke(endpoint);
            endpoint.UseScryChanges();
            endpoint.UseScryCommands();
            builder.Services.AddNServiceBusEndpoint(endpoint);
            var host = builder.Build();
            await host.StartAsync();
            return new(host);
        }

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>A Scry server that dispatches over its own endpoint and hears the replies on it.</summary>
    sealed class Server(IHost host) :
        IAsyncDisposable
    {
        public Heard Heard { get; } = new();

        ScryProcessor Processor => host.Services.GetRequiredService<ScryProcessor>();

        public static async Task<Server> Start(
            string name,
            string storage,
            TimeSpan? window = null,
            Action<BusCommands>? claims = null,
            bool second = false,
            string? instance = null,
            Action<EndpointConfiguration>? configure = null)
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();

            // Only ever asked for its model: every command here is untargeted.
            builder.Services.AddDbContext<BusContext>(_ => _.UseSqlServer("Server=.;Database=NeverOpened"));
            // Recorded, so that what a handler says its result was made from is seen to cross the bus.
            var record = new ScryMemoryDisclosureStore();
            builder.Services.AddSingleton(record);
            builder.Services.AddScry<BusContext>(options =>
            {
                options.UseDisclosureAudit(record, _ => _.AllowAnonymous = true);
                options.AllowUnmappedSources = true;
                options.MaxPendingCommands = 10;
                options.CommandSyncWindow = window ?? TimeSpan.FromSeconds(20);
                options.UseNServiceBusCommands(claims);
                options.UseNServiceBusBackplane();
                if (second)
                {
                    options.AddDispatcher<ClaimsEverything>();
                }
            });
            builder.Services.AddSingleton<ClaimsEverything>();
            builder.Services.AddScoped<ICommandHandler<LocalChore>, LocalChoreHandler>();

            var endpoint = Endpoint(name, storage);
            configure?.Invoke(endpoint);
            if (instance is not null)
            {
                endpoint.MakeInstanceUniquelyAddressable(instance);
            }

            builder.Services.AddNServiceBusEndpoint(endpoint);
            var host = builder.Build();
            await host.StartAsync();

            var server = new Server(host);
            var changes = host.Services.GetRequiredService<ScryChanges>();
            changes.Listen(server.Heard.Add);
            await changes.Reconciled;
            return server;
        }

        public async Task<List<CommandReceipt>> Send(string command, object payload, Guid? id = null, string? caller = null)
        {
            await using var scope = host.Services.CreateAsyncScope();
            List<CommandReceipt> receipts = [];
            using var patience = new CancelSource(TimeSpan.FromSeconds(60));
            await foreach (var receipt in Receipts(scope.ServiceProvider, command, payload, id, caller, patience.Token))
            {
                receipts.Add(receipt);
            }

            return receipts;
        }

        /// <summary>The first receipt alone, for a command that nothing will finish.</summary>
        public async Task<CommandReceipt> First(string command, object payload)
        {
            await using var scope = host.Services.CreateAsyncScope();
            using var patience = new CancelSource(TimeSpan.FromSeconds(60));
            return await Receipts(scope.ServiceProvider, command, payload, id: null, caller: null, patience.Token).FirstAsync(patience.Token);
        }

        IAsyncEnumerable<CommandReceipt> Receipts(IServiceProvider services, string command, object payload, Guid? id, string? caller, Cancel cancel) =>
            Processor.SendCommand(
                CommandRequest.Create(command, id ?? Guid.NewGuid(), JsonSerializer.SerializeToElement(payload, ScryJson.Options)),
                services.GetRequiredService<BusContext>(),
                services,
                new Microsoft.AspNetCore.Http.HeaderDictionary(),
                caller,
                cancel);

        /// <summary>The rows the completed receipt of a command was recorded as carrying, as <c>Source[key] via route</c>.</summary>
        public async Task<List<string>> ResultRows(Guid id)
        {
            var record = host.Services.GetRequiredService<ScryMemoryDisclosureStore>();
            var entries = await record.ReceivedBy(null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue).ToListAsync();
            foreach (var entry in entries)
            {
                var answer = (await record.Reconstruct(entry.Event.Id))!;
                if (answer.Event.Kind == ScryDisclosureKind.CommandReceipt &&
                    answer.Request is { } request &&
                    Encoding.UTF8.GetString(request.Span).Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
                    Encoding.UTF8.GetString(answer.Units.Single().Content.Bytes.Span).Contains("\"Completed\"", StringComparison.Ordinal))
                {
                    return [.. answer.Units.Single().Entities.Select(_ => $"{_.Source}{_.Key} via {_.Via}")];
                }
            }

            return [];
        }

        /// <summary>The queue of this node's own, where the endpoint was made uniquely addressable.</summary>
        public string? InstanceAddress =>
            host.Services.GetRequiredService<ReceiveAddresses>().InstanceReceiveAddress;

        // What the adapter's own dispatcher, as UseNServiceBusCommands registered it, says it carries.
        public bool Claims(Type command) =>
            host.Services.GetRequiredService<NServiceBusDispatcher>().CanDispatch(command);

        public void EnsureDispatchable() =>
            Processor.EnsureCommandsDispatchable(host.Services);

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    static EndpointConfiguration Endpoint(string name, string storage)
    {
        var endpoint = new EndpointConfiguration(name);
        endpoint.UseSerialization<SystemJsonSerializer>();
        var routing = endpoint.UseTransport(
            new LearningTransport
            {
                StorageDirectory = storage
            });
        routing.RouteToEndpoint(typeof(ShipParcel), workerName);
        routing.RouteToEndpoint(typeof(WeighParcel), workerName);
        routing.RouteToEndpoint(typeof(NamedChore), workerName);
        routing.RouteToEndpoint(typeof(StorePhoto), claimCheckWorkerName);
        endpoint
            .Conventions()
            .DefiningCommandsAs(_ => _ == typeof(NamedChore));
        endpoint.SendFailedMessagesTo("ScryTests.CommandErrors");
        endpoint.EnableInstallers();

        // A failure is left failed, so a test about one is over when the handler has thrown once.
        endpoint.Recoverability().Immediate(_ => _.NumberOfRetries(0));
        endpoint.Recoverability().Delayed(_ => _.NumberOfRetries(0));
        return endpoint;
    }

    sealed class ClaimsEverything :
        ICommandDispatcher
    {
        public bool CanDispatch(Type command) => true;

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
            Task.CompletedTask;
    }

    sealed class Heard
    {
        Queue<ScryChange> changes = new();
        SemaphoreSlim arrived = new(0);

        public void Add(ScryChange change)
        {
            lock (changes)
            {
                changes.Enqueue(change);
            }

            arrived.Release();
        }

        public async Task<ScryChange> Next()
        {
            await Assert.That(await arrived.WaitAsync(TimeSpan.FromSeconds(30))).IsTrue().Because("No change arrived.");
            lock (changes)
            {
                return changes.Dequeue();
            }
        }
    }
}

public sealed class BusContext(Microsoft.EntityFrameworkCore.DbContextOptions<BusContext> options) :
    Microsoft.EntityFrameworkCore.DbContext(options);

/// <summary>A command the endpoint knows as one by marker, so claimed by default.</summary>
[Command]
public sealed class ShipParcel :
    ICommand
{
    public string Label { get; set; } = "";
    public bool Fail { get; set; }
}

[Command(Result = typeof(Weighed))]
public sealed class WeighParcel :
    ICommand
{
    public int Grams { get; set; }
}

public sealed class Weighed
{
    public int Grams { get; set; }
}

/// <summary>A command by the endpoint's convention alone, claimed only when named.</summary>
[Command]
public sealed class NamedChore;

/// <summary>Neither: handled where the server is.</summary>
[Command]
public sealed class LocalChore;

public sealed class LocalChoreHandler :
    ICommandHandler<LocalChore>
{
    public Task Handle(LocalChore command, ScryCommandContext context, Cancel cancel) =>
        Task.CompletedTask;
}

/// <summary>An ordinary handler: it saves, which is reported, and throws when told to.</summary>
public sealed class ShipParcelHandler(ScryChanges changes) :
    IHandleMessages<ShipParcel>
{
    public static ConcurrentQueue<(string Label, string? CommandId, string? Caller, string? ReplyTo)> Seen { get; } = new();

    public Task Handle(ShipParcel message, IMessageHandlerContext context)
    {
        Seen.Enqueue((
            message.Label,
            context.MessageHeaders.GetValueOrDefault(ScryCommandHeaders.CommandId),
            context.MessageHeaders.GetValueOrDefault(ScryCommandHeaders.Caller),
            context.MessageHeaders.GetValueOrDefault(Headers.ReplyToAddress)));
        changes.Raise(["Parcel"]);
        if (message.Fail)
        {
            throw new InvalidOperationException("The parcel could not be shipped.");
        }

        return Task.CompletedTask;
    }
}

// begin-snippet: nServiceBusResult
public sealed class WeighParcelHandler :
    IHandleMessages<WeighParcel>
{
    public Task Handle(WeighParcel message, IMessageHandlerContext context)
    {
        context.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
        return Task.CompletedTask;
    }
}
// end-snippet
