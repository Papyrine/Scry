# Scenario 4: somewhere cheap in Azure

The same hosts as [the app run locally](scenario-run-locally.md), in Azure Container Apps, with everything that can stop when nobody is there made to stop. Left alone it costs about what its container registry costs, which is a few dollars a month.

**It is deployed**, from this repository, at <https://showcase.webscry.net>. [A workflow](#deploying-it) deploys whatever passes the Showcase workflow on `main`, the deployment has [a budget that stops it](#the-budget-and-what-stops-it), and [Cloudflare stands in front of it](#cloudflare-in-front-and-nobody-else-let-in). Making it found seven things that reading the documentation had not, all fixed and all listed in [What the first deployment found](#what-the-first-deployment-found). [What has not been tried](#what-has-not-been-tried) is what is left.


## What is deployed

| Piece | In Azure | When nobody is there |
| --- | --- | --- |
| Gateway | A container app, the only one with a public address. Its image carries the staff app and the customer portal | Stopped |
| API | One container app, none to two replicas | Stopped |
| Worker | A container app with no address, none or one replica | Stopped, until a message waits |
| Audit host | A container app, reached through the gateway at `/audit` | Stopped |
| Migrator | A container app job, started by the deployment | Not running |
| Refresh | The migrator again, as a job that puts the data back; started by the workflow each night and at every deployment | Not running |
| Claims, messages and record databases | Azure SQL, serverless, under the free offer | Paused |
| Queues | Service Bus, Basic tier: `work`, `done`, and one for messages a handler gave up on | Holds what is waiting |
| Images | A container registry, Basic tier | The one fixed cost |
| Logs | A Log Analytics workspace, which takes 0.15 GB a day and no more | Nothing |
| A name of its own | A record in Cloudflare, proxied, and a certificate kept in the container environment. Left out, the deployment is the gateway at the address Azure gave it | Nothing |
| The budget | A budget on the resource group, and a Logic App that stops the four apps when it is spent | Nothing |

```mermaid
flowchart LR
    browser["Browser"]
    edge["Cloudflare<br/>where the deployment<br/>has a name"]
    subgraph apps["Container Apps"]
        gateway["Gateway<br/>the only public address"]
        api["API<br/>none to two replicas"]
        audit["Audit host"]
        worker["Worker<br/>started by<br/>a waiting message"]
        migrator["Migrator<br/>a job, run at<br/>each deployment"]
    end
    bus[["Service Bus<br/>the queues"]]
    sql[("Azure SQL, serverless<br/>claims, messages, record")]

    browser --> edge
    edge --> gateway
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
    //
    // Logs are the one meter nothing else here bounds, so a day's are held to a little under a
    // thirtieth of the five gigabytes a month that are free. Past that Azure takes no more
    // until the next day.
    var logs = builder
        .AddAzureLogAnalyticsWorkspace("logs")
        .ConfigureInfrastructure(
            _ =>
            {
                var workspace = _.GetProvisionableResources().OfType<OperationalInsightsWorkspace>().Single();
                workspace.WorkspaceCapping = new()
                {
                    DailyQuotaInGB = 0.15
                };
            });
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

    // The name the deployment answers to, and the certificate Azure holds for that name. Both
    // are "none" for a deployment with no name of its own, which is reached at the address
    // Azure gives the gateway and has nothing in front of it. The certificate is "none" the
    // first time a name is deployed too: it is kept in the environment, and that deployment
    // is what makes the environment. A word and not an empty value, because Aspire takes a
    // parameter with an empty value for one nobody has answered and stops the deployment.
    var domain = builder.AddParameter("domain", () => Given(builder, "domain"));
    var certificate = builder.AddParameter("certificate", () => Given(builder, "certificate"));

    // A job, not an app: it is started, brings the three databases up to date, seeds an empty
    // one, and exits. The deployment workflow starts it and waits for it before it lets a new
    // revision of anything else take a request.
    builder
        .AddDotnetProject("migrator", "../Brindle.Migrator/Brindle.Migrator.csproj")
        .WithReference(database)
        .WithReference(messages)
        .WithReference(record)
        .PublishAsAzureContainerAppJob();

    // The same program told to put the data back as it started, which the deployment workflow
    // starts each night. A job of its own, and not the migrator started with another setting:
    // a job is started as it was declared, and one started with something overridden has to be
    // told everything else about itself again.
    builder
        .AddDotnetProject("refresh", "../Brindle.Migrator/Brindle.Migrator.csproj")
        .WithReference(database)
        .WithEnvironment("Brindle__Refresh", "true")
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

        // Anyone can reach this desk and sign in as anyone. So it takes no web address and no
        // word from its list in what is written on it, says on its sign-in page that the data
        // is shared, and ends a freeze by itself, since whoever started one has gone home.
        .WithEnvironment("Brindle__Public", "true")
        .WithEnvironment("Brindle__FreezeLasts", freezeLasts)

        // And is there to be looked at, so the Lens may have a tab's commands held, here and in
        // the worker, to watch what the app does while work is slow.
        .WithEnvironment("Brindle__Lens__Delay", "true")

        // The query explorer too, at /api/explorer, for anyone signed in as staff.
        .WithEnvironment("Brindle__Explorer", "true")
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
        .WithEnvironment("Brindle__FreezeLasts", freezeLasts)
        .WithEnvironment("Brindle__Lens__Delay", "true")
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
        .PublishAsAzureContainerApp(
            (infrastructure, app) =>
            {
                Scale(app, 0, 1);
                BehindCloudflare(infrastructure, app, domain, certificate);
            });
}
```
<sup><a href='/showcase/Brindle.AppHost/Deployment.cs#L27-L197' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeployment' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.AppHost/Deployment.cs#L295-L314' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeploymentScale' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Server/Messaging/BrindleMessaging.cs#L173-L207' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleServiceBus' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The messages database stays. Wolverine's outbox is in it, and so is the mailbox a command's outcome waits in for whoever sent it. Both are written to only when a command is sent. What each release's clients send is kept there too, and is written to every few minutes while somebody is asking something. So the database rests when the desk does.

