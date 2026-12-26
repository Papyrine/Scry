using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

/// <summary>
/// One caller, asking: an HTTP client that is signed in (or carries an agent's key), Scry's client
/// over it, and the generated entry point. Everything a command of the tool needs, and the same
/// three things the staff app holds.
/// </summary>
sealed class ToolSession :
    IAsyncDisposable
{
    readonly Cookies? cookies;
    readonly string? key;

    ToolSession(Uri url, HttpClient http, Session who, string? node, Cookies? cookies, string? key)
    {
        Url = url;
        Http = http;
        Who = who;
        Node = node;
        this.cookies = cookies;
        this.key = key;
        Scry = ScryClient.ForHttp(http, Routes.Query);
        Scry.CommandLabels = new ScryCommandLabels().AddBrindle();
        Query = new(Scry);
    }

    public Uri Url { get; }

    public HttpClient Http { get; }

    public ScryClient Scry { get; }

    public ScryQuery Query { get; }

    public Session Who { get; }

    /// <summary>The node that answered the sign-in, where the server said.</summary>
    public string? Node { get; }

    /// <summary>The agent's key this session asks with, where it is not a person's sign-in.</summary>
    public string? Key => key;

    public static Task<ToolSession> Open(Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var (login, key) = Asking(arguments, environment);
        return Open(Address(arguments, environment), login, key, environment, cancel);
    }

    /// <summary>Who the command line says is asking: a login, or an agent's key.</summary>
    public static (string? Login, string? Key) Asking(Arguments arguments, ToolEnvironment environment)
    {
        var key = arguments["key"] ?? environment.Read("BRINDLE_KEY");
        var login = arguments["as"] ?? environment.Read("BRINDLE_AS");

        // Said on the command line, a login wins over a key left in the environment.
        if (arguments["as"] is not null &&
            arguments["key"] is null)
        {
            key = null;
        }

        return (login, key);
    }

    public static Uri Address(Arguments arguments, ToolEnvironment environment)
    {
        var text = arguments["url"] ?? environment.Read("BRINDLE_URL") ?? "http://localhost:5400";
        if (Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out var url) &&
            url.Scheme is "http" or "https")
        {
            return url;
        }

        throw new ToolException($"--url is the gateway's address, such as http://localhost:5400, and '{text}' is not one.", Tool.Misused);
    }

    // begin-snippet: brindleCliSession
    public static async Task<ToolSession> Open(Uri url, string? login, string? key, ToolEnvironment environment, Cancel cancel)
    {
        if (key is null &&
            login is null)
        {
            throw new ToolException("Say who is asking: --as <login>, or --key <agent key>.", Tool.Misused);
        }

        var transport = environment.Handler?.Invoke() ??
                        new SocketsHttpHandler
                        {
                            UseCookies = false
                        };

        // A person's sign-in is a cookie, which this keeps and sends back. An agent has a key and
        // no cookie, and the server takes the key where a request carries one.
        var cookies = key is null ? new Cookies(transport) : null;
        var http = new HttpClient(cookies ?? transport)
        {
            BaseAddress = url
        };
        if (key is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        try
        {
            var (who, node) = key is null
                ? await SignIn(http, login!, cancel)
                : await Current(http, cancel);
            return new(url, http, who, node, cookies, key);
        }
        catch
        {
            http.Dispose();
            throw;
        }
    }
    // end-snippet

    static async Task<(Session, string?)> SignIn(HttpClient http, string login, Cancel cancel)
    {
        using var response = await http.PostAsync(
            "api/session",
            JsonContent.Create(new {login}),
            cancel);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new ToolException($"Nobody signs in as '{login}'.");
        }

        response.EnsureSuccessStatusCode();
        var who = await response.Content.ReadFromJsonAsync<Session>(cancel);
        return (who!, NodeOf(response));
    }

    static async Task<(Session, string?)> Current(HttpClient http, Cancel cancel)
    {
        using var response = await http.GetAsync("api/session", cancel);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Unauthorized)
        {
            throw new ToolException("That key is not one the server knows.");
        }

        response.EnsureSuccessStatusCode();
        var who = await response.Content.ReadFromJsonAsync<Session>(cancel);
        return (who!, NodeOf(response));
    }

    static string? NodeOf(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Brindle-Node", out var names) ? names.FirstOrDefault() : null;

    /// <summary>
    /// The same caller over the hub: one web socket, and every query a call on it. Opened here and
    /// the caller's to dispose.
    /// </summary>
    // begin-snippet: brindleCliHub
    public async Task<Hub> OpenHub(Cancel cancel)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(Url, Routes.Hub.TrimStart('/')),
                _ =>
                {
                    // No negotiation: behind the gateway it could be answered by one node and the
                    // socket opened on another.
                    _.SkipNegotiation = true;
                    _.Transports = HttpTransportType.WebSockets;
                    if (key is not null)
                    {
                        _.Headers["Authorization"] = $"Bearer {key}";
                    }

                    if (cookies is not null)
                    {
                        _.Cookies = cookies.Held;
                    }
                })
            .Build();
        try
        {
            await connection.StartAsync(cancel);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        var scry = ScrySignalRClient.Create(connection);
        return new(connection, scry, new(scry));
    }
    // end-snippet

    public async ValueTask DisposeAsync()
    {
        await Scry.DisposeAsync();
        Http.Dispose();
    }
}

/// <summary>A caller's hub connection, and the generated entry point over it.</summary>
sealed record Hub(HubConnection Connection, ScryClient Scry, ScryQuery Query) :
    IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        await Scry.DisposeAsync();
        await Connection.DisposeAsync();
    }
}

/// <summary>
/// Keeps the cookies a server sets and sends them back. Its own, and not the handler's: the tool
/// has to work over whatever carries its requests, a test's in-process server included, and the
/// hub's socket needs the same cookies.
/// </summary>
sealed class Cookies(HttpMessageHandler inner) :
    DelegatingHandler(inner)
{
    public CookieContainer Held { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var address = request.RequestUri!;
        var held = Held.GetCookieHeader(address);
        if (held.Length > 0)
        {
            request.Headers.Add("Cookie", held);
        }

        var response = await base.SendAsync(request, cancel);
        if (response.Headers.TryGetValues("Set-Cookie", out var set))
        {
            foreach (var cookie in set)
            {
                Held.SetCookies(address, cookie);
            }
        }

        return response;
    }
}
