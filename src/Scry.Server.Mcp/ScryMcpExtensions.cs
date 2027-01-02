namespace Scry;

/// <summary>Wiring for serving Scry to AI agents over MCP.</summary>
public static class ScryMcpExtensions
{
    /// <summary>
    /// Registers the MCP server <c>MapScryMcp</c> maps, serving the tools
    /// <see cref="ScryOptions.Mcp"/> allows. Needs <c>AddScry</c>.
    /// </summary>
    /// <remarks>
    /// The server is stateless: each tool call is an HTTP request of its own, answered in that request's
    /// scope, so a row policy reads the caller exactly as it does for <c>MapScry</c>.
    /// </remarks>
    public static IServiceCollection AddScryMcp(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IConfigureOptions<McpServerOptions>, ConfigureScryMcp>();
        services
            .AddMcpServer()
            .WithHttpTransport(_ => _.Stateless = true);
        return services;
    }

    /// <summary>
    /// Maps the MCP endpoint at <paramref name="pattern"/>, where <see cref="ScryOptions.Mcp"/> is not
    /// <see cref="ScryMcpAccess.Off"/>. Off, it maps nothing: a server serves agents because it said it
    /// would.
    /// </summary>
    /// <remarks>
    /// Runs the same startup checks <c>MapScry</c> does. Authorization goes on what this returns, and
    /// applies to every tool; a row policy then narrows what that caller sees, as it does over HTTP.
    /// </remarks>
    public static IEndpointConventionBuilder MapScryMcp(this IEndpointRouteBuilder endpoints, [Syntax("Route")] string pattern)
    {
        var services = endpoints.ServiceProvider;
        var options = services.GetRequiredService<ScryOptions>();
        services
            .GetRequiredService<ScryProcessor>()
            .EnsureReady(services);
        if (options.Mcp == ScryMcpAccess.Off)
        {
            return new NoEndpoints();
        }

        EnsureCommandsServed(options);
        EnsureQueriesAnswered(options);
        return endpoints.MapMcp(pattern);
    }

    // An agent writes its own queries, and a server holding to a list of its clients' answers none of
    // them. Nothing says yet which callers may ask what is on no list.
    static void EnsureQueriesAnswered(ScryOptions options)
    {
        if (options.TrustedQueries is not {ReportOnly: false})
        {
            return;
        }

        throw new InvalidOperationException(
            $"ScryOptions.{nameof(ScryOptions.Mcp)} is {options.Mcp}, but this server answers only the queries {nameof(ScryOptions.UseTrustedQueries)} lists, and an agent's are its own: every one would be refused. Serve agents from a host that keeps no list, or set {nameof(ScryTrustedQueryOptions)}.{nameof(ScryTrustedQueryOptions.ReportOnly)}.");
    }

    // An agent told it may write, by a server that would refuse every write, is a host misconfigured.
    static void EnsureCommandsServed(ScryOptions options)
    {
        if (options.Mcp != ScryMcpAccess.ReadWrite ||
            options.MaxPendingCommands > 0)
        {
            return;
        }

        throw new InvalidOperationException(
            $"ScryOptions.{nameof(ScryOptions.Mcp)} is {nameof(ScryMcpAccess.ReadWrite)}, but this server serves no commands: set ScryOptions.{nameof(ScryOptions.MaxPendingCommands)}, or serve agents {nameof(ScryMcpAccess.Read)}.");
    }

    sealed class ConfigureScryMcp(ScryOptions scry) :
        IConfigureOptions<McpServerOptions>
    {
        public void Configure(McpServerOptions options)
        {
            options.ServerInfo = new()
            {
                Name = "Scry",
                Version = typeof(ScryMcpExtensions).Assembly.GetName().Version?.ToString() ?? "0"
            };
            options.ServerInstructions = ScryMcpGrammar.Instructions(scry.Mcp);
            options.ToolCollection ??= [];
            foreach (var tool in ScryMcpTools.For(scry.Mcp, scry.CommandMailbox is not null))
            {
                options.ToolCollection.Add(tool);
            }
        }
    }
}
