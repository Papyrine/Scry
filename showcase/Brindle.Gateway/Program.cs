using Brindle.Gateway;

var builder = WebApplication.CreateBuilder(args);

// The staff app's files come from its project's build output when this runs from source, in any
// environment. A published gateway carries them in its own wwwroot and needs nothing said.
builder.WebHost.UseStaticWebAssets();

builder.Services
    .AddReverseProxy()
    .LoadFromMemory(Routing.Routes(builder.Configuration), Routing.Clusters(builder.Configuration));

var app = builder.Build();

// First, so that it is on every file and on the page a deep link is answered with.
app.UseContentPolicy();

// The customer portal's files, where it has been built. Before the staff app's, which would
// otherwise answer every address under /portal with its own page.
app.UsePortal();

// The staff app's files, each as the build described it: a file with a hash of its contents in its
// name is sent once and kept for good, any other is checked by its tag and sent again only where it
// changed, and each is sent in the compressed form the build already made of it, so nothing is
// compressed while a browser waits.
app.MapStaticAssets();

// Whether this process is up. It says nothing about the API nodes: a gateway with none behind it is
// still worth keeping, and the proxy's own health checks decide where a request may go.
app.MapGet("/health/live", () => Results.Ok());

app.MapReverseProxy();

// Every other address is the staff app's to route: a deep link is answered with the app, which then
// shows the page.
app.MapFallbackToFile("index.html");

await app.RunAsync();
