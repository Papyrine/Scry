namespace Brindle.Server;

/// <summary>What a host does with messages: sends commands on and hears how they ended, or handles them.</summary>
public enum MessagingRole
{
    Api,
    Worker
}

/// <summary>What carries a message from the host that sends it to the one that handles it.</summary>
public enum MessageTransport
{
    /// <summary>Nothing: the API is its own worker. The default, and what the tests run on.</summary>
    InMemory,

    /// <summary>Queues that are tables in the messages database. Nothing to install.</summary>
    SqlServer,

    /// <summary>Azure Service Bus queues, which a worker can be woken by and so need not be running to watch.</summary>
    AzureServiceBus
}

/// <summary>
/// Wolverine, set up one way for every host. Which transport carries the messages is configuration
/// (<c>Messaging:Transport</c>), so the same handlers run in one process under test and across
/// several when deployed.
/// </summary>
public static class BrindleMessaging
{
    /// <summary>The name of the connection string for the database messages are kept in.</summary>
    public const string ConnectionName = "messages";

    /// <summary>The queue commands wait in for the worker.</summary>
    public const string WorkQueue = "work";

    /// <summary>The queue the worker's reports wait in for whichever API node takes them.</summary>
    public const string DoneQueue = "done";

    /// <summary>The name of the connection a deployment on Service Bus names its namespace by.</summary>
    public const string BusName = "bus";

    /// <summary>
    /// Where Service Bus puts a message its handler gave up on. Wolverine's own name for it, said
    /// here because the deployment has to make the queue: no host may.
    /// </summary>
    public const string DeadLetterQueue = "wolverine-dead-letter-queue";

    /// <summary>What <c>Messaging:Transport</c> asks for.</summary>
    public static MessageTransport Transport(IConfiguration configuration) =>
        configuration["Messaging:Transport"] is {Length: > 0} named
            ? Enum.Parse<MessageTransport>(named, ignoreCase: true)
            : MessageTransport.InMemory;

    /// <summary>
    /// Whether messages stay in this process. The default, and what the tests run on: no broker, no
    /// tables, and the API is its own worker.
    /// </summary>
    public static bool InMemory(IConfiguration configuration) =>
        Transport(configuration) == MessageTransport.InMemory;

    /// <summary>
    /// The database queues and the command mailbox are kept in. Not the claims database: a queue is
    /// written to every few seconds whether or not there is work, and every write to the claims
    /// database tells every client its cached answers may be stale.
    /// </summary>
    public static string Connection(IConfiguration configuration) =>
        configuration.GetConnectionString(ConnectionName) ??
        throw new InvalidOperationException(
            $"Messaging:Transport is not InMemory, so ConnectionStrings:{ConnectionName} has to name the database messages are kept in.");

    // begin-snippet: brindleMessaging
    public static IHostApplicationBuilder AddBrindleMessaging(this IHostApplicationBuilder builder, MessagingRole role)
    {
        var configuration = builder.Configuration;
        var inMemory = InMemory(configuration);

        // In one process the API does the worker's job as well.
        var sends = role == MessagingRole.Api;
        var handles = role == MessagingRole.Worker || inMemory;

        builder.Services.AddDeskClock();
        builder.Services.Configure<WorkOptions>(configuration.GetSection("Brindle:Work"));

        // Outside Development, Wolverine expects the code it runs each handler with to have been
        // written out at build time, and will not start without it. Dynamic compiles it on first
        // use instead, as in Development. (Auto would too, and would also write that code into
        // the project's folder, to be compiled into the next build and go stale there.)
        builder.Services.CritterStackDefaults(_ => _.Production.GeneratedCodeMode = JasperFx.CodeGeneration.TypeLoadMode.Dynamic);

        builder.UseWolverine(
            _ =>
            {
                // Named, not found: a host handles exactly what is listed here.
                _.Discovery.DisableConventionalDiscovery();

                // A handler is handed the claims context, which the container builds through a
                // factory Wolverine cannot write out as code. Allowed, since refusing is the default.
                _.ServiceLocationPolicy = JasperFx.CodeGeneration.Model.ServiceLocationPolicy.AlwaysAllowed;

                // begin-snippet: brindleMessageAlias
                // A message on a queue is known by its class's name, and this class had another
                // when the release before put its messages there. Still read under that one.
                _.RegisterMessageType(typeof(MoveCaseload), "Brindle.Model.ReassignClaims");
                // end-snippet

                if (sends)
                {
                    // Hears how each command ended, and finishes it for whoever sent it.
                    _.AddScryCommandCompletions();
                }

                if (DelayedCommands.Offered(configuration, builder.Environment))
                {
                    // Work as slow as its sender asked for, to watch what the app does meanwhile.
                    _.DelayCommands();
                }

                if (handles)
                {
                    _.Discovery.IncludeType(typeof(IssuePaymentHandler));
                    _.Discovery.IncludeType(typeof(ScreenClaimHandler));
                    _.Discovery.IncludeType(typeof(ReassignClaimsHandler));

                    // Reports each command's end once its handler returns, and its failure once
                    // its retries have run out.
                    _.UseScryCommands();
                    _.Policies.OnAnyException()
                        .RetryWithCooldown(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1))
                        .Then.MoveToErrorQueue()
                        .AndScryFailure();
                }

                if (inMemory)
                {
                    _.PublishMessage<IssuePayment>().ToLocalQueue(WorkQueue);
                    _.PublishMessage<ScreenClaim>().ToLocalQueue(WorkQueue);
                    _.PublishMessage<MoveCaseload>().ToLocalQueue(WorkQueue);
                    return;
                }

                if (Transport(configuration) == MessageTransport.AzureServiceBus)
                {
                    ServiceBus(_, configuration, sends, handles);
                    return;
                }

                // Queues that are tables. Nothing to install, and what is waiting survives any
                // process stopping.
                _.UseSqlServerPersistenceAndTransport(Connection(configuration), MessageStore.WolverineSchema);

                if (sends)
                {
                    _.PublishMessage<IssuePayment>().ToSqlServerQueue(WorkQueue);
                    _.PublishMessage<ScreenClaim>().ToSqlServerQueue(WorkQueue);
                    _.PublishMessage<MoveCaseload>().ToSqlServerQueue(WorkQueue);

                    // Any node may take a report: the mailbox is in a database they share, so
                    // whichever does can finish a command another node accepted.
                    _.ListenToSqlServerQueue(DoneQueue);
                }

                if (handles)
                {
                    _.ListenToSqlServerQueue(WorkQueue);
                    _.PublishMessage<WolverineCommandCompleted>().ToSqlServerQueue(DoneQueue);
                }
            });

        return builder;
    }
    // end-snippet

    // begin-snippet: brindleServiceBus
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
    // end-snippet
}
