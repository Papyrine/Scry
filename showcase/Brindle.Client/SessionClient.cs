using System.Net;
using System.Net.Http.Json;

namespace Brindle.Client;

/// <summary>Who this client is signed in as, as the server describes them.</summary>
/// <param name="Id">Their own row's key, for a command that names them: taking a claim, say.</param>
/// <param name="RegionId">The region they work, where they work one.</param>
public sealed record Session(string Login, string Name, string Kind, string? Role, string? Region, decimal AuthorityLimit, int Id = 0, int? RegionId = null)
{
    public bool IsStaff => Kind == "Staff";

    /// <summary>What to put under the name: a role and region for staff, the kind of caller for anyone else.</summary>
    public string Title =>
        (Role, Region) switch
        {
            ("Adjuster", { } region) => $"Claims adjuster, {region}",
            ("OpsAdmin", _) => "Operations",
            ({ } role, _) => Spaced(role),
            _ => Kind
        };

    // FraudAnalyst, as a person would write it.
    static string Spaced(string name) =>
        string.Concat(name.Select((ch, index) => index > 0 && char.IsUpper(ch) ? $" {char.ToLowerInvariant(ch)}" : ch.ToString()));
}

/// <summary>Someone the sign-in page offers.</summary>
public sealed record Persona(string Login, string Kind, string Name, string Title, string Blurb);

/// <summary>
/// The calls that are not queries: who can sign in, signing in, signing out. Plain HTTP against the
/// same origin as the query endpoint, so the cookie a sign-in sets is the one every query then carries.
/// </summary>
public sealed class SessionClient(HttpClient http)
{
    public async Task<IReadOnlyList<Persona>> Personas(Cancel cancel = default) =>
        await http.GetFromJsonAsync<List<Persona>>("api/personas", cancel) ?? [];

    /// <summary>The current sign-in, or null where there is none.</summary>
    public async Task<Session?> Current(Cancel cancel = default)
    {
        using var response = await http.GetAsync("api/session", cancel);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Session>(cancel);
    }

    public async Task<Session> SignIn(string login, Cancel cancel = default)
    {
        using var response = await http.PostAsJsonAsync("api/session", new {login}, cancel);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Session>(cancel))!;
    }

    public async Task SignOut(Cancel cancel = default)
    {
        using var response = await http.DeleteAsync("api/session", cancel);
        response.EnsureSuccessStatusCode();
    }
}
