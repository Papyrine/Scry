// These drive a live query's enumerator by hand and end it by disposing it, which is what the
// await using below is for — a live query runs "until cancel is cancelled or the enumeration is
// abandoned", and these abandon it. Where a token is wanted it goes to the call that opens the
// query, whose own parameter carries it into the iterator.
// ReSharper disable MethodSupportsCancellation

/// <summary>
/// The same generated queries, round-tripped over a SignalR hub instead of HTTP: both adapter
/// packages at once, with nothing mapped but the hub. What has to hold is that nothing is different —
/// the rows, the failures and the exceptions they surface as, the limits — except the connection.
/// </summary>
/// <remarks>
/// Long polling, because the test server has no sockets. The hub protocol above it is the same
/// whichever transport carries it.
/// </remarks>
[NotInParallel(nameof(SignalRTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class SignalRTests
{
    static SqlDatabase<SampleContext> database = null!;

    [Before(Class)]
    public static async Task BuildDatabase() =>
        database = await SampleData.Instance.Build();

    [After(Class)]
    public static async Task DropDatabase() =>
        await database.DisposeAsync();

    record NameRow(string Name);

    [Test]
    public async Task RowsAScalarAndASingleRowComeBack()
    {
        await using var server = await Server.Start(database);

        var names = await server.Query.Employee
            .Where(_ => _.Active)
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name))
            .ToListAsync();
        var count = await server.Query.Department.CountAsync();
        var first = await server.Query.Employee
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name))
            .FirstOrDefaultAsync();

        using (Assert.Multiple())
        {
            await Assert.That(names.Select(_ => _.Name)).IsEquivalentTo(["Aaron", "Alice", "Carol"], CollectionOrdering.Matching);
            await Assert.That(count).IsEqualTo(2);
            await Assert.That(first?.Name).IsEqualTo("Aaron");
        }
    }

    [Test]
    public async Task ABatchComesBack()
    {
        await using var server = await Server.Start(database);
        var batch = server.Client.Batch();

        var names = server.Query.Employee
            .Where(_ => _.Active)
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name))
            .InBatch(batch)
            .ToListAsync();
        var count = server.Query.Department
            .InBatch(batch)
            .CountAsync();
        await batch.SendAsync();

        using (Assert.Multiple())
        {
            await Assert.That((await names).Select(_ => _.Name)).IsEquivalentTo(["Aaron", "Alice", "Carol"], CollectionOrdering.Matching);
            await Assert.That(await count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task RowsAreStreamed()
    {
        await using var server = await Server.Start(database);
        List<string> names = [];

        await foreach (var row in server.Query.Employee
                           .Where(_ => _.Active)
                           .OrderBy(_ => _.Name)
                           .Select(_ => new NameRow(_.Name))
                           .ToAsyncEnumerable())
        {
            names.Add(row.Name);
        }

        await Assert.That(names).IsEquivalentTo(["Aaron", "Alice", "Carol"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ALiveQueryIsAnsweredAgainWhenItChanges()
    {
        await using var server = await Server.Start(database);
        await using var answers = server.Query.Order
            .LiveCount(_ => _.Region == "HubLive")
            .GetAsyncEnumerator();

        await Assert.That(await Next(answers)).IsTrue();
        await Assert.That(answers.Current).IsZero();

        await server.AddOrder("HubLive");

        await Assert.That(await Next(answers)).IsTrue();
        await Assert.That(answers.Current).IsEqualTo(1);
    }

    // A live query asked while the hub connection is down — as the client asks again at once when a
    // connection ends, before it is back — is refused as a call on a closed connection. That is a
    // connection failure to ask again past, as it is for a pending command, not one that ends the live
    // query. Asked on a stopped connection here because stopping one does not end its streams in this
    // host, so the drop itself cannot be what leads to the asking.
    [Test]
    public async Task ALiveQueryOutlivesTheConnection()
    {
        await using var server = await Server.Start(database);
        server.Client.Reconnect = new Every(TimeSpan.FromMilliseconds(50));
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var down = new TaskCompletionSource<ScrySubscriptionState>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Client.LiveActivity += _ =>
        {
            seen.Enqueue($"{_.State} {_.Failure?.GetType().Name}");
            if (_ is {State: ScrySubscriptionState.Reconnecting, Failure: IOException} or {State: ScrySubscriptionState.Faulted})
            {
                down.TrySetResult(_.State);
            }
        };

        await server.Connection.StopAsync();
        await using var answers = server.Query.Order
            .LiveCount(_ => _.Region == "HubReconnect")
            .GetAsyncEnumerator();
        var moving = Next(answers);
        await Task.WhenAny(down.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        await Assert.That(down.Task.IsCompleted).IsTrue().Because(string.Join(" | ", seen));
        await Assert.That(await down.Task).IsEqualTo(ScrySubscriptionState.Reconnecting);

        await server.Connection.StartAsync();
        await Assert.That(await moving).IsTrue();
        await Assert.That(answers.Current).IsZero();
    }

    // A server closes a connection it has heard nothing from — a laptop that slept, a tab the browser
    // held back — and says so with an error. SignalR ends every stream on it with a HubException, the
    // type it also uses for a call the hub refused, and then connects again by itself. The live query
    // has to be asked again on the new connection, or it hears nothing more.
    [Test]
    public async Task ALiveQueryOutlivesAConnectionTheServerClosed()
    {
        // Well inside the fifteen seconds a client lets pass before it says it is still there.
        await using var server = await Server.Start(database, hub: _ => _.ClientTimeoutInterval = TimeSpan.FromSeconds(3), overSocket: true);
        server.Connection.Reconnecting += _ =>
        {
            // Heard from often enough once it is back, so that it is closed once.
            server.Connection.KeepAliveInterval = TimeSpan.FromMilliseconds(100);
            return Task.CompletedTask;
        };

        await GoesOnPastALostConnection(server, "HubClosed", () => {});
    }

    // Cut with nothing said, as when the network fails or the server dies. The socket's own exception
    // is what ends the streams then, and it is a connection lost as much as any other.
    [Test]
    public async Task ALiveQueryOutlivesAConnectionThatWasCut()
    {
        await using var server = await Server.Start(database, overSocket: true);

        await GoesOnPastALostConnection(server, "HubCut", server.Sockets.Cut);
    }

    static async Task GoesOnPastALostConnection(Server server, string region, Action lose)
    {
        server.Client.Reconnect = new Every(TimeSpan.FromMilliseconds(50));
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Connection.Reconnected += _ =>
        {
            reconnected.TrySetResult();
            return Task.CompletedTask;
        };
        await using var answers = server.Query.Order
            .LiveCount(_ => _.Region == region)
            .GetAsyncEnumerator();
        await Assert.That(await Next(answers)).IsTrue();
        await Assert.That(answers.Current).IsZero();

        lose();
        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await server.AddOrder(region);

        // An answer asked again for may repeat the last one, so the count is waited for rather than
        // expected as the next answer.
        while (answers.Current == 0)
        {
            await Assert.That(await Next(answers)).IsTrue();
        }

        await Assert.That(answers.Current).IsEqualTo(1);
    }

    // The same exception type as a connection the server closed, and not the same thing: the hub was
    // reached and said no, and would say it again.
    [Test]
    public async Task ACallTheHubRefusesIsNotAskedAgain()
    {
        await using var server = await Server.Start(database, hub: _ => _.AddFilter(new Refusing()), overSocket: true);
        server.Client.Reconnect = new Every(TimeSpan.FromMilliseconds(50));
        await using var answers = server.Query.Order.LiveCount().GetAsyncEnumerator();

        var exception = (await Assert.ThrowsExactlyAsync<HubException>(() => Next(answers)))!;

        await Assert.That(exception.Message).Contains("Not for you.");
    }

    sealed class Refusing :
        IHubFilter
    {
        public ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next) =>
            throw new HubException("Not for you.");
    }

    sealed class Every(TimeSpan delay) :
        IScryRetryPolicy
    {
        public TimeSpan? NextDelay(ScryRetryContext context) =>
            delay;
    }

    // Caught by the code that catches it over HTTP: the same type, and the same code on it.
    [Test]
    public async Task ARejectionSurfacesAsItDoesOverHttp()
    {
        await using var server = await Server.Start(database);

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(
            () => server.Client.Source<NameRow>("Nothing").ToListAsync()))!;

        using (Assert.Multiple())
        {
            await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(exception.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    [Test]
    public async Task ARejectionMidStreamSurfacesAsItDoesOverHttp()
    {
        await using var server = await Server.Start(database);

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(
            async () =>
            {
                await foreach (var _ in server.Client.Source<NameRow>("Nothing").ToAsyncEnumerable())
                {
                }
            }))!;

        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Validation);
    }

    // The sample model renames nothing, so a drifted client's stream is asked of the binary fixture's
    // model, where DocumentKind.Draft used to be Sketch. The hub's begin marker carries the rename as
    // the alias table, exactly as the stream endpoint's does, and a client generated before the rename
    // has to be handed it with every row — and the stamp beside it — or its rows throw over the hub
    // where they read over HTTP.
    [Test]
    public async Task ADriftedClientsStreamOverTheHubResolvesARenamedEnumValue()
    {
        await using var server = await BinaryServer.Start();
        var stale = ScrySignalRClient.Create(server.Connection);
        stale.SchemaStamp = "stamp-from-before-the-rename";

        var kinds = new List<Stale.DocumentKind>();
        await foreach (var row in stale.Source<Stale.Doc>("Document", ["Id", "Name", "Kind"])
                           .OrderBy(_ => _.Id)
                           .ToAsyncEnumerable())
        {
            kinds.Add(row.Kind);
        }

        using (Assert.Multiple())
        {
            await Assert.That(kinds).IsEquivalentTo([Stale.DocumentKind.Sketch, Stale.DocumentKind.Final], CollectionOrdering.Matching);
            await Assert.That(stale.SchemaStale).IsTrue();
        }
    }

    // The hub is handed a string and reads it with Scry's own reader. Bound by the hub's serializer
    // instead, a member the vocabulary does not name would have been skipped rather than refused.
    [Test]
    public async Task ARequestIsReadByScryAndNotByTheHub()
    {
        await using var server = await Server.Start(database);

        var answer = await server.Connection.InvokeAsync<string>(
            ScryHubProtocol.Query,
            """{"version":1,"root":"Department","pipeline":[{"$type":"count"}],"smuggled":true}""");
        var marker = ScryJson.DeserializeMarker(Encoding.UTF8.GetBytes(answer));

        using (Assert.Multiple())
        {
            await Assert.That(marker.Kind).IsEqualTo(ScryStream.Error);
            await Assert.That(marker.Code).IsEqualTo(ScryErrorCode.WireFormat);
        }
    }

    // SignalR puts no bound of its own on how many streams one client starts. The processor's does.
    [Test]
    public async Task TheLimitOnLiveQueriesAppliesOverTheHub()
    {
        await using var server = await Server.Start(database, _ => _.MaxSubscriptions = 1);
        server.Client.Reconnect = new GivesUp();
        await using var held = server.Query.Order.LiveCount().GetAsyncEnumerator();
        await Assert.That(await Next(held)).IsTrue();

        await using var refused = server.Query.Order.LiveCount().GetAsyncEnumerator();
        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await refused.MoveNextAsync()))!;

        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.SubscriptionLimit);
    }

    // A caller's own limit counts the caller ScryOptions.Caller names, over the hub as over HTTP:
    // a connection with no authenticated user is still the caller the server says it is, so it
    // cannot hold more live queries than that caller may by opening them over the hub.
    [Test]
    public async Task ACallersLimitOverTheHubIsTheCallerTheServerNames()
    {
        await using var server = await Server.Start(
            database,
            options =>
            {
                options.MaxSubscriptionsPerCaller = 1;
                options.Caller = _ => "alice";
            });
        server.Client.Reconnect = new GivesUp();
        await using var held = server.Query.Order.LiveCount().GetAsyncEnumerator();
        await Assert.That(await Next(held)).IsTrue();

        await using var refused = server.Query.Order.LiveCount().GetAsyncEnumerator();
        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await refused.MoveNextAsync()))!;

        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.SubscriptionLimit);
    }

    // The hub hands back strings it holds whole, so the bound on what a response may carry applies to
    // it as it does over HTTP — to a query, to each entry of a batch, and to a stream as it goes.
    [Test]
    public async Task TheResponseLimitAppliesOverTheHub()
    {
        await using var server = await Server.Start(database, _ => _.MaxResponseBytes = 30);
        var names = server.Query.Employee
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name));

        var single = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => names.ToListAsync()))!;

        var batch = server.Client.Batch();
        var entry = names.InBatch(batch).ToListAsync();
        await batch.SendAsync();
        var batched = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => entry))!;

        var streamed = (await Assert.ThrowsExactlyAsync<ScryRequestException>(
            async () =>
            {
                await foreach (var _ in names.ToAsyncEnumerable())
                {
                }
            }))!;

        using (Assert.Multiple())
        {
            await Assert.That(single.Body).Contains("larger than this server allows (30 bytes)");
            await Assert.That(batched.Body).Contains("larger than this server allows (30 bytes)");
            await Assert.That(streamed.Code).IsEqualTo(ScryErrorCode.Validation);
        }
    }

    // The same for the rows a list may hold, but for a stream, which has a limit of its own.
    [Test]
    public async Task TheListRowLimitAppliesOverTheHub()
    {
        await using var server = await Server.Start(database, _ => _.MaxListRows = 3);
        var names = server.Query.Employee
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name));

        var single = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => names.ToListAsync()))!;

        var batch = server.Client.Batch();
        var few = names.Take(3).InBatch(batch).ToListAsync();
        var entry = names.InBatch(batch).ToListAsync();
        await batch.SendAsync();
        var batched = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => entry))!;

        await using var live = names.Live().GetAsyncEnumerator();
        var watched = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await live.MoveNextAsync()))!;

        var streamed = 0;
        await foreach (var _ in names.ToAsyncEnumerable())
        {
            streamed++;
        }

        using (Assert.Multiple())
        {
            await Assert.That(single.Body).Contains("more than the maximum of 3 rows");
            await Assert.That(single.Code).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(await few).Count().IsEqualTo(3);
            await Assert.That(batched.Body).Contains("more than the maximum of 3 rows");
            await Assert.That(watched.Body).Contains("more than the maximum of 3 rows");
            await Assert.That(streamed).IsGreaterThan(3);
        }
    }

    // A stream's own limit, which ends it with the rows before it handed on and leaves a list alone.
    [Test]
    public async Task TheStreamRowLimitAppliesOverTheHub()
    {
        await using var server = await Server.Start(database, _ => _.MaxStreamRows = 3);
        var names = server.Query.Employee
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name));

        var listed = await names.ToListAsync();
        var streamed = new List<NameRow>();
        var ended = (await Assert.ThrowsExactlyAsync<ScryRequestException>(
            async () =>
            {
                await foreach (var row in names.ToAsyncEnumerable())
                {
                    streamed.Add(row);
                }
            }))!;

        using (Assert.Multiple())
        {
            await Assert.That(ended.Message).Contains("more than the maximum of 3 streamed rows");
            await Assert.That(ended.Code).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(listed).Count().IsGreaterThan(3);
            await Assert.That(streamed).IsEquivalentTo(listed.Take(3), CollectionOrdering.Matching);
        }
    }

    // Stopping the enumeration stops the hub's stream, which ends the subscription and gives its
    // place back. The second one waits for that, asking again under the default policy.
    [Test]
    public async Task AbandoningALiveQueryEndsItOnTheServer()
    {
        await using var server = await Server.Start(database, _ => _.MaxSubscriptions = 1);
        await using (var held = server.Query.Order.LiveCount().GetAsyncEnumerator())
        {
            await Assert.That(await Next(held)).IsTrue();
        }

        await using var again = server.Query.Order.LiveCount().GetAsyncEnumerator();

        await Assert.That(await Next(again)).IsTrue();
    }

    [Test]
    public async Task AServerNotServingLiveQueriesSaysSoAndIsNotAskedAgain()
    {
        await using var server = await Server.Start(database, _ => _.MaxSubscriptions = 0);
        await using var answers = server.Query.Order.LiveCount().GetAsyncEnumerator();

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await answers.MoveNextAsync()))!;

        await Assert.That(exception.Body).Contains(nameof(ScryOptions.MaxSubscriptions));
    }

    // Nothing here maps MapScry, so nothing but MapScryHub could have run the startup checks.
    [Test]
    public async Task TheStartupChecksRunWithoutTheHttpEndpoints()
    {
        var exception = (await Assert.ThrowsExactlyAsync<Exception>(
            async () =>
            {
                await using var server = await Server.Start(
                    database,
                    _ => _.AddPolicy<Sample.Model.Order, UnconstructablePolicy>());
            }))!;

        await Assert.That(exception.Message).Contains(nameof(UnconstructablePolicy));
    }

    // At its lifetime a live query's stream ends, as the held HTTP response does, and the client asks
    // again over the same connection: a new invocation with a new scope.
    [Test]
    public async Task ALiveQueryEndsAtItsLifetime()
    {
        await using var server = await Server.Start(database, _ => _.SubscriptionLifetime = TimeSpan.FromMilliseconds(300));
        await using var answers = server.Connection
            .StreamAsync<string>(ScryHubProtocol.Subscribe, """{"version":1,"root":"Order","pipeline":[{"$type":"count"}]}""")
            .GetAsyncEnumerator();

        await Assert.That(await Next(answers)).IsTrue();
        await Assert.That(await Next(answers)).IsFalse();
    }

    [Test]
    public async Task ALiveQueryIsAskedAgainPastItsLifetime()
    {
        await using var server = await Server.Start(database, _ => _.SubscriptionLifetime = TimeSpan.FromMilliseconds(300));
        await using var answers = server.Query.Order
            .LiveCount(_ => _.Region == "HubLifetime")
            .GetAsyncEnumerator();
        await Assert.That(await Next(answers)).IsTrue();
        await Assert.That(answers.Current).IsZero();

        await Task.Delay(TimeSpan.FromSeconds(1));
        await server.AddOrder("HubLifetime");

        // An answer asked again for may repeat the last one, so the count is waited for rather than
        // expected as the next answer.
        while (answers.Current == 0)
        {
            await Assert.That(await Next(answers)).IsTrue();
        }

        await Assert.That(answers.Current).IsEqualTo(1);
    }

    // A hub connection is authenticated once, when it is opened. When the ticket that opened it
    // expires, the connection is closed, so the client has to connect afresh to keep going.
    [Test]
    public async Task AnExpiredTicketClosesTheConnection()
    {
        await using var server = await Server.Start(database, configure: null, ticketExpires: DateTimeOffset.UtcNow + TimeSpan.FromSeconds(2));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Connection.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await using var answers = server.Connection
            .StreamAsync<string>(ScryHubProtocol.Subscribe, """{"version":1,"root":"Order","pipeline":[{"$type":"count"}]}""")
            .GetAsyncEnumerator();
        await Assert.That(await Next(answers)).IsTrue();

        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await Assert.That(server.Connection.State).IsEqualTo(HubConnectionState.Disconnected);
    }

    [Test]
    public async Task AuthorizationOnTheHubRefusesTheConnection() =>
        await Assert.ThrowsExactlyAsync<HttpRequestException>(
            async () =>
            {
                await using var server = await Server.Start(database, configure: null, refuseEveryone: true);
            });

    static Task<bool> Next<T>(IAsyncEnumerator<T> answers) =>
        answers.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

    sealed class GivesUp :
        IScryRetryPolicy
    {
        public TimeSpan? NextDelay(ScryRetryContext context) =>
            null;
    }

    /// <summary>A server that maps the hub and nothing else, and a client connected to it.</summary>
    sealed class Server(WebApplication app, HubConnection connection, OpenSockets sockets) :
        IAsyncDisposable
    {
        public HubConnection Connection => connection;

        public ScryClient Client { get; } = ScrySignalRClient.Create(connection);

        public ScryQuery Query => new(Client);

        public OpenSockets Sockets => sockets;

        // Over a socket, the server is a real one: a test server has none, and a client that long polls
        // instead is heard from with every poll, so it is never given up on.
        public static async Task<Server> Start(
            SqlDatabase<SampleContext> database,
            Action<ScryOptions>? configure = null,
            bool refuseEveryone = false,
            DateTimeOffset? ticketExpires = null,
            Action<HubOptions>? hub = null,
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
            builder.Services.AddSignalR(_ => hub?.Invoke(_));
            builder.Services.AddDbContext<SampleContext>(
                (services, options) => options
                    .UseSqlServer(database.ConnectionString)
                    .AddInterceptors(services.GetRequiredService<ScryChangeInterceptor>()));
            builder.Services.AddScry<SampleContext>(options =>
            {
                options.AddPocoSource(_ => Sample.Model.Holiday.Seed());
                options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
                options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
                options.MaxSubscriptions = 10;
                options.SubscriptionThrottle = TimeSpan.Zero;
                options.SubscriptionPollInterval = null;
                configure?.Invoke(options);
            });

            if (refuseEveryone)
            {
                builder.Services
                    .AddAuthentication("Test")
                    .AddScheme<AuthenticationSchemeOptions, NobodyHandler>("Test", _ => { });
                builder.Services.AddAuthorization();
            }
            else if (ticketExpires is { } expires)
            {
                builder.Services
                    .AddAuthentication("Test")
                    .AddScheme<TicketOptions, TicketHandler>("Test", _ => _.Expires = expires);
            }

            var app = builder.Build();
            var sockets = new OpenSockets();
            try
            {
                if (overSocket)
                {
                    app.Use(sockets.Hold);
                }

                if (refuseEveryone)
                {
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.MapScryHub("/hub").RequireAuthorization();
                }
                else
                {
                    if (ticketExpires is not null)
                    {
                        app.UseAuthentication();
                    }

                    app.MapScryHub("/hub");
                }

                await app.StartAsync();

                var connection = Connect(app, overSocket);
                await connection.StartAsync();
                return new(app, connection, sockets);
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        static HubConnection Connect(WebApplication app, bool overSocket)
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
                    })
                .Build();
        }

        public async Task AddOrder(string region)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<SampleContext>();
            context.Orders.Add(
                new()
                {
                    Region = region
                });
            await context.SaveChangesAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    sealed class NobodyHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) :
        AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(AuthenticateResult.NoResult());
    }

    sealed class TicketOptions :
        AuthenticationSchemeOptions
    {
        public DateTimeOffset Expires { get; set; }
    }

    /// <summary>
    /// Authenticates everyone, with a ticket that expires at one fixed moment however many requests
    /// ask: long polling authenticates every poll, and a ticket made afresh for each would never lapse.
    /// </summary>
    sealed class TicketHandler(
        IOptionsMonitor<TicketOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) :
        AuthenticationHandler<TicketOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = new ClaimsPrincipal(
                new ClaimsIdentity([new("name", "reader")], "Test", "name", "role"));
            var properties = new AuthenticationProperties
            {
                ExpiresUtc = Options.Expires
            };
            return Task.FromResult(AuthenticateResult.Success(new(principal, properties, "Test")));
        }
    }

    /// <summary>The model a client generated before DocumentKind.Sketch became Draft reads with.</summary>
    static class Stale
    {
        public enum DocumentKind
        {
            Sketch,
            Final
        }

        // ReSharper disable once NotAccessedPositionalProperty.Local
        public record Doc(int Id, string Name, DocumentKind Kind);
    }

    /// <summary>
    /// A server over the binary fixture's model that maps the hub and nothing else, and a connection to
    /// it. The database is one row of each kind, so a stream reads both values of the renamed enum.
    /// </summary>
    sealed class BinaryServer(WebApplication app, HubConnection connection, SqlDatabase<BinaryContext> database) :
        IAsyncDisposable
    {
        // A LocalDB instance of its own: the binary fixture builds this model's template in the default
        // one from a seed of its own, and two builds of one template at once deadlock inside SQL Server.
        static SqlInstance<BinaryContext> sqlInstance = new(
            constructInstance: _ => new(_.Options),
            buildTemplate: async context =>
            {
                await context.Database.EnsureCreatedAsync();
                context.Documents.AddRange(
                    new() {Name = "sketched", Kind = DocumentKind.Draft},
                    new() {Name = "finished", Kind = DocumentKind.Final});
                await context.SaveChangesAsync();
            },
            storage: Storage.FromSuffix<BinaryContext>("Hub"));

        public HubConnection Connection => connection;

        public static async Task<BinaryServer> Start()
        {
            var database = await sqlInstance.Build();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddSignalR();
            builder.Services.AddDbContext<BinaryContext>(_ => _.UseSqlServer(database.ConnectionString));
            builder.Services.AddScry<BinaryContext>(_ => _.AllowUnmappedSources = true);

            var app = builder.Build();
            try
            {
                app.MapScryHub("/hub");
                await app.StartAsync();

                var connection = new HubConnectionBuilder()
                    .WithUrl(
                        "http://localhost/hub",
                        options =>
                        {
                            options.HttpMessageHandlerFactory = _ => app.GetTestServer().CreateHandler();
                            options.Transports = HttpTransportType.LongPolling;
                        })
                    .Build();
                await connection.StartAsync();
                return new(app, connection, database);
            }
            catch
            {
                await app.DisposeAsync();
                await database.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}

/// <summary>Never constructible: no parameterless constructor, and nothing registers what it asks for.</summary>
public sealed class UnconstructablePolicy(UnconstructablePolicy.Missing missing) :
    IReturnablePolicy<Sample.Model.Order>
{
    public sealed class Missing;

    public Missing Dependency { get; } = missing;

    public IQueryable<Sample.Model.Order> Filter(IQueryable<Sample.Model.Order> source, ScryPolicyContext context) =>
        source;
}