A report the worker sends while no API replica is running waits in `done`. The next request anyone makes starts a replica, which reads it. Nothing is lost, and whoever sent the command is told how it ended the next time they open the app, which is what the mailbox is for.

On the deployment, a fraud screening sent from a claim's page while the worker was stopped had its outcome on the page, with no reload, 52 seconds later. A worker was starting 37 seconds after the click, running 12 seconds after that, and done 3 seconds later. Looked at again twenty minutes on, it had stopped.


## What it costs

Prices as understood when this was written. They change, and the price pages are the authority: check them before relying on a figure here.

| Piece | Free each month | Past that | What uses it up |
| --- | --- | --- | --- |
| Container registry, Basic | Nothing | About $5 a month, fixed | Existing |
| Container Apps, consumption | 180,000 vCPU-seconds, 360,000 GiB-seconds, 2 million requests | By the second | A host that never stops: a monitor asking for a page every minute, or a browser left open on any page of the staff app |
| Azure SQL, free offer | 100,000 vCore-seconds and 32 GB for each database, up to ten databases in a subscription | Nothing: each database is set to pause until the next month | A host that never stops, since a running node keeps its databases awake |
| Service Bus, Basic | Nothing | $0.05 for a million operations | Nothing a demonstration does |
| Log Analytics | 5 GB of logs | Nothing: the workspace takes 0.15 GB a day, which is under a thirtieth of the 5 GB, and no more until the next day | Debug logging left on, which now costs the day's later logs and no money |
| Deployment scripts | Nothing | Cents for each deployment | Each deployment runs a short script for each host and database, to give the host's identity its database role |
| The name | Nothing | $11.86 a year for `webscry.net` at Cloudflare's registrar, which sells a name for what the registry charges | Existing |
| Cloudflare | Everything used here | Nothing | Nothing |
| The budget and its Logic App | The budget | A fraction of a cent for each action the Logic App runs, and a cutoff is a handful | Nothing: it runs when the budget is spent |

Used for an afternoon's demonstration a few times a month, that is the registry, the name and little else. Left running with something keeping it awake, the compute allowance of Container Apps is about a hundred hours of one replica at the default size, so about fifty of a gateway and a node together, and the bill grows from there by the second.

A browser left open is something keeping it awake. With one workboard open and nothing asked for eleven minutes, the gateway and a node were both still running, where Container Apps stops an app five minutes after its last request: the page's web socket and its mailbox stream are requests that have not ended. The audit host and the worker, which nothing was holding open, had both stopped.

