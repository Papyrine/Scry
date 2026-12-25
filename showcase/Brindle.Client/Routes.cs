namespace Brindle.Client;

/// <summary>Where a client finds the API, relative to the origin it was served from.</summary>
public static class Routes
{
    /// <summary>Scry's endpoints. The server maps them at the same address, and a test holds the two together.</summary>
    public const string Query = "/api/query";

    /// <summary>The SignalR hub that answers the same queries over one web socket.</summary>
    public const string Hub = "/api/query-hub";

    /// <summary>Where an agent connects, over MCP, with the key it was issued.</summary>
    public const string Mcp = "/api/mcp";

    /// <summary>The query explorer, on a server that offers one, for staff.</summary>
    public const string Explorer = "/api/explorer";

    /// <summary>The record of what was sent, read back. The audit host's, and the privacy officer's.</summary>
    public const string Audit = "/audit";

    /// <summary>The customer portal, where the gateway serves one.</summary>
    public const string Portal = "/portal";

    /// <summary>Where a server that explains itself says what SQL a query would run. Not mapped on one that does not.</summary>
    public const string Explain = "/api/lens/explain";
}
