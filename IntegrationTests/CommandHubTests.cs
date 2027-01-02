/// <summary>
/// Commands over a SignalR hub, through both adapter packages at once, with nothing mapped but the hub.
/// What has to hold is that nothing is different from HTTP — the outcomes, the refusals and the
/// exceptions they surface as, the limits — except the connection, which a pending command outlives.
/// </summary>
/// <remarks>Long polling, because the test server has no sockets.</remarks>
[NotInParallel(nameof(CommandHubTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class CommandHubTests
{
    static SqlDatabase<LedgerContext> database = null!;

    [Before(Class)]
    public static async Task BuildDatabase() =>
        database = await LedgerData.Instance.Build();

    [After(Class)]
    public static async Task DropDatabase() =>
        await database.DisposeAsync();

    [Test]
    public async Task ACommandDecidedWithinTheWindowIsItsOutcome()
    {
        await using var server = await Server.Start(database);

        var outcome = await server.Client.SendCommandAsync<OpenLedgerRequest, OpenedLedger>(new() {Name = "Over the hub"});

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(outcome.Value.Id).IsGreaterThan(3);
        }
    }

    [Test]
    public async Task APendingCommandIsFollowedToItsOutcome()
    {
        await using var server = await Server.Start(database, _ => _.CommandSyncWindow = TimeSpan.Zero);
        var gate = server.Gate();
        server.Client.CommandWait = TimeSpan.FromMilliseconds(100);

        var outcome = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Cash"});
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);

        gate.SetResult();

        await Assert.That((await outcome.Completion.WaitAsync(patience)).Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    // Refused here, before anything is sent: a hub has no way to carry the bytes, and says what does.
    [Test]
    public async Task ACommandWithAFileIsNotSentOverAHub()
    {
        await using var server = await Server.Start(database);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => new ScryQuery(server.Client).Commands.SetEmployeePhoto(
                new()
                {
                    Id = 1,
                    Photo = ScryUpload.FromBytes("face.svg", "image/svg+xml", [1])
                }));

        await Assert.That(exception!.Message).Contains("send the command with a client made by ScryClient.ForHttp");
    }

    // Two clients on one connection are two of the caller's clients, as two tabs are: what one sent is
    // listed by the other from the mailbox, completed there, and acknowledged from there.
    [Test]
    public async Task TheMailboxIsFollowedOverTheHub()
    {
        var store = new ScryMemoryCommandStore();
        await using var server = await Server.Start(
            database,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.Zero;
                _.UseCommandMailbox(store, _ => _.Grace = TimeSpan.Zero);
            },
            user: "ann-hub");
        var gate = server.Gate();
        server.Client.CommandWait = TimeSpan.FromMilliseconds(100);
        await using var other = ScrySignalRClient.Create(server.Connection);
        var accepted = server.Accepted();

        var sent = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Cash"});

        // In the mailbox only once the server has accepted it, which the sender did not wait to hear.
        await accepted.WaitAsync(patience);
        await other.FollowMailboxAsync().WaitAsync(patience);
        var listed = other.PendingWork.Items.Single();
        gate.SetResult();
        var outcome = await listed.Completion.WaitAsync(patience);

        var deadline = DateTime.UtcNow + patience;
        while ((await store.Find(sent.Id, "ann-hub", Cancel.None))?.Acknowledged is null &&
               DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(listed.Id).IsEqualTo(sent.Id);
            await Assert.That(listed.SentElsewhere).IsTrue();
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That((await store.Find(sent.Id, "ann-hub", Cancel.None))!.Acknowledged).IsNotNull();
        }
    }

    // A hub whose server keeps no mailbox says so, as the HTTP routes do by not being there.
    [Test]
    public async Task AHubWithNoMailboxRefusesOne()
    {
        await using var server = await Server.Start(database, user: "ann-hub-off");

        await Assert.That(() => server.Client.FollowMailboxAsync()).ThrowsException();
    }

    // The connection goes while the command is in flight. The command does not: the server finishes
    // it, and the client asks for it again by id once there is a connection to ask on.
    [Test]
    public async Task APendingCommandOutlivesTheConnection()
    {
        await using var server = await Server.Start(database, _ => _.CommandSyncWindow = TimeSpan.Zero);
        var gate = server.Gate();
        var client = server.Client;
        client.CommandWait = TimeSpan.Zero;
        client.Reconnect = new Every(TimeSpan.FromMilliseconds(50));
        var accepted = server.Accepted();
        var reattaching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.CommandActivity += _ =>
        {
            if (_.Kind == ScryCommandActivityKind.Reattaching)
            {
                reattaching.TrySetResult();
            }
        };

        var outcome = await client.SendCommandAsync(new RenameLedgerRequest {Id = 2, Name = "Bank"});
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);

        // The client stopped waiting at once, before the server had answered. Only the server's own
        // pending answer says it accepted the command, which is what there is to ask for again.
        await accepted.WaitAsync(patience);
        await server.Connection.StopAsync();
        await reattaching.Task.WaitAsync(patience);
        gate.SetResult();
        await server.Connection.StartAsync();

        await Assert.That((await outcome.Completion.WaitAsync(patience)).Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    // As above, with the socket cut under the command rather than the connection stopped by its owner:
    // what ends the stream is then the socket's own exception, which says nothing of the command.
    [Test]
    public async Task APendingCommandOutlivesAConnectionThatWasCut()
    {
        await using var server = await Server.Start(database, _ => _.CommandSyncWindow = TimeSpan.Zero, overSocket: true);
        var gate = server.Gate();
        var client = server.Client;
        client.CommandWait = TimeSpan.Zero;
        client.Reconnect = new Every(TimeSpan.FromMilliseconds(50));
        var accepted = server.Accepted();

        var outcome = await client.SendCommandAsync(new RenameLedgerRequest {Id = 2, Name = "Bank"});
        await accepted.WaitAsync(patience);
        server.Sockets.Cut();
        gate.SetResult();

        await Assert.That((await outcome.Completion.WaitAsync(patience)).Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    [Test]
    public async Task ARowTheCallerMayNotActOnIsAFailedOutcome()
    {
        await using var server = await Server.Start(database);

        var outcome = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 3, Name = "Unlocked"});

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo(ScryCommandNotFoundException.TargetMessage);
        }
    }

    // A validator's errors cross the hub as they cross HTTP, and arrive as the same failed outcome.
    [Test]
    public async Task AnInvalidPayloadIsAFailedOutcomeAsItIsOverHttp()
    {
        await using var server = await Server.Start(database, configure: _ => _.AddCommandValidator<RenameLedger, LedgerNameValidator>());

        var outcome = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "x"});

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Errors.Single()).IsEqualTo(new(LedgerNameValidator.Message) {Member = "Name"});
        }
    }

    public sealed class LedgerNameValidator :
        ICommandValidator<RenameLedger>
    {
        public const string Message = "A ledger's name is at least two letters.";

        public ValueTask Validate(RenameLedger command, ScryCommandErrors<RenameLedger> errors, ScryPolicyContext context, Cancel cancel)
        {
            if (command.Name.Length < 2)
            {
                errors.Add(_ => _.Name, Message);
            }

            return ValueTask.CompletedTask;
        }
    }

    // A read-only server's refusal crosses the hub coded as it is over HTTP, so it arrives as the same
    // failed outcome, and the capabilities read over the hub says why for the server as a whole.
    [Test]
    public async Task AReadOnlyServerIsAFailedOutcomeAsItIsOverHttp()
    {
        await using var server = await Server.Start(database, configure: _ => _.UseReadOnlyPolicy<ClosedBooksPolicy>());

        var outcome = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Renamed"});
        await server.Client.RefreshCapabilitiesAsync();

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo(ClosedBooksPolicy.Reason);
            await Assert.That(server.Client.ReadOnly).IsEqualTo(ClosedBooksPolicy.Reason);
        }
    }

    public sealed class ClosedBooksPolicy :
        IReadOnlyPolicy
    {
        public const string Reason = "The books are closed for the year.";

        public string ReadOnly(ScryPolicyContext context) =>
            Reason;
    }

    [Test]
    public async Task AnUnknownCommandIsRejectedAsItIsOverHttp()
    {
        await using var server = await Server.Start(database);

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => server.Client.SendCommandAsync(new TeleportLedger())))!;

        using (Assert.Multiple())
        {
            await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(exception.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    [Test]
    public async Task ADenialSurfacesAsItDoesOverHttp()
    {
        await using var server = await Server.Start(database, user: "mallory");

        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Mine"}));
    }

    // SignalR bounds a message's size and nothing about what it means; the command limit is the processor's.
    [Test]
    public async Task ACommandOverTheLimitIsRefusedAsItIsOverHttp()
    {
        await using var server = await Server.Start(database, _ => _.MaxCommandBytes = 64);

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => server.Client.SendCommandAsync(new OpenLedgerRequest {Name = new('x', 200)})))!;

        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.PayloadTooLarge);
    }

    [Test]
    public async Task TheLimitOnPendingCommandsAppliesOverTheHub()
    {
        await using var server = await Server.Start(
            database,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.Zero;
                _.MaxPendingCommands = 1;
            });
        var gate = server.Gate();
        server.Client.CommandWait = TimeSpan.Zero;
        var accepted = server.Accepted();
        var held = await server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 1, Name = "Cash"});
        await Assert.That(held.Status).IsEqualTo(ScryCommandStatus.Pending);

        // The client stopped waiting before the server had answered, so until it does the one place is
        // still free, and the second command could be the one that takes it.
        await accepted.WaitAsync(patience);

        // Waited for, so that the refusal is thrown: a sender that has stopped waiting by the time one
        // arrives is told it as a failed outcome instead.
        server.Client.CommandWait = patience;
        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => server.Client.SendCommandAsync(new RenameLedgerRequest {Id = 2, Name = "Bank"})))!;
        gate.SetResult();

        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.CommandLimit);
    }

    [Test]
    public async Task TheCallerIsToldWhatItMaySend()
    {
        await using var alice = await Server.Start(database, user: "alice");
        await using var mallory = await Server.Start(database, user: "mallory");

        await alice.Client.Ready;
        await mallory.Client.Ready;

        using (Assert.Multiple())
        {
            await Assert.That(alice.Client.Can("RenameLedger")).IsTrue();
            await Assert.That(mallory.Client.Can("RenameLedger")).IsFalse();
            await Assert.That(mallory.Client.Can("OpenLedger")).IsTrue();
        }
    }

    // A hub's methods are its type's, so a server with commands off has a method that says so. Asked
    // what may be sent, it says nothing, as an HTTP host's unmapped route does — and so the client is
    // told once that its capabilities are known, rather than left never knowing them.
    [Test]
    public async Task AServerNotServingCommandsSaysSo()
    {
        await using var server = await Server.Start(database, _ => _.MaxPendingCommands = 0);
        var changed = 0;
        server.Client.CapabilitiesChanged += () => Interlocked.Increment(ref changed);

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => server.Client.SendCommandAsync(new OpenLedgerRequest {Name = "x"})))!;
        await server.Client.Ready;

        using (Assert.Multiple())
        {
            await Assert.That(exception.Body).Contains(nameof(ScryOptions.MaxPendingCommands));
            await Assert.That(server.Client.Can("OpenLedger")).IsFalse();
            await Assert.That(Volatile.Read(ref changed)).IsEqualTo(1);
        }
    }

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    // Fills the caller for each hub call, from the connection's user.
    sealed class CallerFilter :
        IHubFilter
    {
        public ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocation, Func<HubInvocationContext, ValueTask<object?>> next)
        {
            invocation.ServiceProvider.GetRequiredService<LedgerCaller>().Name = invocation.Context.User?.Identity?.Name;
            return next(invocation);
        }
    }

    sealed class Every(TimeSpan delay) :
        IScryRetryPolicy
    {
        public TimeSpan? NextDelay(ScryRetryContext context) =>
            delay;
    }

    /// <summary>A server that maps the hub and nothing else, and a client connected to it as a user.</summary>
    sealed class Server(WebApplication app, HubConnection connection, LedgerGate gate, OpenSockets sockets) :
        IAsyncDisposable
    {
        public HubConnection Connection => connection;

        public ScryClient Client { get; } = ScrySignalRClient.Create(connection);

        public OpenSockets Sockets => sockets;

        public static async Task<Server> Start(
            SqlDatabase<LedgerContext> database,
            Action<ScryOptions>? configure = null,
            string? user = null,
            bool overSocket = false)
        {
            var builder = WebApplication.CreateBuilder();
            if (overSocket)
            {
                builder.WebHost.UseUrls("http://127.0.0.1:0");
            }
            else
            {
                builder.WebHost.UseTestServer();
            }

            builder.Logging.ClearProviders();
            builder.Services.AddSignalR(_ => _.AddFilter<CallerFilter>());
            var gate = new LedgerGate();
            builder.Services.AddSingleton(gate);
            builder.Services.AddSingleton<LedgerWorker>();
            builder.Services.AddScoped<LedgerCaller>();
            builder.Services.AddDbContext<LedgerContext>(
                (services, options) => options
                    .UseSqlServer(database.ConnectionString)
                    .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));
            builder.Services.AddScry<LedgerContext>(options =>
            {
                options.AllowUnmappedSources = true;
                options.MaxPendingCommands = 100;
                options.AddDispatcher<LedgerWorker>();
                configure?.Invoke(options);
            });
            builder.Services.AddScoped<ICommandHandler<RenameLedger>, RenameLedgerHandler>();
            builder.Services.AddScoped<ICommandHandler<OpenLedger, LedgerOpened>, OpenLedgerHandler>();
            builder.Services
                .AddAuthentication("Test")
                .AddScheme<AuthenticationSchemeOptions, HeaderUserHandler>("Test", _ => { });

            var app = builder.Build();
            var sockets = new OpenSockets();
            try
            {
                if (overSocket)
                {
                    app.Use(sockets.Hold);
                }

                app.UseAuthentication();
                app.MapScryHub("/hub");
                await app.StartAsync();

                var connection = Connect(app, user, overSocket);
                await connection.StartAsync();
                return new(app, connection, gate, sockets);
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        static HubConnection Connect(WebApplication app, string? user, bool overSocket)
        {
            if (overSocket)
            {
                return OpenSockets.Connect(app);
            }

            return new HubConnectionBuilder()
                .WithUrl(
                    "http://localhost/hub",
                    options =>
                    {
                        options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
                        options.Transports = HttpTransportType.LongPolling;
                        if (user is not null)
                        {
                            options.Headers.Add(HeaderUserHandler.Header, user);
                        }
                    })
                .Build();
        }

        // Has every rename carried by the worker, and held there until the test completes what this returns.
        public TaskCompletionSource Gate()
        {
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.Held = held;
            return held;
        }

        // Completes when the server answers a command pending, which says it was accepted. A pending
        // outcome does not: the client gives one as soon as it stops waiting. Asked for before sending.
        public Task Accepted()
        {
            var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Client.CommandActivity += _ =>
            {
                if (_.Kind == ScryCommandActivityKind.Pending)
                {
                    accepted.TrySetResult();
                }
            };
            return accepted.Task;
        }

        public async ValueTask DisposeAsync()
        {
            gate.Held?.TrySetResult();
            await Client.DisposeAsync();
            await connection.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}

/// <summary>A command no server holds, as a client generated against another model would send it.</summary>
[ScryCommand("TeleportLedger")]
public sealed class TeleportLedger;
