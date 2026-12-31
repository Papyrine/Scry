/// <summary>
/// An explorer that is already open, handed from one test to the next, so that a test which only asks
/// the explorer something does not first boot a WASM runtime and Roslyn to ask it.
/// </summary>
/// <remarks>
/// It is passed on only as it was found: <see cref="ResetAsync"/> clears it the way a user would and
/// compares what is then on screen with what was there when it opened. So a test that leaves something
/// behind fails, and the one after it never sees what that was. It is kept for as long as there are
/// tests to use it: its heap settles after the first few queries and does not grow with the rest.
/// </remarks>
public sealed class SharedExplorer
{
    // The shell as text, an element to a line, with the editor's text beside it. Monaco's own markup is
    // left out, being different on every render, as are the ids Blazor gives an element a component holds
    // a reference to. Attributes are sorted, since one taken off and put back moves to the end.
    const string describe =
        """
        () => {
            const lines = [
                `theme: ${document.documentElement.dataset.theme}`,
                `query: ${monaco.editor.getEditors()[0].getValue()}`,
                `suggestions: ${document.querySelectorAll('.suggest-widget .monaco-list-row').length}`
            ];
            const visit = node => {
                if (node.nodeType === Node.TEXT_NODE) {
                    const text = node.data.trim();
                    if (text) {
                        lines.push(text);
                    }
                }

                if (node.nodeType !== Node.ELEMENT_NODE) {
                    return;
                }

                if (node.matches('.scry-editor')) {
                    lines.push('editor');
                    return;
                }

                const attributes = [...node.attributes]
                    .filter(_ => !_.name.startsWith('_bl_'))
                    .map(_ => `${_.name}="${_.value}"`)
                    .sort();
                lines.push(`<${[node.localName, ...attributes].join(' ')}>`);
                node.childNodes.forEach(visit);
            };
            visit(document.querySelector('#app'));
            return lines.join('\n');
        }
        """;

    string opened;

    SharedExplorer(IPage page, string opened)
    {
        Page = page;
        this.opened = opened;
    }

    public IPage Page { get; }

    public static async Task<SharedExplorer> OpenAsync(IPage page, string baseUrl)
    {
        await page.GoToExplorerAsync(baseUrl);
        return new(page, await page.EvaluateAsync<string>(describe));
    }

    /// <summary>Puts the explorer back to how it opened, and throws where it did not go back.</summary>
    public async Task ResetAsync()
    {
        // Closed first, so that clearing opens it again: left open it would keep the type it was showing.
        var schema = Page.Locator("[data-testid='schema-pane']");
        if (await schema.CountAsync() > 0)
        {
            await Page.Locator("[data-testid='rail-schema']").ClickAsync();
            await Assertions.Expect(schema).ToHaveCountAsync(0);
        }

        await Page.Locator("[data-testid='rail-settings']").ClickAsync();
        await Page.Locator("[data-testid='settings-clear']").ClickAsync();
        await Page.Keyboard.PressAsync("Escape");
        // Off whatever it last clicked, so that nothing under it is hovered.
        await Page.Mouse.MoveAsync(0, 0);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var now = await Page.EvaluateAsync<string>(describe);
            if (now == opened)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new($"The test left the explorer it shares changed. A test that has to do that opens a page of its own, with NewPageAsync.\n{Difference(opened, now)}");
            }

            await Task.Delay(50);
        }
    }

    static string Difference(string opened, string now)
    {
        var before = opened.Split('\n');
        var after = now.Split('\n');
        var line = before
            .Zip(after)
            .TakeWhile(_ => _.First == _.Second)
            .Count();
        return $"  opened: {before.ElementAtOrDefault(line)}\n  now:    {after.ElementAtOrDefault(line)}";
    }
}
