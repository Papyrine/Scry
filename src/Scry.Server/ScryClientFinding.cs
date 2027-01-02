namespace Scry;

/// <summary>One thing <see cref="ScryProcessor.CheckClients"/> found.</summary>
/// <param name="Client">The client version it was found in, by its release, or by its stamp where it has none.</param>
/// <param name="Message">What was found, as the report says it.</param>
public sealed record ScryClientFinding(string Client, string Message)
{
    /// <summary>
    /// For a break, what the server would refuse, as the JSON that was kept of it. The first one found,
    /// where several are refused for one reason. Null for anything else.
    /// </summary>
    [Json]
    public string? Sent { get; init; }
}
