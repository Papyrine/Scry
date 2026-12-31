namespace Brindle.Web.Shared;

/// <summary>Who is signed in, for the lifetime of the page. Changing it reloads the page.</summary>
/// <remarks>
/// A reload on purpose. Everything the app holds was answered for the caller it was asked as: rows a
/// policy let through, values a mask showed, a cache. Starting again is the one way to be sure none of
/// it outlives the sign-in it belonged to.
/// </remarks>
public sealed class SessionState(SessionClient client, ScryClient scry, ReferenceData reference, NavigationManager navigation)
{
    /// <summary>The caller, or null where nobody is signed in. Meaningless until <see cref="Loaded"/>.</summary>
    public Session? Current { get; private set; }

    public IReadOnlyList<Persona> Personas { get; private set; } = [];

    public bool Loaded { get; private set; }

    /// <summary>Whether this is a desk anyone can reach, where every visitor reads what the last one wrote.</summary>
    public bool Shared => client.Shared;

    public async Task Load()
    {
        if (Loaded)
        {
            return;
        }

        Current = await client.Current();
        var personas = client.Personas();

        // What this caller may do, asked once and with the sign-in it belongs to. A page reads it
        // as a property from here on and never waits on it.
        if (Current is not null)
        {
            await scry.Ready;
        }

        // The lists the desk's pages draw on, asked for with the sign-in too. In a browser that has
        // been here before, the answer is a 304: the request is made and no rows are sent.
        if (Current is {IsStaff: true})
        {
            await reference.Regions();
        }

        Personas = await personas;
        Loaded = true;
    }

    public async Task SignIn(string login)
    {
        await client.SignIn(login);

        // The same address again, so that a link followed while signed out lands where it pointed.
        navigation.NavigateTo(navigation.Uri, forceLoad: true);
    }

    public async Task SignOut()
    {
        await client.SignOut();
        navigation.NavigateTo("", forceLoad: true);
    }
}
