using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.Extensions.Options;

namespace Brindle.Server;

/// <summary>An agent a key was issued to, and the person it asks as.</summary>
public sealed class AgentGrant
{
    /// <summary>What the record calls it: the name beside the caller on everything it is sent.</summary>
    public string Name { get; set; } = "";

    /// <summary>The key it presents, as <c>Authorization: Bearer</c>.</summary>
    public string Key { get; set; } = "";

    /// <summary>The login it asks as. It is shown what that person is shown, and nothing more.</summary>
    public string As { get; set; } = "";
}

/// <summary>
/// Signs an agent in by the key it was issued. <b>A demonstration</b>, as the persona picker is: the
/// keys are settings (<c>Brindle:Agents:0:Name</c>, <c>:Key</c>, <c>:As</c>). What follows the sign-in
/// is as a real application has it. An agent is a caller, the person it works for, with a second name
/// beside theirs, and every policy and mask reads the person.
/// </summary>
/// <remarks>
/// A production host takes a token from its identity provider here, and reads the agent from the
/// token's client claim. See docs/agents-and-explorer.md.
/// </remarks>
// begin-snippet: brindleAgentKeys
sealed class AgentKeys(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration,
    ClaimsContext data) :
    AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "AgentKey";

    public const string Section = "Brindle:Agents";

    const string prefix = "Bearer ";

    public static bool Carried(HttpRequest request) =>
        request.Headers.Authorization.ToString().StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Carried(Request))
        {
            return AuthenticateResult.NoResult();
        }

        var presented = Digest(Request.Headers.Authorization.ToString()[prefix.Length..].Trim());
        var grants = configuration.GetSection(Section).Get<List<AgentGrant>>() ?? [];

        // Compared as digests and in constant time, so that how long a refusal takes says nothing
        // about how much of a key was right.
        var grant = grants.FirstOrDefault(_ => _.Key.Length > 0 && CryptographicOperations.FixedTimeEquals(Digest(_.Key), presented));
        if (grant is null)
        {
            return AuthenticateResult.Fail("That key was issued to nobody.");
        }

        // The person is read as a sign-in reads them, on every request: an agent whose person has
        // left, or changed desks, is answered as they now are.
        var caller = await SessionEndpoints.Find(data, grant.As, Context.RequestAborted);
        if (caller is null)
        {
            return AuthenticateResult.Fail("The person that key asks as cannot sign in.");
        }

        return AuthenticateResult.Success(new(CallerClaims.Write(caller, SchemeName, grant.Name), SchemeName));
    }

    static byte[] Digest(string key) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
// end-snippet
