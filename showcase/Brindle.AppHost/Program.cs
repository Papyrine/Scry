using System.Security.Cryptography;
using Aspire.Hosting.Dotnet;

// begin-snippet: brindleAppHost
var builder = DistributedApplication.CreateBuilder(args);

// The claims database. A connection string and not a container: on a developer's machine it is
// LocalDB, named in this project's appsettings.json, and anything else is a setting away.
var database = builder.AddConnectionString("Brindle");

// Where work waits: the queues between the API and the worker, and the mailbox a command's outcome
// is kept in for whoever sent it. A database of its own, since a queue is written to all the time
// and every write to the claims database costs every client its cached answers.
var messages = builder.AddConnectionString("messages");

// Brings the schema up to date and seeds an empty database, then exits. Nothing that reads the
// database starts until it has.
var migrator = builder
    .AddDotnetProject("migrator", "../Brindle.Migrator/Brindle.Migrator.csproj")
    .WithReference(database)
    .WithReference(messages);

// The key the nodes seal a page's cursor with, which they must share for either to carry on a page
// the other began. Made here on each run, so a cursor does not outlive the run: a board open in a
// browser across a restart starts again from its top. A deployment keeps one as a secret.
var cursorKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

// Two API nodes, each a resource of its own with a name of its own, so that either can be stopped
// from the dashboard while the other carries on. Every response says which of them answered.
var first = Node("node-a", 5411);
var second = Node("node-b", 5412);

// Does what outlasts a request: the bank, the screening run, moving an adjuster's claims. Stop it
// from the dashboard and commands wait in the queue; start it and they are done.
builder
    .AddDotnetProject("worker", "../Brindle.Worker/Brindle.Worker.csproj", OwnEndpoints)
    .WithHttpEndpoint(port: 5420)
    .WithReference(database)
    .WithReference(messages)
    .WithEnvironment("Messaging__Transport", "SqlServer")
    .WithHttpHealthCheck("/health/ready")
    .WaitForCompletion(migrator);

// The one address a browser uses. It serves the staff app and shares /api between the nodes.
builder
    .AddDotnetProject("gateway", "../Brindle.Gateway/Brindle.Gateway.csproj", OwnEndpoints)
    .WithHttpEndpoint(port: 5400)
    .WithExternalHttpEndpoints()
    .WithEnvironment(
        "Gateway__Api",
        ReferenceExpression.Create($"{first.GetEndpoint("http")};{second.GetEndpoint("http")}"))
    .WithHttpHealthCheck("/health/live")
    .WaitFor(first)
    .WaitFor(second);

await builder.Build().RunAsync();

IResourceBuilder<DotnetProjectResource> Node(string name, int port) =>
    builder
        .AddDotnetProject(name, "../Brindle.Api/Brindle.Api.csproj", OwnEndpoints)
        .WithHttpEndpoint(port: port)
        .WithReference(database)
        .WithReference(messages)
        .WithEnvironment("Messaging__Transport", "SqlServer")
        .WithEnvironment("Brindle__Node", name)
        .WithEnvironment("Brindle__CursorKey", cursorKey)

        // The Lens may ask a node what SQL a query would run. A demonstration's switch: a
        // production node leaves it off and has no such endpoint.
        .WithEnvironment("Brindle__Lens__Explain", "true")
        .WithHttpHealthCheck("/health/ready")
        .WaitForCompletion(migrator);

// A host's launch profile names the port it takes when it is run on its own. Here two nodes are
// the same project, so each is given its port above and the profile is left out.
static void OwnEndpoints(ProjectResourceOptions options) =>
    options.ExcludeLaunchProfile = true;
// end-snippet
