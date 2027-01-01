/// <summary>
/// What a page of the staff app needs around it to render in bUnit: the services its
/// <c>Program.cs</c> registers, pointed at the in-process API and signed in as someone.
/// </summary>
static class PageHost
{
    /// <summary>
    /// Whether a button is off. It is said and not enforced by the browser, so that the keyboard can
    /// still reach the button and what it says of why.
    /// </summary>
    public static bool Off(AngleSharp.Dom.IElement button) =>
        button.GetAttribute("aria-disabled") == "true";

    /// <param name="lens">Whether the browser remembers the Lens as on.</param>
    /// <param name="app">The server to sign in to, for a test that has one of its own. The shared one otherwise.</param>
    public static async Task<BunitContext> SignedIn(string login, bool lens = false, BrindleApp? app = null)
    {
        app ??= await SharedApp.Instance;

        // The moment the seed was written at, so that every promise reads as it did then.
        var clock = new FixedClock(Seed.ReferenceTime);

        // As the app has it: the Lens's tap over the client, noting what goes past.
        var log = new LensLog();
        var delay = new CommandDelay();
        var desk = await app.As(
            login,
            above: new CommandDelayHandler(delay)
            {
                InnerHandler = new LensTap(log, clock)
            });

        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.JSInterop
            .Setup<string?>("localStorage.getItem", "brindle.lens")
            .SetResult(lens ? "1" : null);

        // Held queries as held responses: there is no socket to open to a server in this process.
        context.JSInterop
            .Setup<string?>("localStorage.getItem", "brindle.live")
            .SetResult("events");

        var services = context.Services;
        services.AddSingleton(desk.Scry);
        services.AddSingleton(desk.Scry.PendingWork);
        services.AddSingleton(desk.Traffic);
        services.AddSingleton<ScryQuery>();
        services.AddSingleton<ReferenceData>();
        services.AddSingleton(new SessionClient(desk.Http));
        services.AddSingleton<TabCaller>();
        services.AddSingleton<SessionState>();
        services.AddSingleton<BoardState>();
        services.AddSingleton(delay);
        services.AddSingleton<LensState>();
        services.AddScrySidecar(_ => _.ExplorerRoute = null);
        services.AddSingleton<Brindle.Web.Live.LiveDesk>();
        services.AddSingleton(log);
        services.AddSingleton(new LensClient(desk.Http));
        services.AddSingleton<TimeProvider>(clock);

        await context.Services.GetRequiredService<SessionState>().Load();
        await context.Services.GetRequiredService<LensState>().Load();

        // What the page sends from here on is the page's own, and a test can count it.
        desk.Traffic.Clear();
        return context;
    }
}
