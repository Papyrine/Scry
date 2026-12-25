using System.Globalization;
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

    SqlDatabase<ClaimsContext> database = null!;

    string messages = null!;

    /// <summary>The process that does the work the API hands on.</summary>
    public HostProcess Worker { get; private set; } = null!;

    /// <summary>The API nodes, in the order the gateway lists them.</summary>
    public IReadOnlyList<HostProcess> Nodes { get; private set; } = [];

    public HostProcess Gateway { get; private set; } = null!;

    /// <summary>The address a caller uses: the gateway's.</summary>
    public string Url => Gateway.Url;

    public string ConnectionString => database.ConnectionString;

    // begin-snippet: brindleTopology
    public async Task InitializeAsync()
    {
        var launch = Interlocked.Increment(ref launches);
        database = await TestDatabase.Build($"Launch{launch}");

        // The queues and the mailbox, in a database of their own, made as the migrator makes them.
        messages = await TestDatabase.Empty($"Launch{launch}Messages");
        await Brindle.Server.MessageStore.EnsureCreated(messages);

        Worker = await HostProcess.Start("Brindle.Worker", "/health/ready", Settings("worker"));
        Nodes = await Task.WhenAll(StartNode("node-a"), StartNode("node-b"));

        Gateway = await HostProcess.Start(
            "Brindle.Gateway",
            "/health/live",
            new Dictionary<string, string?>
            {
                ["Gateway:Api"] = string.Join(';', Nodes.Select(_ => _.Url)),

                // Asked every second, so that a test of a node leaving is not mostly waiting.
                ["Gateway:HealthSeconds"] = "1",
                ["Logging:LogLevel:Default"] = "Warning"
            });
    }

    Task<HostProcess> StartNode(string name) =>
        HostProcess.Start("Brindle.Api", "/health/ready", Settings(name));

    /// <summary>What every host of this topology is started with, for a test that starts one more.</summary>
    public Dictionary<string, string?> Settings(string name) =>
        new()
        {
            [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = database.ConnectionString,
            [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
            ["Messaging:Transport"] = "SqlServer",
            ["Brindle:Node"] = name,
            ["Brindle:CursorKey"] = cursorKey,
            ["Brindle:Lens:Explain"] = "true",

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
        return new(http, scry, new(scry), session, answered);
    }

    /// <summary>A client at that address which has not signed in, holding those cookies.</summary>
    public static HttpClient Client(string origin, CookieContainer cookies) =>
        new(new AnsweredBy(cookies))
        {
            BaseAddress = new(origin + "/")
        };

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

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var response = await base.SendAsync(request, cancel);
        if (response.Headers.TryGetValues(Brindle.Server.Node.Header, out var names))
        {
            nodes.Enqueue(names.First());
        }

        return response;
    }
}

/// <summary>
/// The same topology with a bank that takes longer than a browser waits for an answer, so that a
/// payment sent from a page is seen waiting there.
/// </summary>
public sealed class SlowBankTopology :
    Topology
{
    protected override TimeSpan BankDelay => TimeSpan.FromSeconds(8);
}
