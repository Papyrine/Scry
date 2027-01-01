namespace Brindle.Web.Shared;

/// <summary>
/// Where the keyboard's focus goes when what had it has gone from the page: a form that closed, a
/// button that became another. Left to the browser it goes back to the top of the page, which for
/// somebody not using a mouse is a long way from where they were.
/// </summary>
static class Focus
{
    /// <summary>
    /// Puts the focus on the first of these the page has. Only where nothing has it: somebody who has
    /// gone on to something else is left there.
    /// </summary>
    public static Task Recover(this IJSRuntime script, params string[] places) =>
        Ask(script, "brindle.recover", [places]);

    /// <summary>
    /// Puts the focus on the first field the server found something wrong with, for somebody who is
    /// still in that form, or whom <see cref="Recover"/> moved out of it and who has stayed there.
    /// </summary>
    public static Task Correct(this IJSRuntime script) =>
        Ask(script, "brindle.correct");

    /// <summary>Gives a panel that has opened the focus, remembering what had it.</summary>
    public static Task Enter(this IJSRuntime script, ElementReference panel) =>
        Ask(script, "brindle.enter", panel);

    /// <summary>Gives the focus back to what had it when the panel opened.</summary>
    public static Task Leave(this IJSRuntime script) =>
        Ask(script, "brindle.leave");

    static async Task Ask(IJSRuntime script, string name, params object?[] arguments)
    {
        try
        {
            await script.InvokeVoidAsync(name, arguments);
        }
        catch (JSException)
        {
            // A browser still holding the script from before this was in it. The focus is then
            // wherever the browser put it.
        }
    }
}
