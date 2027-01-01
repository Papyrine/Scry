# Scenario 3: the whole app, locally

One command starts everything: the database is brought up to date and seeded, two API nodes start on it, and the gateway starts in front of them.

```
dotnet run --project showcase/Brindle.AppHost
```

Then open http://localhost:5400 and choose who to be.

It needs the .NET SDK named in `global.json` with its WebAssembly build tools (`dotnet workload install wasm-tools`), and SQL Server LocalDB. It starts no container, so it needs no Docker. The first run builds every host, which takes a minute. The customer portal is the one part that also needs Node, and only where it is wanted: see below.

| Address | What |
| --- | --- |
| http://localhost:5400 | The app, through the gateway. The only address a browser needs |
| http://localhost:5400/portal/ | [The customer portal](portal.md), once it has been built: `npm ci` and `npm run build` in `showcase/brindle-portal`. Until then the gateway logs that it has none and serves the rest, and the sign-in page's link to it finds nothing at that address |
| http://localhost:5411 | `node-a`, directly |
| http://localhost:5412 | `node-b`, directly |
| http://localhost:5420 | The worker. It serves its health and nothing else |
| http://localhost:5490 | The Aspire dashboard. The console prints its address with a sign-in token |

Ctrl+C stops all of it.


## What starts, and in what order

`Brindle.AppHost` is an [Aspire](https://aspire.dev) app host: a program whose whole content is the description of the topology.

<!-- snippet: brindleAppHost -->
<a id='snippet-brindleAppHost'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.AppHost/Program.cs#L1-L125' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAppHost' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

1. **The migrator runs and exits.** It applies any migration the database has not had, writes the first signing key where there is none, makes the messages database and the record's with their tables, and seeds a claims database that is empty. On databases that are up to date it does nothing.
2. **The two nodes, the worker and the audit host start**, once the migrator has finished, and each is ready when it can reach the database.
3. **The gateway starts**, once both nodes are ready, told their addresses and the audit host's.

Aspire's dashboard is also where the telemetry goes. Every host is told where to send it, so the Traces tab shows a page's request with each query inside it as a span, and the Metrics tab has Scry's counters. [Architecture](architecture.md#telemetry) has what is sent.

The hosts are named by path and built by Aspire as it starts. The app host references none of them.

The dashboard lists each of them with its state, its console output and its environment. A node can be stopped and started there, which is the quickest way to watch the gateway leave one out: stop `node-b`, keep using the app, and every response's `Brindle-Node` header in the browser's network tab says `node-a`.

On a machine that has never trusted the ASP.NET Core development certificate, the first run may ask to. Every address here is plain HTTP.


## The database

The connection string is in `Brindle.AppHost/appsettings.json`: a database named `Brindle` on LocalDB's default instance, `(LocalDB)\MSSQLLocalDB`. LocalDB keeps a database created this way as two files in the user's profile folder, `Brindle.mdf` and `Brindle_log.ldf`.

Any SQL Server will do in its place. Set the connection string for one run with an environment variable:

```powershell
$env:ConnectionStrings__Brindle = "Server=localhost;Database=Brindle;Integrated Security=true;Encrypt=true;TrustServerCertificate=true"
dotnet run --project showcase/Brindle.AppHost
```

[Database](database.md#from-localdb-to-sql-server) covers what a real server needs.


### Starting again

The demo seed is dated back from the moment it was written, so that a new database has work due this week. Left alone for a month, the same database has a workboard that is mostly overdue. To drop it and seed it again:

```
dotnet run --project showcase/Brindle.Migrator -- --Brindle:Reset=true
```

The migrator refuses `Brindle:Reset` for any connection string that is not LocalDB.


## One host at a time

Aspire is a convenience and nothing depends on it. Each host runs on its own, from its own launch profile, in three terminals:

```
dotnet run --project showcase/Brindle.Migrator
dotnet run --project showcase/Brindle.Api
dotnet run --project showcase/Brindle.Gateway
```

That is one node on port 5410 and the gateway on 5400, which is where the gateway looks for a node when nothing tells it otherwise. [Architecture](architecture.md#configuration) lists every setting.


## What to try

- Sign in as Priya Nair, then use the menu at the top right to become Harriet Lowe, then Tomas Reyes. The page is the same page each time. What it lists was decided by the server.
- Open the menu again and Ctrl-click Marcus Bell. He opens in a tab of his own, and the first tab is still who it was. Each tab's address says whose it is: `http://localhost:5400/?as=marcus`. See [Several people in one browser](security.md#several-people-in-one-browser).
- Turn on the Lens in the top bar. See [The Lens](lens.md).
- With the Lens on, press Asked and have commands held for 15 seconds, then write a note on a claim. After three seconds the page carries on, and the note is listed as pending work until it is written. See [Holding commands](lens.md#holding-commands).
- Type in the search, switch the board to All, and drag its scrollbar to the foot. The network tab shows the top of a board as one `POST` and each stretch of rows after it as one `GET`, asked for when it is scrolled to. See [Queries](queries.md#the-workboard).
- Open the browser's network tab and reload. The request to `/api/query` is the LINQ the page wrote, as a syntax tree, and the response's `Brindle-Node` header alternates between the two nodes.
- Stop a node from the dashboard and keep going.
- Open a claim as Priya Nair, then become Olive Brandt, the privacy officer, and follow The record in the rail. Ask who received that claim. See [The record](audit.md).
- Follow the sign-in page's link to the customer portal, which opens `http://localhost:5400/portal/?as=harriet` in a tab of its own, and open her roof claim in another as Priya Nair, and write a note or change the reserve. The customer's page follows without being touched. See [The customer portal](portal.md).
- From a terminal: `dotnet run --project showcase/Brindle.Cli -- watch workload --as marcus`, then withdraw a claim in the portal. See [The operations tool](cli.md).
- Point an MCP client at `http://localhost:5400/api/mcp`, or open `http://localhost:5400/api/explorer/?as=marcus`, which signs in as him on the way. See [Agents and the explorer](agents-and-explorer.md).


## Files the run leaves

Aspire's tooling writes `Brindle.AppHost/aspire.config.json`, naming the app host's project. It is committed, so that a run does not leave the tree changed.
