namespace Brindle.Server;

/// <summary>
/// The list of queries a host answers and no other, for a deployment whose only callers are Brindle's
/// own clients. Off unless a setting names the list.
/// </summary>
public static class TrustedList
{
    /// <summary>
    /// Names the list: <c>showcase/contracts/trusted.json</c>, which the contract tests keep. With no
    /// value, whatever the model and the policies allow is answered, as it always was.
    /// </summary>
    public const string Setting = "Brindle:TrustedQueries";

    // begin-snippet: brindleTrustedList
    public static void UseTrustedList(this ScryOptions options, IConfiguration configuration)
    {
        if (configuration[Setting] is not {Length: > 0} path)
        {
            return;
        }

        options.UseTrustedQueries(_ => _.Load(path));

        // An agent writes queries of its own and none of them is on a list made from Brindle's clients,
        // so a host that answers only what is listed has nothing to offer one.
        options.Mcp = ScryMcpAccess.Off;
    }
    // end-snippet
}
