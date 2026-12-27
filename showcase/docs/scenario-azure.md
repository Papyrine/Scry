# Scenario 4: somewhere cheap in Azure

The same hosts as [the app run locally](scenario-run-locally.md), in Azure Container Apps, with everything that can stop when nobody is there made to stop. Left alone it costs about what its container registry costs, which is a few dollars a month.

**This scenario has not been deployed.** It is written, it publishes to Bicep, and what can be checked with no subscription is checked on every build ([below](#what-is-checked-without-a-subscription)). Nobody has yet run it against Azure, so read the steps as the ones a first deployment takes and expect the first run to find something. [What has not been tried](#what-has-not-been-tried) lists the places most likely to need a change.


## What is deployed

| Piece | In Azure | When nobody is there |
| --- | --- | --- |
| Gateway | A container app, the only one with a public address. Its image carries the staff app and the customer portal | Stopped |
| API | One container app, none to two replicas | Stopped |
| Worker | A container app with no address, none or one replica | Stopped, until a message waits |
| Audit host | A container app, reached through the gateway at `/audit` | Stopped |
| Migrator | A container app job, started by the deployment | Not running |
| Claims, messages and record databases | Azure SQL, serverless, under the free offer | Paused |
| Queues | Service Bus, Basic tier: `work`, `done`, and one for messages a handler gave up on | Holds what is waiting |
| Images | A container registry, Basic tier | The one fixed cost |
| Logs | A Log Analytics workspace | Nothing |

```mermaid
flowchart LR
    browser["Browser"]
    subgraph apps["Container Apps"]
        gateway["Gateway<br/>the only public address"]
        api["API<br/>none to two replicas"]
        audit["Audit host"]
        worker["Worker<br/>started by<br/>a waiting message"]
        migrator["Migrator<br/>a job, run at<br/>each deployment"]
    end
    bus[["Service Bus<br/>the queues"]]
    sql[("Azure SQL, serverless<br/>claims, messages, record")]

    browser --> gateway
    gateway -- "/api" --> api
    gateway -- "/audit" --> audit
    api -- "work" --> bus
    bus -- "done" --> api
    bus -- "work" --> worker
    worker -- "done" --> bus
    api -- "all three" --> sql
    worker -- "claims, messages" --> sql
    audit -- "claims, record" --> sql
    migrator -- "all three" --> sql
```

The audit host reaches the claims database for the sign-in, whose keys are kept there. The messages database holds the mailbox and Wolverine's own tables but no queues: those are in Service Bus, where Azure can count what waits with no worker running.

There are no passwords and no connection secrets. Each host has a managed identity, the databases take Entra sign-ins only, and Service Bus has its keys turned off. The two secrets there are, are the two keys every node shares: the one a page's cursor is sealed with and the one the record's addresses are made under.


## The description

`Brindle.AppHost` is asked to publish and describes this in place of the local topology. It is the same hosts by the same paths.

<!-- snippet: brindleDeployment -->
<a id='snippet-brindleDeployment'></a>
```cs
public static void Describe(IDistributedApplicationBuilder builder)
{
    // Where the containers run. The consumption plan: a host is billed for the seconds it is
    // running, and one with nothing to do is stopped. Aspire's own dashboard is left out, since
    // it would be a container that never stops.
    var logs = builder.AddAzureLogAnalyticsWorkspace("logs");
    builder
        .AddAzureContainerAppEnvironment("apps")
        .WithAzureLogAnalyticsWorkspace(logs)
        .WithDashboard(false);

    // One logical server and the same three databases, each on the serverless tier under
    // Azure's free offer, which is what Aspire asks for unless told otherwise. A database
    // nothing has asked anything of for a while is paused, and a paused one costs no compute.
    // No password anywhere: each host signs in as the identity it is given below.
    var sql = builder.AddAzureSqlServer("sql");
    var database = sql.AddDatabase("Brindle");
    var messages = sql.AddDatabase("messages", "BrindleMessages");
    var record = sql.AddDatabase("BrindleRecord");

    // The queues between the API and the worker. Basic is the cheapest tier and has queues,
    // which is all Brindle uses. The deployment makes them, so that no host has to be allowed to.
    var bus = builder
        .AddAzureServiceBus(busName)
        .ConfigureInfrastructure(
            _ =>
            {
                var space = _.GetProvisionableResources().OfType<ServiceBusNamespace>().Single();
                space.Sku = new()
                {
                    Name = ServiceBusSkuName.Basic,
                    Tier = ServiceBusSkuTier.Basic
                };
            });
    bus.AddServiceBusQueue(workQueue);
    bus.AddServiceBusQueue(doneQueue);
    bus.AddServiceBusQueue("dead", deadLetterQueue);

    // The two keys every node has to share. Asked for when the deployment is made and kept as
    // secrets of the container apps, so that they outlast any one container.
    var cursorKey = builder.AddParameter("cursorKey", secret: true);
    var recordKey = builder.AddParameter("recordKey", secret: true);

    // A job, not an app: it is started, brings the three databases up to date, seeds an empty
    // one, and exits. The deployment workflow starts it and waits for it before it lets a new
    // revision of anything else take a request.
    builder
        .AddDotnetProject("migrator", "../Brindle.Migrator/Brindle.Migrator.csproj")
        .WithReference(database)
        .WithReference(messages)
        .WithReference(record)
        .PublishAsAzureContainerAppJob();

    // One app where a developer's machine has two named nodes. Azure makes the second when the
    // first is busy and takes both away when nobody has asked anything for five minutes. Each
    // replica has a host name of its own, and that is the name its answers carry.
    var api = builder
        .AddDotnetProject("api", "../Brindle.Api/Brindle.Api.csproj", OwnEndpoints)
        .WithHttpEndpoint(targetPort: 8080)
        .WithReference(database)
        .WithReference(messages)
        .WithReference(record)
        .WithReference(bus)
        .WithEnvironment("Messaging__Transport", "AzureServiceBus")
        .WithEnvironment("Brindle__CursorKey", cursorKey)
        .WithEnvironment("Brindle__RecordKey", recordKey)
        .PublishAsAzureContainerApp((_, app) => Scale(app, 0, 2));

    // Scale(app, 0, 2) is the whole of it: an app with an address is started by a request and
    // stopped five minutes after the last, which is Container Apps' own rule and needs none
    // written. A report the worker sends while no node is running waits in its queue, and is
    // read by the first node a person's next request starts.

    // Stopped until there is work. What starts it is the length of the queue, which Azure reads
    // from outside: a worker reading a queue that is a table would have to be running to look.
    builder
        .AddDotnetProject("worker", "../Brindle.Worker/Brindle.Worker.csproj", OwnEndpoints)
        .WithReference(database)
        .WithReference(messages)
        .WithReference(bus)
        .WithEnvironment("Messaging__Transport", "AzureServiceBus")
        .PublishAsAzureContainerApp(
            (infrastructure, app) =>
            {
                Scale(app, 0, 1);
                app.Template.Scale.Rules.Add(
                    WaitingWork(
                        bus.Resource.NameOutputReference.AsProvisioningParameter(infrastructure),
                        infrastructure.GetProvisionableResources()
                            .OfType<ProvisioningParameter>()
                            .Single(_ => _.BicepIdentifier == "worker_identity_outputs_id")));
            });

    var audit = builder
        .AddDotnetProject("audit", "../Brindle.Audit/Brindle.Audit.csproj", OwnEndpoints)
        .WithHttpEndpoint(targetPort: 8080)
        .WithReference(database)
        .WithReference(record)
        .WithEnvironment("Brindle__RecordKey", recordKey)
        .PublishAsAzureContainerApp((_, app) => Scale(app, 0, 1));

    // The only host with an address on the internet. Its image carries the staff app and the
    // customer portal, so it needs nothing else running to answer with a page.
    builder
        .AddDotnetProject("gateway", "../Brindle.Gateway/Brindle.Gateway.csproj", OwnEndpoints)
        .WithHttpEndpoint(targetPort: 8080)
        .WithExternalHttpEndpoints()
        .WithEnvironment("Gateway__Api", api.GetEndpoint("http"))
        .WithEnvironment("Gateway__Audit", audit.GetEndpoint("http"))
        .WithEnvironment("Gateway__Portal", "portal")

        // Never asks a node whether it is ready. Azure does that itself, and a gateway that
        // asked every five seconds would be the request that keeps the nodes from stopping.
        .WithEnvironment("Gateway__HealthSeconds", "0")
        .PublishAsAzureContainerApp((_, app) => Scale(app, 0, 1));
}
```
<sup><a href='/showcase/Brindle.AppHost/Deployment.cs#L21-L138' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeployment' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three things differ from a developer's machine, each for the bill.

**One API app in place of two named nodes.** Azure starts a second replica when the first is busy and takes both away five minutes after the last request. A replica's host name is its node name, so every answer still says which one sent it.

**The gateway asks no node whether it is ready.** Locally it asks every five seconds and leaves out a node that does not answer. In Azure that question would be the request that keeps the nodes running all month. Container Apps checks its own replicas, so `Gateway:HealthSeconds` is nought there.

**Queues in Service Bus in place of tables.** This is the one that decides the bill, and the next section is about it.


## Why the queues move

On a developer's machine the queues between the API and the worker are tables in the messages database ([Messaging](messaging.md)). A table has to be asked whether it holds anything. So a worker reading one is always running, and its database is always being asked something and never pauses. Under the free offer a database has an allowance of compute seconds each month, and a worker polling around the clock would spend it in days.

A Service Bus queue is counted from outside. Azure reads its length and starts a worker when the length is more than nought:

<!-- snippet: brindleDeploymentScale -->
<a id='snippet-brindleDeploymentScale'></a>
```cs
// One worker while anything waits, none once the queue has been empty for five minutes. Azure
// counts the queue as the worker's own identity, so there is no key to keep here either.
static ContainerAppScaleRule WaitingWork(ProvisioningParameter space, ProvisioningParameter identity) =>
    new()
    {
        Name = "waiting-work",
        Custom = new()
        {
            CustomScaleRuleType = "azure-servicebus",
            Metadata =
            {
                ["namespace"] = space,
                ["queueName"] = workQueue,
                ["messageCount"] = "1"
            },
            Identity = identity
        }
    };
```
<sup><a href='/showcase/Brindle.AppHost/Deployment.cs#L146-L165' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeploymentScale' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Which transport a host uses is one setting, `Messaging:Transport`, and the handlers, the commands, every check and the mailbox are the same code in all three:

| `Messaging:Transport` | Queues | Used by |
| --- | --- | --- |
| `InMemory` | None: the API is its own worker | Scenario 1 |
| `SqlServer` | Tables in the messages database | Scenarios 2 and 3 |
| `AzureServiceBus` | Service Bus queues | This scenario |

<!-- snippet: brindleServiceBus -->
<a id='snippet-brindleServiceBus'></a>
```cs
// The same two queues, in Azure Service Bus. A queue that is a table has to be asked whether it
// holds anything, so a worker reading one is always running and its database never rests. A
// Service Bus queue is counted from outside, and that count is what starts a worker that was
// stopped for want of work.
static void ServiceBus(WolverineOptions options, IConfiguration configuration, bool sends, bool handles)
{
    // What Wolverine keeps of its own stays in the messages database: a message on its way out
    // is written there in the sender's transaction and sent once that commits.
    options.PersistMessagesWithSqlServer(Connection(configuration), MessageStore.WolverineSchema);
    options.Policies.UseDurableOutboxOnAllSendingEndpoints();
    options.Policies.UseDurableInboxOnAllListeners();

    // ConnectionStrings:bus names the namespace and holds no key: a host signs in as itself,
    // with the identity its deployment gave it. No host makes a queue either. The deployment
    // declares all three, so Wolverine's own per-node queues are off.
    options
        .UseAzureServiceBusUsingNamedConnection(BusName)
        .SystemQueuesAreEnabled(false);

    if (sends)
    {
        options.PublishMessage<IssuePayment>().ToAzureServiceBusQueue(WorkQueue);
        options.PublishMessage<ScreenClaim>().ToAzureServiceBusQueue(WorkQueue);
        options.PublishMessage<MoveCaseload>().ToAzureServiceBusQueue(WorkQueue);
        options.ListenToAzureServiceBusQueue(DoneQueue);
    }

    if (handles)
    {
        options.ListenToAzureServiceBusQueue(WorkQueue);
        options.PublishMessage<WolverineCommandCompleted>().ToAzureServiceBusQueue(DoneQueue);
    }
}
```
<sup><a href='/showcase/Brindle.Server/Messaging/BrindleMessaging.cs#L167-L201' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleServiceBus' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The messages database stays. Wolverine's outbox is in it, and so is the mailbox a command's outcome waits in for whoever sent it. Both are written to only when a command is sent, so the database rests when the desk does.

A report the worker sends while no API replica is running waits in `done`. The next request anyone makes starts a replica, which reads it. Nothing is lost, and whoever sent the command is told how it ended the next time they open the app, which is what the mailbox is for.


## What it costs

Prices as understood when this was written. They change, and the price pages are the authority: check them before relying on a figure here.

| Piece | Free each month | Past that | What uses it up |
| --- | --- | --- | --- |
| Container registry, Basic | Nothing | About $5 a month, fixed | Existing |
| Container Apps, consumption | 180,000 vCPU-seconds, 360,000 GiB-seconds, 2 million requests | By the second | A host that never stops: a monitor asking for a page every minute, or a browser left open on a live page |
| Azure SQL, free offer | 100,000 vCore-seconds and 32 GB for each database, up to ten databases in a subscription | Nothing: each database is set to pause until the next month | A host that never stops, since a running node keeps its databases awake |
| Service Bus, Basic | Nothing | $0.05 for a million operations | Nothing a demonstration does |
| Log Analytics | 5 GB of logs | By the gigabyte | Debug logging left on |
| Deployment scripts | Nothing | Cents for each deployment | Each deployment runs a short script for each host and database, to give the host's identity its database role |

Used for an afternoon's demonstration a few times a month, that is the registry and little else. Left running with something keeping it awake, the compute allowance of Container Apps is about a hundred hours of one replica at the default size, so about fifty of a gateway and a node together, and the bill grows from there by the second.

Two limits keep a bad month bounded. No app scales past two replicas, and most not past one. And a database whose allowance is spent pauses until the month ends; it does not start to bill. The app is then down until the month ends or the database is moved off the free offer.


## Does it need DDoS protection

Not one that is paid for. Every public address in Azure has the platform's own network-level protection at no charge. The paid plan, DDoS Network Protection, is priced for an organisation's production estate at thousands of dollars a month, and is far out of proportion to a demonstration.

What a demonstration on a public address should worry about is smaller and more likely:

- **A flood that costs money.** Bounded by the replica limits above and by the databases pausing when their allowance is spent. A budget alert on the resource group is worth the two minutes.
- **Strangers using it.** Sign-in is a choice of persona with no password ([Security](security.md)), so anyone who finds the address can read the demonstration's data and send its commands. The data is made up, so nothing is exposed, and anyone can change it. Either restrict the gateway's ingress to known addresses (`az containerapp ingress access-restriction set`), or delete the deployment between showings: it is one command to make again.
- **Being left on.** The most likely way this costs anything.


## Deploying it

The workflow is `.github/workflows/showcase-deploy.yml`, started by hand. It builds the solution, signs in to Azure with the repository's own token, deploys, starts the migrator and waits for it, and then asks the deployment the first things a person would in a browser.

It needs, once:

1. An app registration with a federated credential for this repository's `azure` environment, and the Contributor and User Access Administrator roles on the subscription or on a resource group made beforehand. The second role is for the role assignments the deployment makes for each host's identity.
2. Three variables on the `azure` environment: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`.
3. Two secrets on it, each 32 random bytes in base64: `BRINDLE_CURSOR_KEY` and `BRINDLE_RECORD_KEY`. Changing the first ends every page a browser is partway through; changing the second orphans the record written under the old one.

From a machine, with the Azure CLI signed in and a container runtime running:

```
cd showcase
dotnet tool restore
dotnet aspire deploy --apphost Brindle.AppHost/Brindle.AppHost.csproj
az containerapp job start --name migrator --resource-group <group>
```

`aspire deploy` asks for the subscription, the region, the resource group and the two keys where they are not already set. Building the images is the one step in Brindle that wants a container runtime.

The migrator is a job, so deploying it runs nothing: it is started afterwards, and it brings the three databases up to date and seeds an empty claims database with the demonstration's data. A new version of a node that needs a column the migrator has not yet added is not ready until it has, and Container Apps keeps the version before serving until the new one is. That is the reason [a migration must leave the release before able to run](contracts.md).


## The smoke test

The last step of the workflow, and the only test that runs against a deployment. It is skipped unless `BRINDLE_SMOKE_URL` names a gateway.

<!-- snippet: brindleSmokeTest -->
<a id='snippet-brindleSmokeTest'></a>
```cs
[Test]
public async Task AnAdjusterSignsInAndIsShownTheirBoard()
{
    var url = Url();
    var context = await Browsers.Browser.NewContextAsync(
        locale: "en-GB",
        timezoneId: "UTC");
    await using var closing = context;
    var page = await context.NewPageAsync();
    var errors = new ConcurrentQueue<string>();
    page.PageError += (_, error) => errors.Enqueue(error);

    await page.GotoAsync(url, timeout: waking);
    await page.Locator("[data-persona='priya']").ClickAsync(timeout: waking);

    // The seed's own claims, dated from the day the migrator ran. How many are still open
    // depends on what has been done to the deployment since, so one is enough.
    await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard", timeout: waking);
    await page.Locator("[data-testid='workboard'] .row").First.WaitForAsync(timeout: waking);
    await Assert.That(errors).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Deployed/SmokeTests.cs#L49-L71' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSmokeTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every wait in it is four minutes. A deployment nobody has used for a while has stopped its containers and paused its databases, and the first request waits for a gateway to start, then a node, then a database to resume. The staff app shows its sign-in page as soon as the gateway is up; the wait is on the first thing asked of a node.


## Taking it down

```
az group delete --name <group> --yes
```

or the same workflow with `destroy`. Everything the deployment made is in the one resource group. Nothing is kept: the databases and the record go with it.


## What is checked without a subscription

Three things, on every build ([Scenario 1](scenario-tests.md) and the Showcase workflow).

**The Bicep is what was reviewed.** `showcase/deploy/publish.ps1` runs `aspire publish`, which writes what the AppHost describes into `showcase/deploy/bicep` and signs in to nothing. The folder is committed, and the workflow fails where publishing changes it, so a change to the deployment is a difference in a pull request. It then compiles each file.

**Each host's queues.** Which queues a host reads and writes on Service Bus, worked out from its configuration with the host never started:

<!-- snippet: brindleServiceBusTest -->
<a id='snippet-brindleServiceBusTest'></a>
```cs
[Test]
public Task WhichQueuesEachHostReadsAndWritesOnServiceBus() =>
    Verify(
        new
        {
            Api = Queues(MessagingRole.Api),
            Worker = Queues(MessagingRole.Worker)
        });

static IEnumerable<string> Queues(MessagingRole role)
{
    var builder = Host.CreateApplicationBuilder();
    builder.Configuration.AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["Messaging:Transport"] = nameof(MessageTransport.AzureServiceBus),
            ["ConnectionStrings:messages"] = "Server=nowhere;Database=BrindleMessages",
            ["ConnectionStrings:bus"] = "https://brindle.servicebus.windows.net:443/"
        });
    builder.AddBrindleMessaging(role);

    // Built and not started: starting is what would reach for the namespace.
    using var host = builder.Build();
    var options = host.Services.GetRequiredService<IWolverineRuntime>().Options;
    return options.Transports
        .AllEndpoints()
        .Where(_ => _.Uri.Scheme == "asb")
        .Select(_ => $"{(_.IsListener ? "reads" : "writes to")} {_.Uri}")
        .Order()
        .ToList();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ServiceBusTests.cs#L10-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleServiceBusTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: ServiceBusTests.WhichQueuesEachHostReadsAndWritesOnServiceBus.verified.txt -->
<a id='snippet-ServiceBusTests.WhichQueuesEachHostReadsAndWritesOnServiceBus.verified.txt'></a>
```txt
{
  Api: [
    reads asb://queue/done,
    writes to asb://queue/wolverine-dead-letter-queue,
    writes to asb://queue/work
  ],
  Worker: [
    reads asb://queue/work,
    writes to asb://queue/done,
    writes to asb://queue/wolverine-dead-letter-queue
  ]
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ServiceBusTests.WhichQueuesEachHostReadsAndWritesOnServiceBus.verified.txt#L1-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-ServiceBusTests.WhichQueuesEachHostReadsAndWritesOnServiceBus.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**A published gateway carries the portal.** `download-size.ps1` publishes the gateway as a deployment does, and the portal's files are in a `portal` folder beside it.


## What has not been tried

Each of these is written from documentation and from reading the published Bicep, and none has met Azure.

- **The deployment itself.** `aspire deploy` in the workflow, the names of the settings it reads its answers from, and the build of the solution on Linux, which until now has only been built on Windows.
- **Signing in to SQL as a managed identity.** The connection string Aspire writes says `Authentication="Active Directory Default"`, which the SQL client takes from a package of its own (`Microsoft.Data.SqlClient.Extensions.Azure`, referenced by `Brindle.Server`). Aspire makes every host's identity `db_owner` of the databases it references; a deployment that matters narrows that, as [Database](database.md) describes.
- **Service Bus.** Wolverine's durable outbox and inbox over it, and whether the Basic tier refuses anything Wolverine asks for. No host is allowed to make a queue, so a queue Wolverine wants and the deployment did not declare would show as a failure at start.
- **The scale rule.** That Azure reads the queue's length as the worker's own identity.
- **Freshness.** Cached answers are confirmed by a marker read from the database's log ([Queries](queries.md)). Query Store is on by default in Azure SQL and writes on its own schedule, so fewer answers may be confirmed there than locally.
- **Live queries across a stop.** A held query is a web socket through two ingresses. Whether Container Apps counts an open socket as a reason to keep a replica is what decides whether a browser left open keeps the deployment awake.
- **Sign-in keys.** Container Apps offers to keep Data Protection keys for an app. Brindle keeps its own in the claims database so that every node reads the same ones, and the app's own setting is expected to win.
