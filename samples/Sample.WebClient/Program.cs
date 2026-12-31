class Program
{
    static Task Main(string[] args)
    {
        var builder = WebAssemblyHostBuilder.CreateDefault(args);
        builder.RootComponents.Add<App>("#app");
        builder.RootComponents.Add<HeadOutlet>("head::after");

        // Naming the client keeps Scry's base address — and any handler pipeline it grows, an auth
        // DelegatingHandler or a retry policy — separate from every other call the app makes, so nothing
        // depends on which HttpClient the container happens to hold. WebAssembly is the one host where
        // the plain AddScryClient(endpoint) overload is equally correct: the browser backs HttpClient
        // there, so there is no socket pool or DNS lifetime for the factory to manage.
        // begin-snippet: clientRegistration
        var services = builder.Services;
        services.AddHttpClient(
            "scry",
            _ => _.BaseAddress = new(builder.HostEnvironment.BaseAddress));
        services.AddScryClient(
            "/api/query",
            _ => _.GetRequiredService<IHttpClientFactory>().CreateClient("scry"));
        services.AddScoped<ScryQuery>();
        // end-snippet

        // The sample's own endpoints — the grant state behind the cached row policy — are not Scry's,
        // so they get a client of their own rather than the one below, whose whole job is to answer
        // repeats without asking. This page asks on purpose.
        services.AddHttpClient(
            "api",
            _ => _.BaseAddress = new(builder.HostEnvironment.BaseAddress));

        // Who the visitor is to the server's demo sign-in, which the command mailbox is kept under.
        services.AddScoped<DemoSignIn>();

        // What the pending-work panel calls a command. One with no label is called by its name and the
        // row it acts on, such as "SetEmployeeStatus · Employee 3". A label is made from the command
        // as it was sent, so a change sent from another tab, which the mailbox lists, reads the same.
        // begin-snippet: commandLabels
        services.AddScryCommandLabels(_ => _.Add<SetEmployeeStatus>(_ => $"Set 'Employee {_.Id}' status to {Statuses.Text(_.Status).ToLowerInvariant()}"));
        // end-snippet

        // The client half of the server's 304: re-ask with If-None-Match, and answer a 304 from what
        // was kept last time. One handler in the pipeline, invisible above it — see /docs/caching.md.
        // The store is the singleton because the handler is not: the factory rotates handlers, and a
        // cache that rotated with them would forget everything every couple of minutes.
        // begin-snippet: clientCacheRegistration
        services.AddSingleton<QueryCache>();
        services.AddTransient<QueryCacheHandler>();
        services
            .AddHttpClient("scry")
            .AddHttpMessageHandler<QueryCacheHandler>();
        // end-snippet

        // The debug sidecar: records every Scry exchange on the named client and shows them in a
        // panel toggled by Alt+Q. Registered after the cache handler so what it sees is the real
        // wire exchange — the If-None-Match request and the raw 304 — rather than the replay.
        // begin-snippet: sidecarRegistration
        services.AddScrySidecar();
        services
            .AddHttpClient("scry")
            .AddHttpMessageHandler<ScrySidecarHandler>();
        // end-snippet

        // For the /live/messagepipe page, and nothing to do with Scry: an in-process bus the page
        // publishes a live query's answers into. Told not to scan, which is slow in a browser and
        // finds nothing here — the page subscribes with a delegate rather than a handler class.
        // begin-snippet: messagePipeRegistration
        services.AddMessagePipe(_ => _.EnableAutoRegistration = false);
        // end-snippet

        // Which transport the /live pages ask over, for the switch they share.
        services.AddScoped<Sample.WebClient.Pages.Live.LiveTransport>();

        return builder.Build().RunAsync();
    }
}
