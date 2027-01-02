namespace Brindle.Server;

/// <summary>
/// The tables messages are kept in: Wolverine's queues and its own bookkeeping, and the mailbox a
/// command's outcome waits in for whoever sent it. With them, what each release's clients have sent.
/// Made by the migrator before any host starts, so that no host needs the right to create a table and
/// no two race to.
/// </summary>
public static class MessageStore
{
    /// <summary>The schema Wolverine's tables are in.</summary>
    public const string WolverineSchema = "wolverine";

    // begin-snippet: brindleMessageStore
    public static async Task EnsureCreated(string connection, Cancel cancel = default)
    {
        // The mailbox is one table, and its store knows how to make it.
        var mailbox = new ScrySqlServerCommandStore(
            new()
            {
                ConnectionString = connection
            });
        await mailbox.EnsureCreatedAsync(cancel);

        // And so does the one that keeps what clients send.
        await ClientReleases.EnsureCreated(connection, cancel);

        // Wolverine makes its own as it starts. So it is started, with both queues named and
        // nothing listening, and stopped again.
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        // Making tables is this method's whole job, so it is asked for whatever the environment:
        // outside Development, Wolverine's own default is to make none.
        builder.Services.CritterStackDefaults(
            _ =>
            {
                _.Production.ResourceAutoCreate = AutoCreate.CreateOrUpdate;
                _.Production.GeneratedCodeMode = JasperFx.CodeGeneration.TypeLoadMode.Dynamic;
            });
        builder.UseWolverine(
            _ =>
            {
                _.Discovery.DisableConventionalDiscovery();
                _.Durability.Mode = DurabilityMode.Solo;
                _.UseSqlServerPersistenceAndTransport(connection, WolverineSchema);
                _.PublishMessage<IssuePayment>().ToSqlServerQueue(BrindleMessaging.WorkQueue);
                _.PublishMessage<WolverineCommandCompleted>().ToSqlServerQueue(BrindleMessaging.DoneQueue);
            });

        using var host = builder.Build();
        await host.StartAsync(cancel);
        await host.StopAsync(cancel);
    }
    // end-snippet
}
