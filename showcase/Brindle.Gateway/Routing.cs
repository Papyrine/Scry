using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.LoadBalancing;

namespace Brindle.Gateway;

/// <summary>What the gateway forwards, and to where.</summary>
/// <remarks>
/// Written in code rather than in appsettings because the only thing that varies between a
/// developer's machine, the tests and Azure is the list of addresses, and that comes from one setting:
/// <c>Gateway:Api</c>, the API nodes' addresses separated by semicolons. <c>Gateway:HealthSeconds</c>
/// sets how often each is asked whether it is ready, five where nothing says.
/// </remarks>
public static class Routing
{
    const string api = "api";

    /// <summary>The path everything forwarded to a node starts with.</summary>
    public const string ApiPrefix = "/api";

    public static IReadOnlyList<RouteConfig> Routes { get; } =
    [
        new()
        {
            RouteId = api,
            ClusterId = api,
            Match = new()
            {
                Path = ApiPrefix + "/{**rest}"
            }
        }
    ];

    public static IReadOnlyList<ClusterConfig> Clusters(IConfiguration configuration)
    {
        var addresses = (configuration["Gateway:Api"] ?? "http://localhost:5410")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var interval = TimeSpan.FromSeconds(configuration.GetValue("Gateway:HealthSeconds", 5d));

        var destinations = new Dictionary<string, DestinationConfig>();
        for (var index = 0; index < addresses.Length; index++)
        {
            destinations[$"node-{index + 1}"] = new()
            {
                Address = addresses[index]
            };
        }

        // begin-snippet: brindleGatewayCluster
        return
        [
            new()
            {
                ClusterId = api,
                Destinations = destinations,

                // In turn, and not by load: the API is stateless, and taking turns is what shows it. A
                // request answered by the second node proves nothing was left behind on the first.
                LoadBalancingPolicy = LoadBalancingPolicies.RoundRobin,

                // A node that stops answering /health/ready is left out until it answers again, so a
                // node restarting costs the requests in flight on it and no others.
                HealthCheck = new()
                {
                    Active = new()
                    {
                        Enabled = true,
                        Interval = interval,
                        Timeout = TimeSpan.FromSeconds(3),
                        Policy = "ConsecutiveFailures",
                        Path = "/health/ready"
                    }
                }
            }
        ];
        // end-snippet
    }
}
