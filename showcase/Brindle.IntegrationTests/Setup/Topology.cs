using Brindle.Model;

/// <summary>
/// Brindle, running: one database, two API nodes over it, and the gateway in front of them. Each is
/// its own process. A test reaches it through <see cref="Url"/>, the gateway's address, as a caller
/// would, and can also go to a node directly to say something about that node.
/// </summary>
public class Topology :
    IAsyncInitializer,
    IAsyncDisposable
{
    // Numbers each launch, to name its database. Building a name a live topology holds would take
    // its database away from under it.
    static int launches;

    // What a deployment keeps as a secret and hands to every node: the key a paging cursor is sealed
    // with. One for the topology, so that either node can carry on a page the other began.
    readonly string cursorKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // And the key the record's addresses are made under, which the audit host needs to read them by.
    readonly string recordKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    SqlDatabase<ClaimsContext> database = null!;

    string record = null!;

    string messages = null!;

    /// <summary>The process that does the work the API hands on.</summary>
    public HostProcess Worker { get; private set; } = null!;

    /// <summary>The API nodes, in the order the gateway lists them.</summary>
    public IReadOnlyList<HostProcess> Nodes { get; private set; } = [];

    public HostProcess Gateway { get; private set; } = null!;

    /// <summary>The host the record is read back through.</summary>
    public HostProcess Audit { get; private set; } = null!;

    /// <summary>The key the topology's agent presents. It asks as the fraud analyst.</summary>
    public const string AgentKey = "a-key-issued-to-the-claims-assistant";

    /// <summary>
    /// The record, read as the audit host reads it and past it: the same database, under the same key.
    /// </summary>
    public IScryDisclosureReader Record()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddSqlServerDisclosureRecord(
            record,
            _ => _.CreateTables = false,
            _ => _.AddressKey = Convert.FromBase64String(recordKey));
        return Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IScryDisclosureReader>(
            Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services));
    }

    /// <summary>The address a caller uses: the gateway's.</summary>
    public string Url => Gateway.Url;

    public string ConnectionString => database.ConnectionString;

    // begin-snippet: brindleTopology
    public async Task InitializeAsync()
    {
        var launch = Interlocked.Increment(ref launches);
        database = await TestDatabase.Build($"Launch{launch}");

        // The queues and the mailbox, in a database of their own, made as the migrator makes them.
        messages = await TestDatabase.Messages($"Launch{launch}Messages");

        // The record of what is sent, in a third: beside the claims, every answer recorded would
        // be a write there, and no client would be told its copy still stands.
        record = await TestDatabase.Record($"Launch{launch}Record");

        Worker = await HostProcess.Start("Brindle.Worker", "/health/ready", Settings("worker"));
        Nodes = await Task.WhenAll(StartNode("node-a"), StartNode("node-b"));
        Audit = await HostProcess.Start("Brindle.Audit", "/health/ready", Settings("audit"));

        Gateway = await HostProcess.Start(
            "Brindle.Gateway",
            "/health/live",
            new Dictionary<string, string?>
            {
                ["Gateway:Api"] = string.Join(';', Nodes.Select(_ => _.Url)),
                ["Gateway:Audit"] = Audit.Url,

                // The customer portal, as this project's build left it.
                ["Gateway:Portal"] = Builds.Portal,

                // Asked every second, so that a test of a node leaving is not mostly waiting.
                ["Gateway:HealthSeconds"] = "1",

                // In Development every file is served to be asked for again, so that an edit shows
                // at once. These tests run the build a deployment runs, and are told what it tells
                // a browser to keep.
                ["EnableStaticAssetsDevelopmentCaching"] = "true",
                ["Logging:LogLevel:Default"] = "Warning"
            });
    }

    Task<HostProcess> StartNode(string name) =>
        HostProcess.Start("Brindle.Api", "/health/ready", Settings(name));

    /// <summary>What every host of this topology is started with, for a test that starts one more.</summary>
    public virtual Dictionary<string, string?> Settings(string name) =>
        new()
        {
            [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = database.ConnectionString,
            [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
            [$"ConnectionStrings:{BrindleDatabase.RecordConnectionName}"] = record,
            [Brindle.Server.BrindleRecord.KeySetting] = recordKey,
            ["Messaging:Transport"] = "SqlServer",
            ["Brindle:Node"] = name,
            ["Brindle:CursorKey"] = cursorKey,
            ["Brindle:Lens:Explain"] = "true",
            ["Brindle:Lens:Delay"] = "true",
            ["Brindle:Explorer"] = "true",
            ["Brindle:Agents:0:Name"] = "claims-assistant",
            ["Brindle:Agents:0:Key"] = AgentKey,
            ["Brindle:Agents:0:As"] = "dana",

            // The moment the seed was written at, so that what a test writes is dated the same on
            // every run, and reads on a page as the browser's pinned clock expects.
            ["Brindle:Clock"] = Seed.ReferenceTime.ToString("O", CultureInfo.InvariantCulture),

            // The stand-ins for the bank and the screening run, slow enough to be seen waiting.
            ["Brindle:Work:BankDelay"] = BankDelay.ToString(),
            ["Brindle:Work:ScreeningDelay"] = "00:00:01",
            ["Logging:LogLevel:Default"] = "Warning"
        };
    // end-snippet

    /// <summary>How long the stand-in for the bank takes over a payment.</summary>
    protected virtual TimeSpan BankDelay => TimeSpan.FromSeconds(2);

    /// <summary>How long a test's client waits for a command before it answers that it is pending.</summary>
    public static readonly TimeSpan CommandPatience = TimeSpan.FromMinutes(1);

    /// <summary>Signs in through the gateway, and hands back what a front end would then hold.</summary>
    public Task<Desk> As(string login) =>
        As(login, Url);

    /// <summary>Signs in at one address: the gateway's, or a node's own.</summary>
    public static async Task<Desk> As(string login, string origin, CookieContainer? cookies = null)
    {
        var answered = new AnsweredBy(cookies ?? new());
        var http = new HttpClient(answered)
        {
            BaseAddress = new(origin + "/")
        };
        var session = await new SessionClient(http).SignIn(login);
        var scry = ScryClient.ForHttp(http, Routes.Query);

        // A client answers a command as pending once it has waited three seconds for the server,
        // which is how long the staff app keeps a button waiting and is no test's subject. Five
        // processes and a browser share a build machine, and there a command handled in its
        // request has taken longer than that to be answered: the test was told pending for work
        // that then finished. So a test's client waits, and a test that is about a command still
        // pending says how soon it wants to be told.
        scry.CommandWait = CommandPatience;
        return new(http, scry, new(scry), session, answered);
    }

    /// <summary>A client at that address which has not signed in, holding those cookies.</summary>
    public static HttpClient Client(string origin, CookieContainer cookies) =>
        new(new AnsweredBy(cookies))
        {
            BaseAddress = new(origin + "/")
        };

    /// <summary>
    /// Waits until everything the nodes have recorded can be read back. An answer is accepted into
    /// the record before it is sent, and moved to where it is read from a moment after.
    /// </summary>
    public async Task RecordSettled()
    {
        // By the clock and not by a count of looks: on a busy machine a look takes its own time.
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < RecordPatience)
        {
            await using var connection = new SqlConnection(record);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM [scry].[DisclosureOutbox]";
            if ((int) (await command.ExecuteScalarAsync())! == 0)
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException(
            $"""
             The record still had answers waiting to be moved on after {RecordPatience.TotalSeconds:0} seconds.
             {await RecordStalled()}
             """);
    }

    static readonly TimeSpan RecordPatience = TimeSpan.FromMinutes(1);

    // What the record's database says of itself where nothing moved it on: a node keeps why its last
    // move failed to itself, so this is all a failed test has to go by. What is waiting, every
    // statement running there with what it waits on, and every session holding a transaction open,
    // which is where the lock that makes one mover at a time is held.
    async Task<string> RecordStalled()
    {
        var found = new StringBuilder();
        try
        {
            await using var connection = new SqlConnection(record);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
                SELECT CONCAT(COUNT(*), ' waiting, ', ISNULL(SUM(CAST([Unreadable] AS int)), 0), ' unreadable, the oldest accepted ', DATEDIFF(second, MIN([AcceptedAt]), SYSDATETIMEOFFSET()), ' seconds ago')
                FROM [scry].[DisclosureOutbox];
                SELECT CONCAT('running: session ', r.session_id, ' (', s.program_name, ') ', r.status, ', waiting ', r.wait_time, ' ms on ', ISNULL(r.wait_type, 'nothing'), ', blocked by ', r.blocking_session_id, ': ', LEFT(t.text, 300))
                FROM sys.dm_exec_requests r
                JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
                CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) t
                WHERE r.database_id = DB_ID() AND r.session_id <> @@SPID;
                SELECT CONCAT('holding a transaction: session ', s.session_id, ' (', s.program_name, ') ', s.status, ', last asked ', DATEDIFF(second, s.last_request_start_time, SYSDATETIME()), ' seconds ago: ', LEFT(t.text, 300))
                FROM sys.dm_exec_sessions s
                JOIN sys.dm_exec_connections c ON c.session_id = s.session_id
                CROSS APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) t
                WHERE s.database_id = DB_ID() AND s.open_transaction_count > 0 AND s.session_id <> @@SPID;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            do
            {
                while (await reader.ReadAsync())
                {
                    found.AppendLine(reader.GetString(0));
                }
            } while (await reader.NextResultAsync());
        }
        catch (SqlException exception)
        {
            found.AppendLine($"The database could not say why: {exception.Message}");
        }

        return found.ToString();
    }

    /// <summary>A client that presents the agent's key, at that address, and holds no cookie.</summary>
    public static HttpClient Agent(string origin)
    {
        var http = new HttpClient
        {
            BaseAddress = new(origin + "/")
        };
        http.DefaultRequestHeaders.Authorization = new("Bearer", AgentKey);
        return http;
    }

    /// <summary>Asks the database one thing, past the API: for a test to check what was written.</summary>
    public async Task<T> Scalar<T>(string sql)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T) (await command.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Gateway is not null)
        {
            await Gateway.DisposeAsync();
        }

        foreach (var node in Nodes)
        {
            await node.DisposeAsync();
        }

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Audit is not null)
        {
            await Audit.DisposeAsync();
        }

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (Worker is not null)
        {
            await Worker.DisposeAsync();
        }

        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }
}

