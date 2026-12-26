using Brindle.Server;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Wolverine;
using Wolverine.Runtime;

/// <summary>
/// The deployment in Azure carries its messages on Service Bus, which nothing on a developer's
/// machine or on CI can reach. What can be held here is what each host would do with it: which
/// queues it reads and which it writes to, worked out from its configuration and never started.
/// </summary>
public class ServiceBusTests
{
    // begin-snippet: brindleServiceBusTest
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
    // end-snippet

    [Test]
    public async Task ATransportNobodyHasHeardOfIsRefusedByName()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Messaging:Transport"] = "Pigeon"
                })
            .Build();

        await Assert.That(() => BrindleMessaging.Transport(configuration)).Throws<ArgumentException>();
    }
}
