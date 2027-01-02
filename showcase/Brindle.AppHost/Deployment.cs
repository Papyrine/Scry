/// <summary>
/// Brindle as it is published to Azure: the same hosts as a developer's machine runs, described
/// for Container Apps, with everything that can stop when nobody is there made to.
/// </summary>
/// <remarks>
/// Nothing here runs when the app is started locally. <c>aspire publish</c> reads it and writes
/// Bicep, and showcase/docs/scenario-azure.md is the page for what that deploys and what it costs.
/// </remarks>
static class Deployment
{
    // The names the hosts know these by (BrindleMessaging, in Brindle.Server). Said again here
    // because this project references no host: a reference would compile each into this one.
    const string busName = "bus";

    const string workQueue = "work";

    const string doneQueue = "done";

    const string deadLetterQueue = "wolverine-dead-letter-queue";

    // What a parameter is given where there is nothing to give it.
    const string none = "none";

    // How long a freeze of the desk lasts here, where nobody is left to end it.
    const string freezeLasts = "00:05:00";

    // begin-snippet: brindleDeployment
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
    // end-snippet

    static void Scale(ContainerApp app, int least, int most)
    {
        app.Template.Scale.MinReplicas = least;
        app.Template.Scale.MaxReplicas = most;
    }

    // The addresses Cloudflare asks from, as it publishes them at https://www.cloudflare.com/ips-v4.
    // The deployment workflow reads that list on every run and says where this one has fallen behind.
    static readonly string[] cloudflare =
    [
        "173.245.48.0/20",
        "103.21.244.0/22",
        "103.22.200.0/22",
        "103.31.4.0/22",
        "141.101.64.0/18",
        "108.162.192.0/18",
        "190.93.240.0/20",
        "188.114.96.0/20",
        "197.234.240.0/22",
        "198.41.128.0/17",
        "162.158.0.0/15",
        "104.16.0.0/13",
        "104.24.0.0/14",
        "172.64.0.0/13",
        "131.0.72.0/22"
    ];

    // begin-snippet: brindleDeploymentEdge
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
    // end-snippet

    static BicepExpression Allowed(string range, int index) =>
        new ObjectExpression(
            new PropertyExpression("name", new StringLiteralExpression($"cloudflare-{index + 1}")),
            new PropertyExpression("ipAddressRange", new StringLiteralExpression(range)),
            new PropertyExpression("action", new StringLiteralExpression("Allow")));

    static IdentifierExpression Named(ProvisioningParameter parameter) =>
        new(parameter.BicepIdentifier);

    // What the deployment was told for a parameter that may be left out. Read here, because a
    // parameter declared with a value of its own is never asked for in the deployment's settings.
    static string Given(IDistributedApplicationBuilder builder, string name) =>
        builder.Configuration[$"Parameters:{name}"] is { Length: > 0 } value ? value : none;

    static BicepExpression Unset(BicepExpression value) =>
        new BinaryExpression(value, BinaryBicepOperator.Equal, new StringLiteralExpression(none));

    // begin-snippet: brindleDeploymentScale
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
    // end-snippet

    static void OwnEndpoints(ProjectResourceOptions options) =>
        options.ExcludeLaunchProfile = true;
}