/// <summary>One signed-in caller, and the record of which node answered each thing they asked.</summary>
public sealed record Desk(HttpClient Http, ScryClient Scry, ScryQuery Query, Session Session, AnsweredBy Answers);

/// <summary>
/// Keeps cookies as a browser does, and notes which node answered each request: every response from
/// the API names its node in a header.
/// </summary>
public sealed class AnsweredBy(CookieContainer cookies) :
    DelegatingHandler(
        new HttpClientHandler
        {
            CookieContainer = cookies
        })
{
    readonly ConcurrentQueue<string> nodes = new();

    /// <summary>What a browser would be holding: the sign-in, once there is one.</summary>
    public CookieContainer Cookies => cookies;

    /// <summary>The node behind each response so far, in order.</summary>
    public IReadOnlyList<string> Nodes => [.. nodes];

    public void Clear() =>
        nodes.Clear();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var response = await base.SendAsync(request, cancel);
        if (response.Headers.TryGetValues(Brindle.Server.Node.Header, out var names))
        {
            nodes.Enqueue(names.First());
        }

        return response;
    }
}

// begin-snippet: brindleListedTopology
/// <summary>
/// The same topology with nodes that answer only the queries Brindle's clients were recorded asking.
/// What the browser tests drive: a page that asks for anything the list lacks is refused here, before
/// it is refused to somebody using it.
/// </summary>
public class ListedTopology :
    Topology
{
    public override Dictionary<string, string?> Settings(string name)
    {
        var settings = base.Settings(name);
        settings[Brindle.Server.TrustedList.Setting] = Path.Combine(Builds.Showcase, "contracts", "trusted.json");
        return settings;
    }
}
// end-snippet

/// <summary>
/// The listed topology with a bank that takes longer than a browser waits for an answer, so that a
/// payment sent from a page is seen waiting there.
/// </summary>
public sealed class SlowBankTopology :
    ListedTopology
{
    protected override TimeSpan BankDelay => TimeSpan.FromSeconds(8);
}

/// <summary>
/// The same topology with hosts that say how long each request and each statement took, for tests
/// that explain a slow answer when they fail.
/// </summary>
public sealed class TimedTopology :
    Topology
{
    public override Dictionary<string, string?> Settings(string name)
    {
        var settings = base.Settings(name);
        settings["Logging:LogLevel:RequestLog"] = "Information";
        settings["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information";
        settings["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"] = "Information";
        settings["Logging:Console:FormatterName"] = "simple";
        settings["Logging:Console:FormatterOptions:TimestampFormat"] = "HH:mm:ss.fff ";
        settings["Logging:Console:FormatterOptions:UseUtcTimestamp"] = "true";
        return settings;
    }
}
