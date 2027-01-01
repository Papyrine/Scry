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
/// same origin as the query endpoint, so the cookies a sign-in sets are what every query then carries.
/// </summary>
public sealed class SessionClient(HttpClient http)
{
    /// <summary>
    /// Whether every visitor shares one set of data, which a desk anyone can reach says beside its
    /// list of who can sign in. False until <see cref="Personas"/> has been asked.
    /// </summary>
    public bool Shared { get; private set; }

    /// <summary>
    /// How long a freeze of the desk lasts, which a desk where one ends by itself says in the same
    /// place. Null where a freeze lasts until somebody ends it, and until <see cref="Personas"/> has
    /// been asked.
    /// </summary>
    public TimeSpan? FreezeLasts { get; private set; }

    /// <summary>
    /// Whether the server holds a command that asks to be held, which it says in the same place.
    /// See <see cref="CommandDelay"/>.
    /// </summary>
    public bool Delays { get; private set; }

    public async Task<IReadOnlyList<Persona>> Personas(Cancel cancel = default)
    {
        using var response = await http.GetAsync("api/personas", cancel);
        response.EnsureSuccessStatusCode();
        Shared = response.Headers.Contains("Brindle-Shared");
        FreezeLasts = response.Headers.TryGetValues("Brindle-Freeze-Lasts", out var lasts) &&
                      int.TryParse(lasts.First(), out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;
        Delays = response.Headers.Contains(CommandDelay.Header);
        return await response.Content.ReadFromJsonAsync<List<Persona>>(cancel) ?? [];
    }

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

    /// <summary>Signs in, as who this client is from here on.</summary>
    public async Task<Session> SignIn(string login, Cancel cancel = default)
    {
        using var response = await http.PostAsJsonAsync("api/session", new {login}, cancel);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Session>(cancel))!;
    }

    /// <summary>
    /// Signs in for the tab that asks and no other, or answers null where nobody signs in with that
    /// name. Whoever the browser was before is who it still is.
    /// </summary>
    public async Task<Session?> SignInToTab(string login, Cancel cancel = default)
    {
        using var response = await http.PostAsJsonAsync("api/session", new {login, tab = true}, cancel);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Session>(cancel);
    }

    public async Task SignOut(Cancel cancel = default)
    {
        using var response = await http.DeleteAsync("api/session", cancel);
        response.EnsureSuccessStatusCode();
    }
}