Four limits keep a bad month bounded. No app scales past two replicas, and most not past one. A database whose allowance is spent pauses until the month ends; it does not start to bill. The logs stop at their daily cap. And the month has [a budget](#the-budget-and-what-stops-it), which stops the apps when it is spent.


## The budget, and what stops it

A subscription that is billed for what it uses has no limit of its own, and a budget in Azure only sends word. So the deployment carries something that acts on the word. It is `showcase/deploy/guard/guard.bicep`, written by hand, since none of it is part of the app, and applied to the resource group by the workflow after every deployment:

- **A budget** on the resource group for the month, so that it counts what the deployment costs and nothing else in the subscription. The amount is the `BRINDLE_BUDGET` variable, in the currency the subscription is billed in.
- **An action group**, which is the only thing a budget can call, with one receiver.
- **A Logic App**, the receiver. It asks Azure to stop each of the four container apps, signing in as itself.
- **A role made for it**, on this resource group, that may read a container app and stop one. It cannot start one, change one or read a secret.

<!-- snippet: brindleBudget -->
<a id='snippet-brindleBudget'></a>
```bicep
// On the group, so it counts what the deployment costs and nothing else in the subscription.
resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'brindle-monthly'
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: start
    }
    notifications: {
      // Half spent: a word, and nothing done.
      half: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: [
          email
        ]
      }

      // On course to spend it all: a word, while there is still time to look.
      heading: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [
          email
        ]
      }

      // Spent: the apps are stopped.
      spent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [
          email
        ]
        contactGroups: [
          spent.id
        ]
      }
    }
  }
}
```
<sup><a href='/showcase/deploy/guard/guard.bicep#L132-L182' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBudget' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**What a cutoff leaves.** A stopped app costs nothing, and a database nothing asks anything of pauses after its hour. The registry's few dollars carry on. Nothing is deleted: the claims, the record and whatever waits in a queue are there when the apps start again. A stopped gateway's address answers `404`.

**What keeps it stopped.** A stop is worth nothing if the next push to `main` undoes it. The workflow's first job asks whether the gateway is stopped, and a run the Showcase workflow started deploys nothing where it is, and says so in its summary. Only a run started by hand starts the apps again, and then deploys. The same workflow run with `stop` does by hand what the budget does.

**About a day late.** Azure works a budget out about once a day, from costs that are themselves hours old. The cutoff bounds a month and not an hour. What bounds an hour is the replica limits, and Cloudflare.

**What was tried.** Calling the Logic App stopped all four apps. A test notification sent through the action group, as a budget alert (`az monitor action-group test-notifications create`), stopped them again. A run started by hand started them and deployed. No real budget alert has arrived, and no run the Showcase workflow started has met stopped apps: [What has not been tried](#what-has-not-been-tried).


## Cloudflare in front, and nobody else let in

Every public address in Azure has the platform's own protection against a flood at the network level, at no charge. The paid plan, DDoS Network Protection, is priced for an organisation's estate at thousands of dollars a month, far out of proportion to a demonstration. Cloudflare's free plan absorbs a flood aimed at a name it proxies, with no meter, and that is what stands in front of this deployment. It takes three things, and each is needed.

**The name is proxied.** `showcase.webscry.net` is a record in Cloudflare that points at the gateway's address in Azure, with the proxy on: a browser reaches Cloudflare, and Cloudflare reaches Azure. The workflow writes the record after every deployment, because the gateway's own address changes if the resource group is deleted and made again.

**Azure answers Cloudflare and nobody else.** The address Azure gave the gateway is public, and a flood sent straight to it would go round Cloudflare. So the gateway's ingress lets in the fifteen ranges Cloudflare publishes for its own addresses and refuses everyone else. A request sent straight to the `azurecontainerapps.io` address is answered `403`. The ranges are written into the deployment, and every run of the workflow reads Cloudflare's list and warns where the two have come apart.

**A certificate Azure can show Cloudflare.** Azure issues a free certificate for a name it can reach itself, and a proxied name leads to Cloudflare. So the certificate is one from Cloudflare's own Origin CA, which Cloudflare trusts and nobody else has to. The workflow makes a key on its runner, has Cloudflare sign a request for fifteen years, uploads both to the container environment, and deletes the key: it is kept nowhere but in Azure. The zone is set to check that certificate (Full, strict).

<!-- snippet: brindleDeploymentEdge -->
<a id='snippet-brindleDeploymentEdge'></a>
```cs
// A name of its own for the gateway, with Cloudflare in front of it and nobody else let in.
// All of it hangs on the name: a deployment given none has neither list, and is the gateway at
// the address Azure gave it.
static void BehindCloudflare(
    AzureResourceInfrastructure infrastructure,
    ContainerApp app,
    IResourceBuilder<ParameterResource> domain,
    IResourceBuilder<ParameterResource> certificate)
{
    var name = Named(domain.AsProvisioningParameter(infrastructure));
    var held = Named(certificate.AsProvisioningParameter(infrastructure));
    var environment = Named(
        infrastructure.GetProvisionableResources()
            .OfType<ProvisioningParameter>()
            .Single(_ => _.BicepIdentifier == "apps_outputs_azure_container_apps_environment_id"));

    // The certificate is one Cloudflare issues for the far side of its own connection, uploaded
    // to the environment. Azure's free certificates need Azure to reach the name itself, and a
    // name behind Cloudflare leads to Cloudflare. Until one is uploaded the name is claimed and
    // not yet answered.
    var bound = new ObjectExpression(
        new PropertyExpression("name", name),
        new PropertyExpression(
            "bindingType",
            new ConditionalExpression(
                Unset(held),
                new StringLiteralExpression("Disabled"),
                new StringLiteralExpression("SniEnabled"))),
        new PropertyExpression(
            "certificateId",
            new ConditionalExpression(
                Unset(held),
                new NullLiteralExpression(),
                new InterpolatedStringExpression([environment, new StringLiteralExpression("/certificates/"), held]))));

    var ingress = app.Configuration.Ingress;
    ingress.CustomDomains = BicepList<ContainerAppCustomDomain>.FromExpression(
        _ => new(),
        new ConditionalExpression(Unset(name), new ArrayExpression(), new ArrayExpression(bound)));

    // Cloudflare can only stand in front of an address that answers nobody else. Without this
    // the address Azure gave the gateway would still answer anyone who found it.
    ingress.IPSecurityRestrictions = BicepList<ContainerAppIPSecurityRestrictionRule>.FromExpression(
        _ => new(),
        new ConditionalExpression(
            Unset(name),
            new ArrayExpression(),
            new ArrayExpression([.. cloudflare.Select(Allowed)])));
}
```
<sup><a href='/showcase/Brindle.AppHost/Deployment.cs#L226-L276' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDeploymentEdge' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

All of it hangs on one parameter, the name. Given none, the Bicep writes neither list, and the deployment is the gateway at the address Azure gave it, which is how [the first run](#deploying-it) was made.

Two more records and one more pass come with a name. Azure binds a name to an app only for a subscription the name's owner has named, in a `TXT` record beside it (`asuid.showcase`), which the workflow writes before it deploys. And a first deployment has no container environment to hold a certificate, so it deploys, makes and uploads the certificate, and deploys again to bind the name to it. Every later run finds the certificate and deploys once.

**The zone's settings** are made once, by hand, in Cloudflare's dashboard, and are in no file here:

| Setting | Value | Why |
| --- | --- | --- |
| SSL/TLS encryption | Full (strict) | Cloudflare reaches Azure over TLS and checks the certificate it is shown |
| Always Use HTTPS | On | |
| Minimum TLS version | 1.2 | |
| Email Address Obfuscation | Off | It rewrites a page and adds a script. The gateway serves under `script-src 'self'` ([Security](security.md)), which refuses one |
| Rocket Loader | Off | The same |
| Web Analytics | Off | The same |
| Rate limiting | One rule: more than 200 requests in 10 seconds to `/api/` from one address are blocked for 10 seconds. What starts `/api/explorer/_` is left out | The free plan has one rule, and `/api/` is everything that reaches a node and a database. What is left out is the query explorer's own files, which [its page](#a-desk-anyone-can-reach) asks for more than 200 of at once |

**What was seen through it.** The staff app's first page arrives as the 709 bytes the gateway sent, with its content policy header, and nothing added. A page's web socket connects, so live queries are held through Cloudflare. A node's answer arrives still compressed as the node compressed it, with its tag unchanged, and a repeat of the query is answered `304`. The smoke test's browser, on a GitHub runner, was not challenged. The query explorer opens, on a first visit and again on a second, and runs a query and shows its SQL.

**What Cloudflare does not do.** Sign-in is a choice of persona with no password ([Security](security.md)), so anyone who finds the address can read the demonstration's data and send its commands. The data is made up, so nothing is exposed, and anyone can change it. That is left open on purpose, as a showcase, and [the next section](#a-desk-anyone-can-reach) is what is done about it. And Cloudflare gives up on a request that has had no answer for 100 seconds, which a visit to a deployment that has been asleep for an hour may come near: see [What has not been tried](#what-has-not-been-tried).


## A desk anyone can reach

Every visitor signs in as one of the same few people, so each one reads what the last one wrote: a note on a claim, a payee, the reason a claim was withdrawn, the reason the desk is frozen across the top of every page. Four things are done about that, and each is off everywhere but here. Two settings turn them on, which the deployment gives the API: `Brindle:Public` and `Brindle:FreezeLasts`.

**The data is put back every night.** This is the one that matters, since it also undoes what no rule about text can catch. The `refresh` job is the migrator told to empty every table the seed writes and seed them again:

<!-- snippet: brindleSeedAgain -->
<a id='snippet-brindleSeedAgain'></a>
```cs
public static async Task Again(ClaimsContext context, DateTimeOffset now, SeedSize size, Cancel cancel = default)
{
    var tables = context.Model.GetEntityTypes()
        .Where(_ => _.ClrType != typeof(SigningKey) && _.GetTableName() is not null)
        .Select(_ => $"[{_.GetSchema() ?? "dbo"}].[{_.GetTableName()}]")
        .Distinct()
        .ToList();

    await using var transaction = await context.Database.BeginTransactionAsync(cancel);

    // No order of deleting suits every foreign key, so they are not checked while the tables
    // empty, and are checked again, every row, once each table is.
    var sql = new StringBuilder();
    foreach (var table in tables)
    {
        sql.AppendLine($"alter table {table} nocheck constraint all;");
    }

    foreach (var table in tables)
    {
        sql.AppendLine($"delete from {table};");

        // A table that has never held a row gives its first row the number it is set back to,
        // and any other the number after it.
        sql.AppendLine(
            $"""
             if exists (
                 select 1 from sys.identity_columns
                 where object_id = object_id('{table}') and last_value is not null)
               dbcc checkident('{table}', reseed, 0) with no_infomsgs;
             """);
    }

    foreach (var table in tables)
    {
        sql.AppendLine($"alter table {table} with check check constraint all;");
    }

    await context.Database.ExecuteSqlRawAsync(sql.ToString(), cancel);

    var seeder = new Seeder(context, now, size);
    await seeder.Run(cancel);
    await transaction.CommitAsync(cancel);
}
```
<sup><a href='/showcase/Brindle.Database/Seeding/Seed.cs#L54-L99' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSeedAgain' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The workflow starts it at 17:00 UTC, by hand with the `refresh` action, and at the end of every deployment, after the migrator: a deployment is then the commit it was built from and the seed's data, with nothing a visitor wrote under an earlier one. A nightly run does nothing where the apps are stopped, since the budget stopped them to stop the spending, and nothing where nobody asked the API anything since the night before, which Azure's own count of the API's requests says without waking a database. A database woken every night for nothing would use most of a month's free allowance.

Only the claims database is put back. The record keeps what it recorded, which is what a record is for, so text that was written and read during a day is still in what the privacy officer's page shows of that day.

**A web address is refused, and so is a word from a short list.** A command validator on each command with text in it asks one class:

<!-- snippet: brindlePublicText -->
<a id='snippet-brindlePublicText'></a>
```cs
sealed partial class PublicText
{
    public const string Setting = "Brindle:Public";

    const string Shared = "Everyone who visits reads what is written here.";

    readonly HashSet<string> words;

    public PublicText(IConfiguration configuration)
    {
        On = configuration.GetValue(Setting, false);
        words = On ? ReadWords() : [];
    }

    /// <summary>Whether this desk is one anyone can reach.</summary>
    public bool On { get; }

    /// <summary>Why that text is not taken, or null where it is.</summary>
    public string? Refuse(string? text)
    {
        if (!On ||
            string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (Address().IsMatch(text))
        {
            return $"Leave web addresses out. {Shared}";
        }

        return Tokens(text).Any(Listed) ? $"Choose other words. {Shared}" : null;
    }
```
<sup><a href='/showcase/Brindle.Server/Public/PublicText.cs#L13-L47' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePublicText' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The refusal is an error against the field, as any other validator's is, so the form says it where the text was typed. A length needed no rule: every one of these fields already has a `StringLength` in the model. The list is short, whole words only, and leaves out any word a claim has a use for. It stops the careless and nobody determined, which is why it comes second.

<!-- snippet: brindlePublicDeskTest -->
<a id='snippet-brindlePublicDeskTest'></a>
```cs
[Test]
public async Task APublicDeskRefusesALinkAndSaysWhichFieldItWasIn()
{
    await using var app = await BrindleApp.Start("Public", _ => _["Brindle:Public"] = "true");
    var claim = Stories.Roof(app);
    var desk = await app.As("priya");

    var refused = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Best roofers in town: roofdeals.com"});
    await Assert.That(refused.Status).IsEqualTo(ScryCommandStatus.Failed);
    var error = refused.Errors.Single();
    await Assert.That(error.Member).IsEqualTo(nameof(Brindle.Model.AddNote.Text));
    await Assert.That(error.Message).IsEqualTo("Leave web addresses out. Everyone who visits reads what is written here.");

    var taken = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang; the tarpaulin is holding."});
    await Assert.That(taken.Status).IsEqualTo(ScryCommandStatus.Completed);

    // And its sign-in page is told that the desk is shared, beside the list of who to be.
    var session = new SessionClient(app.Anonymous());
    await session.Personas();
    await Assert.That(session.Shared).IsTrue();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/PublicDeskTests.cs#L52-L74' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePublicDeskTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

**A freeze ends by itself after five minutes.** Finance freezes the desk and finance ends the freeze, and here finance is a visitor who has since closed the page. Past its time a freeze answers as no freeze at once, on every node, and the node that read it takes its row away, which is what the banner reads:

<!-- snippet: brindleFreezeLasts -->
<a id='snippet-brindleFreezeLasts'></a>
```cs
sealed class FreezeState(IConfiguration configuration, DeskClock clock)
{
    public const string LastsSetting = "Brindle:FreezeLasts";

    readonly TimeSpan fresh = configuration.GetValue("Brindle:FreezeKeptFor", TimeSpan.FromSeconds(1));

    readonly Lock sync = new();
    long read;
    bool known;
    string? reason;
    DateTimeOffset? ends;

    /// <summary>How long a freeze lasts where nobody ends it, or null where it lasts until somebody does.</summary>
    public TimeSpan? Lasts { get; } = configuration.GetValue<TimeSpan?>(LastsSetting);

    /// <summary>Whether the freeze this node last read has outlasted its time and is still to be taken away.</summary>
    public bool Overdue
    {
        get
        {
            lock (sync)
            {
                return ends <= clock.GetUtcNow();
            }
        }
    }

    public string? Reason(DbContext data)
    {
        lock (sync)
        {
            if (known &&
                Stopwatch.GetElapsedTime(read) < fresh)
            {
                return Current();
            }
        }

        // Not tracked, and outside the lock: a slow read holds up nobody but its own request.
        var stored = data.Set<Freeze>()
            .AsNoTracking()
            .Select(_ => new {_.Reason, _.StartedAt})
            .FirstOrDefault();
        Set(stored?.Reason, stored?.StartedAt);
        lock (sync)
        {
            return Current();
        }
    }

    public void Set(string? value, DateTimeOffset? started)
    {
        lock (sync)
        {
            reason = value;
            ends = value is null ? null : started + Lasts;
            known = true;
            read = Stopwatch.GetTimestamp();
        }
    }

    // A freeze past its time is no freeze, whether or not its row has been taken away yet.
    string? Current() =>
        ends <= clock.GetUtcNow() ? null : reason;
}
```
<sup><a href='/showcase/Brindle.Server/Commands/Freeze.cs#L18-L84' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFreezeLasts' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page a freeze is started on says how long it will last. It is told by a `Brindle-Freeze-Lasts` header beside the one below, and says nothing where a freeze lasts until finance ends it.

**The sign-in pages say so.** The answer that lists who can sign in carries a `Brindle-Shared` header on a public desk, and the staff app and the portal each add a line under their list: that the desk is shared, that the data is made up, and that it is put back every night.

**A visitor can have their own commands held.** The deployment gives the API and the worker `Brindle:Lens:Delay`, so the Lens offers [Hold commands](lens.md#holding-commands) here as it does on a developer's machine. That lets a stranger ask a server to wait, which is left open because little can be had by it. It takes a sign-in, a command is held for no more than 30 seconds, and one held in its request keeps nothing in the database waiting. The worker runs at least five messages at once, so a held payment delays another visitor's only where five are held together.

**And can write a query of their own.** The deployment gives the API `Brindle:Explorer`, so [the query explorer](agents-and-explorer.md#the-query-explorer) is at `/api/explorer` for anyone signed in as staff. It reads what that person reads and changes nothing. It also shows the SQL a query becomes, and with it the names of tables and the shape of each policy, all of which are in this repository already. Its page asks for 256 files as it opens, on every visit, and all of them are under `/api/`: more than the rate limit [above](#cloudflare-in-front-and-nobody-else-let-in) lets one address ask for. So that rule leaves out `/api/explorer/_framework/` and `/api/explorer/_content/`, which are 251 of them and reach no database. Asked for 260 times in half a second, an address under the first was never blocked, and one the rule still covers was blocked at about 200.


## Deploying it

The workflow is `.github/workflows/showcase-deploy.yml`. It runs when the Showcase workflow has passed for a push to `main`, deploying the commit that workflow tested, and it can be started by hand with one of three actions: `deploy`, `stop` and `destroy`.

A deployment, in order:

| Step | What it does |
| --- | --- |
| Build | The whole solution, on Linux, which also builds the portal the gateway's image carries |
| Start what was stopped | Only in a run started by hand that found the apps stopped |
| Claim the name | The `TXT` record that lets Azure bind the name |
| Deploy | `aspire deploy`: an image of each host, everything in `showcase/deploy/bicep`, and each container app pointed at its new image |
| Make the certificate, and deploy again | Only where the environment holds no certificate |
| Point the name at the gateway | The proxied record |
| Guard the budget | `guard.bicep`, with the budget's amount and who is told |
| Migrate | Starts the migrator job and waits for it |
| Smoke test | A browser, at the deployment's address |

Three runs took between nine and a half and eleven minutes: two for the build, four to five for the deployment, one for the migrator, and the rest in installing things.

It needs, once:

1. The resource providers the deployment uses registered on the subscription: `Microsoft.App`, `Microsoft.ContainerRegistry`, `Microsoft.Sql`, `Microsoft.ServiceBus`, `Microsoft.OperationalInsights`, `Microsoft.ManagedIdentity`, `Microsoft.ContainerInstance`, `Microsoft.Storage`, `Microsoft.Insights`, `Microsoft.Logic` and `Microsoft.Consumption`.
2. An app registration with a federated credential for this repository's `azure` environment, and the Contributor and User Access Administrator roles on the subscription. The second role is for the role assignments the deployment makes for each host's identity, and for the role the budget's Logic App is given. The credential's subject has to be the one GitHub's token carries, and [the first run found](#what-the-first-deployment-found) that it is not the one the documentation shows.
3. An `azure` environment on the repository that takes deployments from `main` and no other branch, so that no other branch's workflow can ask for what follows.
4. Four variables on it: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, and `BRINDLE_BUDGET`, the month's limit as a whole number.
5. Three secrets on it. `BRINDLE_CURSOR_KEY` and `BRINDLE_RECORD_KEY` are each 32 random bytes in base64: changing the first ends every page a browser is partway through, and changing the second orphans the record written under the old one. `BRINDLE_ALERT_EMAIL` is who the budget writes to, kept as a secret so that an address is not in a public repository.
6. For a name of its own, two more variables and one more secret: `BRINDLE_DOMAIN`, the name; `CLOUDFLARE_ZONE_ID`, the zone it is in; and `CLOUDFLARE_API_TOKEN`, a token for that zone alone that may edit its DNS records and its SSL certificates. With none of the three, every step about a name is left out.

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

The last step of the workflow, and the only test that runs against a deployment. It is skipped unless `BRINDLE_SMOKE_URL` names a gateway. Where the deployment has a name the test asks at that name, through Cloudflare, since the address Azure gave the gateway then answers nobody else.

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

    // A deployment is a desk anyone can reach, and its sign-in page says that it is shared.
    await Assertions.Expect(page.Locator("[data-testid='shared-notice']")).ToBeVisibleAsync(timeout: waking);
    await page.Locator("[data-persona='priya']").ClickAsync(timeout: waking);

    // The seed's own claims, dated from the day the migrator ran. How many are still open
    // depends on what has been done to the deployment since, so one is enough.
    await Assertions.Expect(page.Locator("h1")).ToHaveTextAsync("Workboard", timeout: waking);
    await page.Locator("[data-testid='workboard'] .row").First.WaitForAsync(timeout: waking);
    await Assert.That(errors).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Deployed/SmokeTests.cs#L49-L74' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSmokeTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every wait in it is four minutes. A deployment nobody has used for a while has stopped its containers and paused its databases, and the first request waits for a gateway to start, then a node, then a database to resume. The staff app shows its sign-in page as soon as the gateway is up; the wait is on the first thing asked of a node. The first request to a gateway that had stopped was answered in 44 seconds.


## Taking it down

The workflow with `stop` stops the four apps and keeps everything, which is what [the budget](#the-budget-and-what-stops-it) does. The workflow with `deploy` starts them again.

```
az group delete --name <group> --yes
```

or the workflow with `destroy`, deletes it. Everything the deployment made is in the one resource group, the budget and what stops it included. Nothing is kept: the databases and the record go with it. The name's records in Cloudflare stay, pointing at an address that is gone, until the next deployment makes its certificate again and points them at the new one.


## What is checked without a subscription

Three things, on every build ([Scenario 1](scenario-tests.md) and the Showcase workflow).

**The Bicep is what was reviewed.** `showcase/deploy/publish.ps1` runs `aspire publish`, which writes what the AppHost describes into `showcase/deploy/bicep` and signs in to nothing. The folder is committed, and the workflow fails where publishing changes it, so a change to the deployment is a difference in a pull request. It then compiles each file under `showcase/deploy`, the budget's among them.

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


## What the first deployment found

Seven things, none of which a build with no subscription could have found. Each is fixed.

**The name GitHub signs in under.** Azure takes the workflow's token for a sign-in where the token's subject is the one the app registration was told to expect. The documented subject is `repo:{owner}/{repository}:environment:{name}`. The token this repository is given names the owner and the repository by number as well, as `repo:{owner}@{id}/{repository}@{id}:environment:azure`, and the first run was refused (`AADSTS700213`). The refusal quotes the subject it was shown, which is the one to give the credential.

**The CLI stops to ask.** The container app commands are an extension of the Azure CLI, which asks before it fetches one, and a workflow has nobody to answer. `az config set extension.use_dynamic_install=yes_without_prompt` comes first.

**A browser needs more than itself on Linux.** The tests fetch Chromium where it is missing, and on a bare Linux runner Chromium wants system libraries nothing had fetched. The workflow runs Playwright's own install with `--with-deps` before the smoke test.

**The migrator has no place in `master`.** It asked `master` whether each of its databases was there, which is where that is asked on a developer's machine. Azure had made the databases and made the migrator's identity a user in each, and nobody in `master`, so the question was refused as a failed sign-in. The migrator now asks the database itself first: [Database](database.md#from-localdb-to-sql-server).

**A parameter with nothing in it stops a deployment.** The name and its certificate are parameters, and a deployment with no name has nothing to give them. Aspire takes a parameter whose value is empty for one nobody has answered, and stops. So each is the word `none` where there is nothing to say, and the Bicep compares with that.

**A parameter with a value of its own is never asked for.** Declared with `none` as a literal, the name was never read from the deployment's settings: the run that was given a name deployed a gateway with none. Cloudflare answered `525`, having been shown no certificate, while the address Azure gave the gateway still answered anyone. The value is now read from the settings in the parameter's own callback.

**Cached answers were confirmed after a write.** The one that mattered, because nothing failed. A query asked as a URL is answered `304` for as long as a marker read from the database has not moved ([Queries](queries.md#once-changed)). On the deployment, a note was added to a claim, and the list of regions, asked for again with the tag from before the note, was confirmed. It went on being confirmed, 232 times over the four minutes after. A reserve set on the same claim moved the tag within a second.

The marker is where the transaction log ends, which any write moves, for a host that may read the server's state. A host's identity in Azure SQL has a place in its databases and none on the server, and the marker is then the change tracking version beside the last row version. Brindle's database tracked nothing and had a row version on one table, `Claims`. A write to any other table left every cached answer confirmed. The same marker is what tells a node of a write it did not make ([Live queries](live.md)), so by the same reading such a write would have reached a query held on another node only at that query's next poll.

Two migrations turn change tracking on, for the database and for every table in it, and a test holds every later table to the same: [Database](database.md#from-localdb-to-sql-server). With them deployed the experiment was run again, asking once a second: seventeen answers confirmed, a note added, and a new tag 1.4 seconds after it. Every answer for the forty seconds after that was confirmed again.

What worked as it was written: the build on Linux, `aspire deploy` and the names of the settings it reads its answers from, every host's sign-in to SQL as its own identity, Wolverine's durable outbox and inbox over the Basic tier of Service Bus with no host allowed to make a queue, the rule that starts a worker from the length of a queue, and sign-in keys read from the claims database by every host: the audit host was shown a sign-in an API node had made, and read it.

**A run nobody started deployed, at the second attempt.** The first push to `main` after the workflow was merged passed the Showcase workflow, and this one started by itself and chose to deploy the commit that was tested. Its deployment then failed: Azure could not make the container it runs `audit-roles-sql` in, the script that makes a host a user in its databases, and said `DeploymentScriptContainerGroupCreationFailed` and nothing more. The same script had run in each deployment before it. The failed job was run again with nothing changed and passed in under ten minutes, the migrator and the smoke test included.

**Fifteen scripts start at once, in a subscription allowed ten cores.** The next automatic deployment lost three of those scripts the same way, and again passed when run again. Each host is made a user in each of its databases by a script of Aspire's, each script runs in a container instance of its own, and all of them start together: twelve until the `refresh` job was added, fifteen since. The subscription's quota for container instances in the region is ten cores. Azure does not run a script again that has run and not changed, so a second attempt runs only the ones that were lost, and most deployments run none. The workflow now makes that second attempt itself. A subscription with a larger quota would not need it.

**A refresh waiting behind a deployment was cancelled by the next deployment.** The whole workflow was one queue, and GitHub keeps one waiting run to a queue: a newer one takes the place of the one before it. That suits deployments, the newest being the one wanted. It cost the first refresh started by hand, which never ran. The queue is now the deployment jobs' own, the refresh has another, and what keeps a refresh out of a migration's way is that it waits for the migrator to finish.

**The refresh put the data back.** Started by hand, it took 65 seconds. A note written on a claim a minute before was gone, the claim was at the address it had been at, and a browser signed in before it was still signed in after.


## What has not been tried

- **A run nobody started, finding the apps stopped.** A run has followed a passing Showcase run on `main` and deployed what it tested: see [What the first deployment found](#what-the-first-deployment-found). That such a run leaves stopped apps stopped is written and not yet seen.
- **A deployment's refresh.** The step that puts the data back after the migrator has not yet run.
- **A night's refresh.** The job that puts the data back has run in Azure, started by hand. It has not yet run on its schedule, and no night has yet been skipped: the count of requests it is skipped by was read from the deployment by hand, on a day that had some.
- **A freeze ending by itself, here.** Tested against a clock that stands still. Nobody has frozen the deployed desk and watched it thaw.
- **A real budget alert.** The path from the action group to stopped apps was tested with Azure's own test notification. What a budget sends when it is in fact spent, and how late, has not been seen.
- **A first deployment with a name, in one run.** Each step has run: the claim, the first deployment, the certificate made and uploaded, the second deployment, the record. They have not run together since the name's parameter was put right, so a deployment into an empty resource group with a name has not been seen end to end.
- **A visit after an hour asleep.** A stopped gateway took 44 seconds over its first answer, and a stopped audit host about as long, each with its databases awake. A database paused for the hour has to resume as well, and Cloudflare gives up at 100 seconds with no answer. The staff app's first page comes from the gateway alone, so it is the first thing asked of a node that would be given up on.
- **A held command the worker carries.** One held in its request has been: a command asked to wait five seconds was answered in five, and the same command without the wait in a twentieth of one. That the wait also travels on a message over Service Bus has not been seen, since the tests carry theirs in SQL Server.
- **Two nodes at once.** Nothing has yet made Azure start a second API replica, so a change reaching a query held on the other replica has only been seen locally.
- **Client usage.** The build that keeps [what each release's clients send](contracts.md#4-removing) is newer than the one deployed, so no file has yet been fetched from a deployment.
- **Narrower roles.** Aspire makes every host's identity `db_owner` of the databases it references; a deployment that matters narrows that, as [Database](database.md) describes.
- **A month's bill.** The costs above are from the price pages. No month has yet ended.
