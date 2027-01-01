namespace Brindle.Web.Lens;

/// <summary>
/// Whether the Lens is on: the overlay that says which Scry features are behind what is on screen.
/// Off by default and remembered in the browser. A link can set it: <c>?lens=1</c> turns it on and
/// <c>?lens=0</c> off, exactly as the toggle would, so a link into the app can arrive with it showing.
/// </summary>
public sealed class LensState(IJSRuntime js, NavigationManager navigation, CommandDelay delay)
{
    const string key = "brindle.lens";

    // Kept for the tab and not for the browser: signing in as someone else starts the app again,
    // and a tour is mostly that.
    const string seenKey = "brindle.tour";

    // For the tab too, so that no other is slowed.
    const string delayKey = "brindle.delay";

    readonly HashSet<string> seen = [];

    public bool On { get; private set; }

    /// <summary>
    /// The part of the page being looked into, where there is one, and whether the panel is open on
    /// everything asked so far in its place.
    /// </summary>
    public Inspected? Inspecting { get; private set; }

    public bool Timeline { get; private set; }

    public bool PanelOpen => On && (Inspecting is not null || Timeline);

    /// <summary>What a tab's commands can be held for, in seconds. Either is past the three a page waits.</summary>
    public static IReadOnlyList<int> Delays { get; } = [0, 5, 15];

    /// <summary>How long this tab's commands are held for, in seconds. Only while the Lens is on.</summary>
    public int Delay { get; private set; }

    /// <summary>Raised when the Lens is turned on or off, so that every region redraws.</summary>
    public event Action? Changed;

    /// <summary>Whether a part of a page that uses this feature has been on screen in this tab.</summary>
    public bool Seen(Feature feature) =>
        seen.Contains(feature.Key);

    public int SeenCount => seen.Count;

    // begin-snippet: brindleTourSeen
    /// <summary>
    /// Told by each part of a page as it is drawn, with the Lens on or off: the tour ticks off what
    /// somebody has been shown, whether or not they were looking through the Lens at the time.
    /// </summary>
    public void Saw(IReadOnlyList<Feature> features)
    {
        var added = false;
        foreach (var feature in features)
        {
            added |= seen.Add(feature.Key);
        }

        if (added)
        {
            _ = RememberSeen();
        }
    }
    // end-snippet

    /// <summary>Starts the tour again, with nothing ticked off.</summary>
    public Task ResetSeen()
    {
        seen.Clear();
        return RememberSeen();
    }

    async Task RememberSeen()
    {
        try
        {
            await js.InvokeVoidAsync("sessionStorage.setItem", seenKey, string.Join(',', seen));
        }
        catch (JSException)
        {
            // Not remembered past a reload, and still ticked until then.
        }
    }

    async Task LoadSeen()
    {
        try
        {
            if (await js.InvokeAsync<string?>("sessionStorage.getItem", seenKey) is { } kept)
            {
                seen.UnionWith(kept.Split(',', StringSplitOptions.RemoveEmptyEntries));
            }
        }
        catch (JSException)
        {
            // A browser that refuses storage starts every tour from nothing.
        }
    }

    /// <summary>Has each command this tab sends from now on held that long before it is run.</summary>
    public async Task Hold(int seconds)
    {
        Delay = seconds;
        Ask();
        Changed?.Invoke();
        try
        {
            await js.InvokeVoidAsync("sessionStorage.setItem", delayKey, seconds.ToString(CultureInfo.InvariantCulture));
        }
        catch (JSException)
        {
            // Not remembered past a reload, and held until then.
        }
    }

    // Turning the Lens off leaves the app as it would be without it, which is not slow.
    void Ask() =>
        delay.Seconds = On ? Delay : 0;

    async Task LoadDelay()
    {
        try
        {
            if (int.TryParse(await js.InvokeAsync<string?>("sessionStorage.getItem", delayKey), CultureInfo.InvariantCulture, out var kept) &&
                Delays.Contains(kept))
            {
                Delay = kept;
            }
        }
        catch (JSException)
        {
            // A browser that refuses storage starts with nothing held.
        }
    }

    public async Task Load()
    {
        await LoadSeen();
        await LoadDelay();
        await LoadOn();
        Ask();
    }

    async Task LoadOn()
    {
        var query = new Uri(navigation.Uri).Query;
        if (query.Contains("lens=1", StringComparison.Ordinal))
        {
            On = true;
            await Remember();
            return;
        }

        if (query.Contains("lens=0", StringComparison.Ordinal))
        {
            On = false;
            await Remember();
            return;
        }

        try
        {
            On = await js.InvokeAsync<string?>("localStorage.getItem", key) == "1";
        }
        catch (JSException)
        {
            // A browser that refuses storage still gets the Lens. It is only not remembered.
        }
    }

    public void Inspect(string part, IReadOnlyList<Feature> features)
    {
        Inspecting = new(part, features);
        Timeline = false;
        Changed?.Invoke();
    }

    public void ShowTimeline()
    {
        Inspecting = null;
        Timeline = true;
        Changed?.Invoke();
    }

    public void ClosePanel()
    {
        Inspecting = null;
        Timeline = false;
        Changed?.Invoke();
    }

    public Task Toggle()
    {
        On = !On;
        if (!On)
        {
            Inspecting = null;
            Timeline = false;
        }

        Ask();
        Changed?.Invoke();
        return Remember();
    }

    async Task Remember()
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", key, On ? "1" : "0");
        }
        catch (JSException)
        {
            // A browser that refuses storage still gets the Lens. It is only not remembered.
        }
    }
}

/// <summary>A part of a page, and the features its region says are at work in it.</summary>
public sealed record Inspected(string Part, IReadOnlyList<Feature> Features);
