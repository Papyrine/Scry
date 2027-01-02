using KeysetPage = Sample.WebClient.Pages.KeysetPaging;

// Renders the real Keyset paging page against the real Scry server pipeline (in-memory) and drives its
// buttons, proving cursor round-tripping end to end: Next resumes past page 1, and Previous from there
// goes back to it.
[NotInParallel]
public class KeysetPagingPageTests
{
    [Test]
    public async Task PagesThroughEmployeesByCursor()
    {
        var server = await SharedScryServer.InstanceAsync();

        await using var context = new BunitContext();
        var services = context.Services;
        services.AddSingleton(server.CreateScryClient());
        services.AddSingleton<ScryQuery>();

        var page = context.Render<KeysetPage>();
        await page.WaitForStateAsync(
            () => page.FindAll("tbody tr").Count > 0,
            TimeSpan.FromSeconds(10));

        string[] Names() => [.. page.FindAll("tbody tr td:first-child").Select(_ => _.TextContent)];

        bool Enabled(string button) =>
            !page.FindAll("button").Single(_ => _.TextContent.Contains(button)).HasAttribute("disabled");

        Task Click(string button) =>
            page.FindAll("button").Single(_ => _.TextContent.Contains(button)).ClickAsync();

        string[] firstPage = ["Aaron", "Alice"];
        string[] secondPage = ["Bob", "Carol"];

        // Page 1 — Aaron, Alice — with a further page reachable by cursor, and none before it.
        await Assert.That(Names()).IsEquivalentTo(firstPage, CollectionOrdering.Matching);
        await Assert.That(Enabled("Next")).IsTrue().Because("Next enabled on page 1");
        await Assert.That(Enabled("Previous")).IsFalse().Because("Previous disabled on page 1");

        await Click("Next");
        await page.WaitForStateAsync(
            () => Names().FirstOrDefault() == "Bob",
            TimeSpan.FromSeconds(10));

        // Page 2 — Bob, Carol — the last page, so Next is disabled (no cursor to resume from).
        await Assert.That(Names()).IsEquivalentTo(secondPage, CollectionOrdering.Matching);
        await Assert.That(Enabled("Next")).IsFalse().Because("Next disabled on last page");
        await Assert.That(Enabled("Previous")).IsTrue().Because("Previous enabled on page 2");

        await Click("Previous");
        await page.WaitForStateAsync(
            () => Names().FirstOrDefault() == "Aaron",
            TimeSpan.FromSeconds(10));

        // Page 1 again, in the order it was first read in.
        await Assert.That(Names()).IsEquivalentTo(firstPage, CollectionOrdering.Matching);
        await Assert.That(Enabled("Next")).IsTrue().Because("Next enabled back on page 1");
        await Assert.That(Enabled("Previous")).IsFalse().Because("Previous disabled back on page 1");
    }
}
