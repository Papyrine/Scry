namespace Brindle.Client;

/// <summary>Where a client finds the API, relative to the origin it was served from.</summary>
public static class Routes
{
    /// <summary>Scry's endpoints. The server maps them at the same address, and a test holds the two together.</summary>
    public const string Query = "/api/query";
}
