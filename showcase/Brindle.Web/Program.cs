var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var services = builder.Services;
var origin = new Uri(builder.HostEnvironment.BaseAddress);

// Scry's own client, named so that the handlers it grows (a cache, the sidecar) are its alone. The
// app is served from the same origin as the API, through the gateway, so the sign-in cookie rides
// along on every request without being mentioned here.
services
    .AddHttpClient("scry", _ => _.BaseAddress = origin)

    // The Lens notes each request on its way past, to say afterwards what a part of a page asked.
    .AddHttpMessageHandler<LensTap>();
services.AddSingleton<LensLog>();
services.AddTransient<LensTap>();
services.AddScryClient(
    Routes.Query,
    _ => _.GetRequiredService<IHttpClientFactory>().CreateClient("scry"));

// What each kind of slow work is called while it is listed as pending, here and in any other window
// the same person has open.
services.AddScryCommandLabels(
    _ => _
        .Add<IssuePayment>(_ => $"Send payment {_.Id} to the bank")
        .Add<ScreenClaim>(_ => $"Screen claim {_.Id} for fraud")
        .Add<ReassignClaims>(_ => "Move an adjuster's claims"));
services.AddScoped<ScryQuery>();
services.AddScoped<ReferenceData>();

// Everything that is not a query: signing in and out.
services.AddHttpClient("brindle", _ => _.BaseAddress = origin);
services.AddScoped(_ => new SessionClient(_.GetRequiredService<IHttpClientFactory>().CreateClient("brindle")));
services.AddScoped<SessionState>();
services.AddScoped(_ => new LensClient(_.GetRequiredService<IHttpClientFactory>().CreateClient("brindle")));

services.AddScoped<BoardState>();
services.AddScoped<LiveDesk>();
services.AddScoped<LensState>();
services.AddSingleton(TimeProvider.System);

await builder.Build().RunAsync();
