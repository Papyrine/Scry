var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// A browser's console is where somebody looks for what went wrong, and a factory's client writes four
// lines there for every request that did not. The browser lists its requests itself, and so does the Lens.
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);

var services = builder.Services;
var origin = new Uri(builder.HostEnvironment.BaseAddress);

// Whose tab this is, said on every request below. One for the app: a handler is given services of
// its own, and has to read the same one the pages do.
services.AddSingleton<TabCaller>();
services.AddTransient<TabCallerHandler>();

// How long the Lens has this tab's commands held, for the same reason.
services.AddSingleton<CommandDelay>();
services.AddTransient<CommandDelayHandler>();

// Scry's own client, named so that the handlers it grows (a cache, the sidecar) are its alone. The
// app is served from the same origin as the API, through the gateway, so the sign-in cookies ride
// along on every request without being mentioned here.
// begin-snippet: brindleSidecar
services
    .AddHttpClient("scry", _ => _.BaseAddress = origin)
    .AddHttpMessageHandler<TabCallerHandler>()
    .AddHttpMessageHandler<CommandDelayHandler>()

    // Scry's debug sidecar, listing every exchange. Outside the Lens's handler and not under it: it
    // reads an answer whole and hands on a copy, whose length is not what the server said was sent.
    .AddHttpMessageHandler<ScrySidecarHandler>()

    // The Lens notes each request on its way past, to say afterwards what a part of a page asked.
    .AddHttpMessageHandler<LensTap>();

// With no link from a query to the explorer, which only some hosts serve, and to staff: the app cannot
// tell where it would be a 404.
services.AddScrySidecar(_ => _.ExplorerRoute = null);
// end-snippet
services.AddSingleton<LensLog>();
services.AddTransient<LensTap>();
services.AddScryClient(
    Routes.Query,
    _ => _.GetRequiredService<IHttpClientFactory>().CreateClient("scry"));

// What each kind of slow work is called while it is listed as pending, here and in any other window
// the same person has open.
services.AddScryCommandLabels(_ => _.AddBrindle());
services.AddScoped<ScryQuery>();
services.AddScoped<ReferenceData>();

// Everything that is not a query: signing in and out.
services
    .AddHttpClient("brindle", _ => _.BaseAddress = origin)
    .AddHttpMessageHandler<TabCallerHandler>();
services.AddScoped(_ => new SessionClient(_.GetRequiredService<IHttpClientFactory>().CreateClient("brindle")));
services.AddScoped<SessionState>();
services.AddScoped(_ => new LensClient(_.GetRequiredService<IHttpClientFactory>().CreateClient("brindle")));

services.AddScoped<BoardState>();
services.AddScoped<LiveDesk>();
services.AddScoped<LensState>();
services.AddSingleton(TimeProvider.System);

var host = builder.Build();

// What the client says of its own commands and live queries, beside what the sidecar saw of them.
host.Services
    .GetRequiredService<ScrySidecarStore>()
    .Observe(host.Services.GetRequiredService<ScryClient>());

await host.RunAsync();
