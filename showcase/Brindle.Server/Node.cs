namespace Brindle.Server;

/// <summary>
/// Which node answered. Every response says, in a header, so that anything looking at a deployment
/// of several nodes (a test, the Lens, someone with a browser's network tab) can tell them apart.
/// </summary>
public static class Node
{
    /// <summary>The response header carrying the node's name.</summary>
    public const string Header = "Brindle-Node";

    /// <summary>
    /// The node's name: <c>Brindle:Node</c> where a host is given one, and otherwise the machine's,
    /// which on a container platform is the replica's.
    /// </summary>
    public static string Name(IConfiguration configuration) =>
        configuration["Brindle:Node"] is {Length: > 0} name ? name : Environment.MachineName;

    public static IApplicationBuilder UseNodeName(this WebApplication app)
    {
        var name = Name(app.Configuration);
        return app.Use(
            (context, next) =>
            {
                context.Response.Headers[Header] = name;
                return next(context);
            });
    }
}
