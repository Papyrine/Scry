/// <summary>
/// A Scry server that hears, over NServiceBus, what other processes wrote. The write this sample
/// exists to show is not made here at all: a client sends the <c>RepriceOrder</c> command, the server
/// sends it on to a worker in another process, the worker handles it and saves — and replies, which
/// finishes the command here, and publishes what it saved, which re-asks the live queries held here.
/// </summary>
public static class NServiceBusServerHost
{
    public static async Task<WebApplication> Build(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var database = await BackplaneHost.Database(args, "Sample.NServiceBusServer", "Sample.NServiceBusWorker");
        var services = builder.Services;
        BackplaneHost.AddData(services, database);

        // begin-snippet: sampleNServiceBusBackplane
        services.AddScry<SampleContext>(
            _ =>
            {
                // The setup the backplane samples share: what the model needs, live queries and
                // commands on with an in-process handler for each, and the poll off, so a change
                // from another process can only have come over NServiceBus. A real deployment leaves
                // the poll on, to cover a message that never arrives.
                BackplaneHost.Configure(_);

                // Hears the ScryChanged events other endpoints publish, and publishes this node's own
                // saves as one. The endpoint below is what it hears them through.
                _.UseNServiceBusBackplane();

                // begin-snippet: sampleNServiceBusCommands
                // RepriceOrder goes to the worker: a command the bus claims is never handled in
                // process, even where a handler for it is registered. The endpoint's routing says
                // where it goes, and the worker's reply to this endpoint is what finishes it.
                _.UseNServiceBusCommands(_ => _.For<RepriceOrder>());
                // end-snippet

                // begin-snippet: sampleCommandMailbox
                // What became of each command the bus carries, kept per caller in the database both
                // nodes share: so the worker's reply may land on either node, a node may restart with
                // a command still out, and the caller is told how it ended wherever they next connect.
                _.UseSqlServerCommandMailbox(database);

                // A mailbox is addressed to a caller, so the caller needs a name. The sample reads one
                // from a header, which is a demonstration and nothing to copy: leave Caller alone and
                // it is the authenticated user's.
                _.Caller = DemoCaller.Name;
                // end-snippet
            });

        // An endpoint of its own for each node. NServiceBus hands an event to one instance of each
        // endpoint, so nodes sharing a name would share the changes out between them rather than
        // each hearing all of them — and a worker's reply comes back to the node that sent the
        // command. A full endpoint rather than a send-only one, which could send commands and would
        // hear nothing back.
        var endpoint = NServiceBusEndpoint.Create($"Sample.Web.{Port(args)}", args);
        services.AddNServiceBusEndpoint(endpoint);
        // end-snippet

        var app = builder.Build();
        BackplaneHost.Map(app);
        return app;
    }

    // The port the node was asked to listen on, which is what tells two nodes on one machine apart.
    static int Port(string[] args)
    {
        var index = Array.IndexOf(args, "--urls");
        if (index >= 0 &&
            index + 1 < args.Length &&
            Uri.TryCreate(args[index + 1].Split(';')[0], UriKind.Absolute, out var url))
        {
            return url.Port;
        }

        return 5101;
    }
}
