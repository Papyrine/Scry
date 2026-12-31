namespace Brindle.Web.Live;

/// <summary>How a query held open reaches the server.</summary>
public enum LiveTransport
{
    /// <summary>One web socket to a SignalR hub, which every query held open shares. What the app starts with.</summary>
    Socket,

    /// <summary>A response held open per query, as server-sent events: nothing but HTTP.</summary>
    Events
}

/// <summary>What the queries a window holds open come to, taken together.</summary>
public enum LiveState
{
    /// <summary>Nothing is held open.</summary>
    Idle,

    Connecting,

    /// <summary>Every query held open has been answered, and will be again when its answer changes.</summary>
    Live,

    /// <summary>At least one has lost its connection and is asking again.</summary>
    Reconnecting
}

/// <summary>
/// The queries this window holds open, and the transport they travel by. A page asks for one with
/// <see cref="Watch{T}"/> and disposes what it is handed when it goes.
/// </summary>
/// <remarks>
/// <para>
/// A socket by default, for a reason that is the browser's: over HTTP/1.1 it opens six connections
/// to an origin and no more, across every tab. A page here holds two or three queries open, and the
/// pending-work panel a stream of its own, so as held responses two tabs would use all six and a
/// third would never load. One socket carries any number.
/// </para>
/// <para>
/// The transport is a setting kept in the browser, and changing it reloads the page: every query
/// held open was asked over the one being left.
/// </para>
/// </remarks>
public sealed class LiveDesk(ScryQuery http, IJSRuntime js, NavigationManager navigation, ScrySidecarStore sidecar, TabCaller tab) :
    IAsyncDisposable
{
    const string key = "brindle.live";

    readonly List<ScrySubscription> held = [];
    HubConnection? connection;
    ScryQuery? hub;

    public LiveTransport Transport { get; private set; }

    public LiveState State { get; private set; }

    /// <summary>What ended the last query to be ended by the server, where one has been.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Raised when <see cref="State"/> changes, on whatever thread heard it.</summary>
    public event Action? Changed;

    /// <summary>
    /// What a live query is written against. The same generated types either way: over the hub they
    /// are backed by a client whose every call is a hub invocation.
    /// </summary>
    public ScryQuery Query => hub ?? http;

    public async Task Load()
    {
        try
        {
            if (await js.InvokeAsync<string?>("localStorage.getItem", key) == "events")
            {
                Transport = LiveTransport.Events;
            }
        }
        catch (JSException)
        {
            // A browser that refuses storage is given the socket, as one that never chose is.
        }

        if (Transport == LiveTransport.Socket)
        {
            Open();
        }
    }

    // begin-snippet: brindleHubClient
    void Open()
    {
        // Straight to a web socket, with no negotiation first. Negotiating is a request of its own,
        // and behind a gateway that shares requests out it may be answered by one node and the
        // socket opened on another, which knows nothing of it. The sign-in cookies ride along on
        // the socket's opening request, as on any request to the same origin. Whose tab this is
        // goes in the address, since a browser gives a socket no headers.
        connection = new HubConnectionBuilder()
            .WithUrl(
                navigation.ToAbsoluteUri(tab.Address(Routes.Hub)),
                _ =>
                {
                    _.SkipNegotiation = true;
                    _.Transports = HttpTransportType.WebSockets;
                })
            .WithAutomaticReconnect()
            .Build();
        var client = ScrySignalRClient.Create(connection);
        hub = new(client);

        // What is held over the socket passes no HTTP handler, which is where the sidecar listens, so
        // it is told of this client directly.
        sidecar.Observe(client);
        _ = Start(connection);
    }

    // The connection is this app's to start. Until it is up a live query fails and asks again, as
    // it does whenever a connection is lost, so nothing waits on this.
    static async Task Start(HubConnection connection)
    {
        while (connection.State == HubConnectionState.Disconnected)
        {
            try
            {
                await connection.StartAsync();
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
    // end-snippet

    /// <summary>
    /// Holds a query open. <paramref name="answered"/> is called with its answer now, and again each
    /// time the answer is no longer what it was.
    /// </summary>
    // begin-snippet: brindleWatch
    public IDisposable Watch<T>(ScryLiveQuery<T> query, Func<T, Task> answered)
    {
        // A failure that ends a subscription is one the server will not change its mind about: the
        // caller may not ask this, or signed out. The page goes on showing what it last read.
        var subscription = query.Subscribe(
            answered,
            _ =>
            {
                Failure = _;
                Told();
            });
        subscription.StateChanged += _ => Told();
        lock (held)
        {
            held.Add(subscription);
        }

        Told();
        return new Watching(this, subscription);
    }
    // end-snippet

    public async Task Use(LiveTransport transport)
    {
        if (transport == Transport)
        {
            return;
        }

        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", key, transport == LiveTransport.Socket ? "socket" : "events");
        }
        catch (JSException)
        {
            return;
        }

        navigation.NavigateTo(navigation.Uri, forceLoad: true);
    }

    void Told()
    {
        LiveState state;
        lock (held)
        {
            var states = held.Select(_ => _.State).ToList();
            state =
                states.Contains(ScrySubscriptionState.Reconnecting) ? LiveState.Reconnecting :
                states.Contains(ScrySubscriptionState.Connecting) ? LiveState.Connecting :
                states.Contains(ScrySubscriptionState.Live) ? LiveState.Live :
                LiveState.Idle;
        }

        if (state == State)
        {
            return;
        }

        State = state;
        Changed?.Invoke();
    }

    void Release(ScrySubscription subscription)
    {
        lock (held)
        {
            held.Remove(subscription);
        }

        subscription.Dispose();
        Told();
    }

    public ValueTask DisposeAsync()
    {
        ScrySubscription[] leaving;
        lock (held)
        {
            leaving = [.. held];
            held.Clear();
        }

        foreach (var subscription in leaving)
        {
            subscription.Dispose();
        }

        if (connection is null)
        {
            return ValueTask.CompletedTask;
        }

        return connection.DisposeAsync();
    }

    sealed class Watching(LiveDesk desk, ScrySubscription subscription) :
        IDisposable
    {
        public void Dispose() =>
            desk.Release(subscription);
    }
}
