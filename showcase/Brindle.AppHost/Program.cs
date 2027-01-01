// begin-snippet: brindleAppHost
var builder = DistributedApplication.CreateBuilder(args);

// Asked to publish, this describes a deployment in Azure, which is Deployment.cs. Everything below
// is the app on this machine.
if (builder.ExecutionContext.IsPublishMode)
{
    Deployment.Describe(builder);
    await builder.Build().RunAsync();
    return;
}

// The claims database. A connection string and not a container: on a developer's machine it is
// LocalDB, named in this project's appsettings.json, and anything else is a setting away.
var database = builder.AddConnectionString("Brindle");

// Where work waits: the queues between the API and the worker, and the mailbox a command's outcome
// is kept in for whoever sent it. A database of its own, since a queue is written to all the time
// and every write to the claims database costs every client its cached answers.
var messages = builder.AddConnectionString("messages");

// The record of what is sent and to whom, in a third. Beside the claims every recorded answer would
// be a write there, and no client would ever be told that its copy of anything still stands.
var record = builder.AddConnectionString("BrindleRecord");

// Brings the schema up to date and seeds an empty database, then exits. Nothing that reads the
// database starts until it has.
var migrator = builder
    .AddDotnetProject("migrator", "../Brindle.Migrator/Brindle.Migrator.csproj")
    .WithReference(database)
    .WithReference(messages)
    .WithReference(record);

// The key the nodes seal a page's cursor with, which they must share for either to carry on a page
// the other began. Made here on each run, so a cursor does not outlive the run: a board open in a
// browser across a restart starts again from its top. A deployment keeps one as a secret.
var cursorKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

// And the key the record's addresses are made under, which the audit host needs to find what the
// nodes wrote. This one has to outlast the run, since the record does: a deployment keeps it as a
// secret, and here it is a fixed value that protects nothing.
const string recordKey = "QnJpbmRsZSBkZW1vbnN0cmF0aW9uIHJlY29yZCBrZXk=";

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
    .WithEnvironment("Brindle__Lens__Delay", "true")
    .WithHttpHealthCheck("/health/ready")
    .WaitForCompletion(migrator);

// The record, read back: the disclosure explorer, for the privacy officer. Reached through the
// gateway at /audit, so that the cookie the staff app was given is the one it reads.
var audit = builder
    .AddDotnetProject("audit", "../Brindle.Audit/Brindle.Audit.csproj", OwnEndpoints)
    .WithHttpEndpoint(port: 5430)
    .WithReference(database)
    .WithReference(record)
    .WithEnvironment("Brindle__RecordKey", recordKey)
    .WithHttpHealthCheck("/health/ready")
    .WaitForCompletion(migrator);

// The one address a browser uses. It serves the staff app, shares /api between the nodes, and
// passes /audit to the audit host. It serves the customer portal at /portal too, once that has
// been built (npm run build in brindle-portal), and says in its log where it has not.
builder
    .AddDotnetProject("gateway", "../Brindle.Gateway/Brindle.Gateway.csproj", OwnEndpoints)
    .WithHttpEndpoint(port: 5400)
    .WithExternalHttpEndpoints()
    .WithEnvironment(
        "Gateway__Api",
        ReferenceExpression.Create($"{first.GetEndpoint("http")};{second.GetEndpoint("http")}"))
    .WithEnvironment("Gateway__Audit", audit.GetEndpoint("http"))
    .WithEnvironment("Gateway__Portal", Path.GetFullPath("../brindle-portal/dist", builder.AppHostDirectory))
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
        .WithReference(record)
        .WithEnvironment("Messaging__Transport", "SqlServer")
        .WithEnvironment("Brindle__Node", name)
        .WithEnvironment("Brindle__CursorKey", cursorKey)
        .WithEnvironment("Brindle__RecordKey", recordKey)

        // An agent's key, and whose eyes it reads with: the fraud analyst's. A demonstration's,
        // printed in the docs. A deployment issues its own and keeps them as secrets.
        .WithEnvironment("Brindle__Agents__0__Name", "claims-assistant")
        .WithEnvironment("Brindle__Agents__0__Key", "brindle-demo-agent-key")
        .WithEnvironment("Brindle__Agents__0__As", "dana")

        // The query explorer, at /api/explorer, for anyone signed in as staff.
        .WithEnvironment("Brindle__Explorer", "true")

        // The Lens may ask a node what SQL a query would run. A demonstration's switch: a
        // production node leaves it off and has no such endpoint.
        .WithEnvironment("Brindle__Lens__Explain", "true")

        // And may have a tab's commands held, here and in the worker, to watch what the app does
        // while work is slow. A demonstration's switch too.
        .WithEnvironment("Brindle__Lens__Delay", "true")
        .WithHttpHealthCheck("/health/ready")
        .WaitForCompletion(migrator);

// A host's launch profile names the port it takes when it is run on its own. Here two nodes are
// the same project, so each is given its port above and the profile is left out.
static void OwnEndpoints(ProjectResourceOptions options) =>
    options.ExcludeLaunchProfile = true;
// end-snippet
