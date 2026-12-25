using Brindle.Web.Lens;
using Brindle.Web.Shared;

/// <summary>
/// What a page of the staff app needs around it to render in bUnit: the services its
/// <c>Program.cs</c> registers, pointed at the in-process API and signed in as someone.
/// </summary>
static class PageHost
{
    /// <param name="lens">Whether the browser remembers the Lens as on.</param>
    /// <param name="app">The server to sign in to, for a test that has one of its own. The shared one otherwise.</param>
    public static async Task<BunitContext> SignedIn(string login, bool lens = false, BrindleApp? app = null)
    {
        app ??= await SharedApp.Instance;
        var desk = await app.As(login);

        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop
            .Setup<string?>("localStorage.getItem", "brindle.lens")
            .SetResult(lens ? "1" : null);

        var services = context.Services;
        services.AddSingleton(desk.Scry);
        services.AddSingleton(desk.Traffic);
        services.AddSingleton<ScryQuery>();
        services.AddSingleton<ReferenceData>();
        services.AddSingleton(new SessionClient(desk.Http));
        services.AddSingleton<SessionState>();
        services.AddSingleton<BoardState>();
        services.AddSingleton<LensState>();

        // The moment the seed was written at, so that every promise reads as it did then.
        services.AddSingleton<TimeProvider>(new FixedClock(Seed.ReferenceTime));

        await context.Services.GetRequiredService<SessionState>().Load();
        await context.Services.GetRequiredService<LensState>().Load();

        // What the page sends from here on is the page's own, and a test can count it.
        desk.Traffic.Clear();
        return context;
    }
}
