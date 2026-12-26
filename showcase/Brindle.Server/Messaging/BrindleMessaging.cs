using Microsoft.Extensions.DependencyInjection.Extensions;
using JasperFx;
using Wolverine;
using Wolverine.ErrorHandling;
using Wolverine.SqlServer;

namespace Brindle.Server;

/// <summary>What a host does with messages: sends commands on and hears how they ended, or handles them.</summary>
public enum MessagingRole
{
    Api,
    Worker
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

    /// <summary>
    /// Whether messages stay in this process. The default, and what the tests run on: no broker, no
    /// tables, and the API is its own worker.
    /// </summary>
    public static bool InMemory(IConfiguration configuration) =>
        string.Equals(configuration["Messaging:Transport"] ?? "InMemory", "InMemory", StringComparison.OrdinalIgnoreCase);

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

                // Queues that are tables. Nothing to install, and what is waiting survives any
                // process stopping.
                _.UseSqlServerPersistenceAndTransport(Connection(configuration), "wolverine");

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
}
