using Brindle.Web.Layout;
using Brindle.Web.Pages;
using Microsoft.AspNetCore.Components;

/// <summary>
/// The freeze reaching a page already open, where what the page then asks is answered by a node that
/// has yet to notice. A node keeps what it last read of the freeze for a second, and the gateway may
/// send any request to either. A server of its own, since a freeze stops every other test's writes.
/// </summary>
public class FreezePageTests
{
    const string reason = "May's books are closing.";

    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    [Test]
    public async Task APageAsksAgainWhereANodeHasYetToNoticeTheFreeze()
    {
        await using var app = await BrindleApp.Start("FreezePage");
        var claim = Stories.Roof(app);
        await using var context = await PageHost.SignedIn("priya", app: app);
        var traffic = context.Services.GetRequiredService<Traffic>();
        var page = context.Render<MainLayout>(_ => _.Add(layout => layout.Body, Claim(claim)));
        await page.WaitForStateAsync(() => Reserve(page) is {Disabled: false}, patience);

        var finance = await app.As("felix");
        var behind = Behind(app, traffic, believes: null);
        await finance.Query.Commands.StartFreeze(new() {Reason = reason});
        await page.WaitForStateAsync(() => Banner(page) && Reserve(page) is {Disabled: true}, patience);
        await Assert.That(behind).IsEquivalentTo(["capabilities", "batch"]);

        behind = Behind(app, traffic, believes: reason);
        await finance.Query.Commands.EndFreeze(new());
        await page.WaitForStateAsync(() => !Banner(page) && Reserve(page) is {Disabled: false}, patience);
        await Assert.That(behind).IsEquivalentTo(["capabilities", "batch"]);
    }

    // The first time the page asks what its caller may do, and the first time it then reads its claim,
    // the node that answers still believes what it read a moment before.
    static IReadOnlyList<string> Behind(BrindleApp app, Traffic traffic, string? believes)
    {
        var state = app.Services.GetRequiredService<FreezeState>();
        var told = new List<string>();
        traffic.Before = request =>
        {
            var asked = request.RequestUri!.Segments[^1];
            if (asked is "capabilities" or "batch" &&
                !told.Contains(asked))
            {
                told.Add(asked);
                state.Set(believes);
            }
        };
        return told;
    }

    static RenderFragment Claim(int id) =>
        builder =>
        {
            builder.OpenComponent<ClaimPage>(0);
            builder.AddComponentParameter(1, nameof(ClaimPage.Id), id);
            builder.CloseComponent();
        };

    static bool Banner(IRenderedComponent<MainLayout> page) =>
        page.FindAll("[data-testid='freeze-banner']").Count == 1;

    static Button? Reserve(IRenderedComponent<MainLayout> page) =>
        page.FindAll("[data-testid='do-reserve']") is [var button]
            ? new(button.HasAttribute("disabled"))
            : null;

    sealed record Button(bool Disabled);
}
