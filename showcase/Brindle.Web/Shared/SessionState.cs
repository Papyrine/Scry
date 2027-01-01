using Microsoft.AspNetCore.Components.Routing;

namespace Brindle.Web.Shared;

/// <summary>Who this tab is signed in as, for the lifetime of the page. Changing it reloads the page.</summary>
/// <remarks>
/// <para>
/// A reload on purpose. Everything the app holds was answered for the caller it was asked as: rows a
/// policy let through, values a mask showed, a cache. Starting again is the one way to be sure none of
/// it outlives the sign-in it belonged to.
/// </para>
/// <para>
/// The address says who: <c>?as=priya</c>. So two tabs are two people, a reload is the same person,
/// and choosing somebody is following a link, which a browser will open in a tab of its own if asked.
/// </para>
/// </remarks>
public sealed class SessionState(
    SessionClient client,
    ScryClient scry,
    ReferenceData reference,
    NavigationManager navigation,
    TabCaller tab)
{
    bool leaving;

    /// <summary>The caller, or null where nobody is signed in. Meaningless until <see cref="Loaded"/>.</summary>
    public Session? Current { get; private set; }

    public IReadOnlyList<Persona> Personas { get; private set; } = [];

    public bool Loaded { get; private set; }

    /// <summary>Whether this is a desk anyone can reach, where every visitor reads what the last one wrote.</summary>
    public bool Shared => client.Shared;

    /// <summary>How long a freeze of the desk lasts, or null where it lasts until somebody ends it.</summary>
    public TimeSpan? FreezeLasts => client.FreezeLasts;

    /// <summary>Whether the server will hold this tab's commands where the Lens asks it to.</summary>
    public bool Delays => client.Delays;

    public async Task Load()
    {
        if (Loaded)
        {
            return;
        }

        Current = await Open();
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

        // Before anything is drawn, so that no page is asked for twice.
        Name(navigation.Uri);
        navigation.LocationChanged += Moved;
        Loaded = true;
    }

    // begin-snippet: brindleTabLoads
    async Task<Session?> Open()
    {
        // Whoever the address names, and where it names nobody, whoever last signed in here.
        tab.Login = Named(navigation.Uri);
        var current = await client.Current();
        if (current is null &&
            tab.Login is { } named)
        {
            // A link that names somebody signs them in, to this tab and no other.
            current = await client.SignInToTab(named);
        }

        // From here on the tab is theirs, whoever signs in to another.
        tab.Login = current?.Login;
        return current;
    }
    // end-snippet

    /// <summary>
    /// A link to a page of this app, naming whose tab it is on: opened in another tab, it is still
    /// theirs.
    /// </summary>
    public string Link(string path = "") =>
        tab.Address(path);

    /// <summary>The page on screen, as somebody else reads it. Following it is how a person is chosen.</summary>
    public string As(string login) =>
        navigation.GetUriWithQueryParameter(TabCaller.Parameter, login);

    void Moved(object? sender, LocationChangedEventArgs args)
    {
        var named = Named(args.Location);
        if (named is null)
        {
            Name(args.Location);
            return;
        }

        if (named != Current?.Login)
        {
            _ = Become(named);
        }
    }

    // Puts whose tab this is in the address, where it does not say. In place of the entry it was,
    // so that going back does not stop here on the way.
    void Name(string address)
    {
        if (Named(address) != tab.Login)
        {
            navigation.NavigateTo(navigation.GetUriWithQueryParameter(TabCaller.Parameter, tab.Login), replace: true);
        }
    }

    // Somebody was chosen on this page, or gone back to. They are who the browser is from now on,
    // and not only this tab, which is what tells choosing somebody from following a link.
    async Task Become(string login)
    {
        if (leaving)
        {
            return;
        }

        leaving = true;
        try
        {
            await client.SignIn(login);
        }
        catch (HttpRequestException)
        {
            // Nobody signs in with that name, or nothing answered. The page that opens finds out
            // which, and says so.
        }

        navigation.NavigateTo(navigation.Uri, forceLoad: true);
    }

    public async Task SignOut()
    {
        await client.SignOut();
        navigation.NavigateTo("", forceLoad: true);
    }

    static string? Named(string address)
    {
        const string name = $"{TabCaller.Parameter}=";
        foreach (var part in new Uri(address).Query.TrimStart('?').Split('&'))
        {
            if (part.StartsWith(name, StringComparison.Ordinal) &&
                part.Length > name.Length)
            {
                return Uri.UnescapeDataString(part[name.Length..]);
            }
        }

        return null;
    }
}
