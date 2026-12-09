namespace Sample.WebClient;

/// <summary>
/// Who the visitor is to Sample.WebServer's demo sign-in, which is what its command mailbox is kept
/// under. <b>A demonstration, and not a pattern to copy</b>: the server takes the name it is given,
/// with no password.
/// </summary>
/// <remarks>
/// The name lives in a cookie the server sets, so every tab of this browser shares it and every request
/// carries it, the mailbox's connection included. Changing it reloads the page: the client then starts
/// again as the new caller, with nothing of the last one's pending work.
/// </remarks>
public sealed class DemoSignIn(IHttpClientFactory clients, NavigationManager navigation)
{
    Task<string?>? name;

    /// <summary>The visitor's name, or null for nobody. Asked once, and the same answer after.</summary>
    public Task<string?> Name =>
        name ??= Read();

    async Task<string?> Read()
    {
        var user = await clients.CreateClient("api").GetFromJsonAsync<DemoUser>("/api/demo-user");
        return user?.Name;
    }

    /// <summary>
    /// Becomes <paramref name="who"/>, or nobody where it is null, and reloads the page as them. Returns
    /// why not where the server refused the name, and reloads nothing.
    /// </summary>
    public async Task<string?> Become(string? who)
    {
        using var response = await clients.CreateClient("api").PostAsJsonAsync("/api/demo-user", new DemoUser(who));
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            return await response.Content.ReadFromJsonAsync<string>();
        }

        response.EnsureSuccessStatusCode();
        navigation.NavigateTo(navigation.Uri, forceLoad: true);
        return null;
    }
}

/// <summary>Who the visitor is, as the server says: null for nobody.</summary>
public sealed record DemoUser(string? Name);
