/// <summary>
/// What the two NServiceBus samples configure the same way, none of it to do with Scry: the transport,
/// the serializer, and how a message is recognised. Linked into both so each <c>Program.cs</c> is left
/// holding what it is there to show.
/// </summary>
static class NServiceBusEndpoint
{
    /// <summary>
    /// The learning transport: files in a folder, so the sample needs nothing installed. Both
    /// endpoints have to be pointed at the same folder, which by default is one under the temporary
    /// directory and can be moved with <c>--transport-storage</c>. A <c>RepriceOrder</c> goes to the
    /// worker, whoever sends it. A node sharing its endpoint's name with others names itself with
    /// <c>--instance</c>.
    /// </summary>
    public static EndpointConfiguration Create(string name, string[] args)
    {
        var configuration = new EndpointConfiguration(name);
        configuration.UseSerialization<SystemJsonSerializer>();
        var routing = configuration.UseTransport(
            new LearningTransport
            {
                StorageDirectory = Storage(args)
            });
        routing.RouteToEndpoint(typeof(RepriceOrder), "Sample.Worker");
        configuration.SendFailedMessagesTo("Sample.Error");
        configuration.EnableInstallers();

        // By convention rather than by marker interface, so the message lives in the model assembly
        // without that assembly referencing NServiceBus.
        configuration.Conventions().DefiningCommandsAs(_ => _ == typeof(RepriceOrder));

        // Nodes sharing an endpoint's name share its queue, so a reply left there could reach any of
        // them. A queue of the node's own, beside the shared one, is where the replies to the commands
        // it sends come back to.
        var instance = Array.IndexOf(args, "--instance");
        if (instance >= 0 &&
            instance + 1 < args.Length)
        {
            configuration.MakeInstanceUniquelyAddressable(args[instance + 1]);
        }

        return configuration;
    }

    static string Storage(string[] args)
    {
        var index = Array.IndexOf(args, "--transport-storage");
        if (index >= 0 &&
            index + 1 < args.Length)
        {
            return args[index + 1];
        }

        return Path.Combine(Path.GetTempPath(), "scry-sample-learning-transport");
    }
}
