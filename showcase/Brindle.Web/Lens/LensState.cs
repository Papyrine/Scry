namespace Brindle.Web.Lens;

/// <summary>
/// Whether the Lens is on: the overlay that says which Scry features are behind what is on screen.
/// Off by default and remembered in the browser. A link can set it: <c>?lens=1</c> turns it on and
/// <c>?lens=0</c> off, exactly as the toggle would, so a link into the app can arrive with it showing.
/// </summary>
public sealed class LensState(IJSRuntime js, NavigationManager navigation)
{
    const string key = "brindle.lens";

    public bool On { get; private set; }

    /// <summary>Raised when the Lens is turned on or off, so that every region redraws.</summary>
    public event Action? Changed;

    public async Task Load()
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

    public async Task Toggle()
    {
        On = !On;
        Changed?.Invoke();
        await Remember();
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
