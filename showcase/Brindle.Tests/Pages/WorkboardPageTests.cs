using Brindle.Web.Pages;

/// <summary>
/// The real page, rendered against the real API in this process. One page, three callers: what
/// differs between the snapshots was decided on the server.
/// </summary>
public class WorkboardPageTests
{
    // begin-snippet: brindlePageTest
    [Test]
    [Arguments("priya")]
    [Arguments("tomas")]
    [Arguments("harriet")]
    public async Task TheWorkboardAsEachKindOfCaller(string login)
    {
        await using var context = await PageHost.SignedIn(login);

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='workboard']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Verify(page).UseParameters(login);
    }
    // end-snippet

    [Test]
    public async Task WithTheLensOnTheTableSaysWhatIsBehindIt()
    {
        await using var context = await PageHost.SignedIn("priya", lens: true);

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='workboard']").Count == 1,
            TimeSpan.FromSeconds(20));

        var region = page.Find("[data-lens-region='Open claims']");
        var features = region
            .QuerySelectorAll("[data-lens-feature]")
            .Select(_ => _.GetAttribute("data-lens-feature") ?? "")
            .ToList();
        string[] expected = ["typed-queries", "projections", "row-policies", "masks", "query-filters"];

        await Assert.That(features).IsEquivalentTo(expected);
    }

    [Test]
    public async Task WithTheLensOffThePageCarriesNoTraceOfIt()
    {
        await using var context = await PageHost.SignedIn("priya");

        var page = context.Render<Workboard>();
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='workboard']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Assert.That(page.Markup).DoesNotContain("lens");
    }
}
