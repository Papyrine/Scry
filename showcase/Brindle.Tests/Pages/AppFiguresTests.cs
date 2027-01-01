/// <summary>
/// What the foot of the rail says of the app itself. The figures are the browser's to give, so here
/// they are given to it.
/// </summary>
public class AppFiguresTests
{
    static readonly TimeSpan patience = TimeSpan.FromSeconds(20);

    [Test]
    public async Task TheRailSaysWhatTheAppIsAndWhatItCosts()
    {
        await using var context = await PageHost.SignedIn("priya");
        context.JSInterop
            .Setup<AppFigures.Payload>("brindle.payload")
            .SetResult(new(3_020_000, 8_810_000));
        var most = context.JSInterop.Setup<long>("brindle.memory");
        most.SetResult(41_200_000);

        var rail = context.Render<NavRail>();
        await rail.WaitForStateAsync(() => rail.FindAll("[data-testid='app-memory']").Count == 1, patience);

        // Scry's version and seven characters of the commit, where it was built from one.
        await Assert.That(Text(rail, "app-version")).Matches(@"^v\d+\.\d+\.\d+(\+[0-9a-f]{7})?$");
        await Assert.That(Text(rail, "app-payload")).IsEqualTo("3.0 MB zipped · 8.8 MB unzipped");
        await Assert.That(Text(rail, "app-memory")).Matches(@"^\d+\.\d MB RAM \(41\.2 MB peak\)$");

        // Read again by itself, for as long as the rail is there.
        most.SetResult(63_900_000);
        await rail.WaitForStateAsync(() => Text(rail, "app-memory").EndsWith("(63.9 MB peak)"), patience);
    }

    [Test]
    public async Task AFigureTheBrowserDoesNotGiveIsLeftOut()
    {
        // Every script here answers nought unless it is told otherwise.
        await using var context = await PageHost.SignedIn("priya");

        var rail = context.Render<NavRail>();

        await Assert.That(rail.FindAll("[data-testid='app-version']").Count).IsEqualTo(1);
        await Assert.That(rail.FindAll("[data-testid='app-memory']")).IsEmpty();
        await Assert.That(rail.FindAll("[data-testid='app-payload']")).IsEmpty();
    }

    static string Text(IRenderedComponent<NavRail> rail, string name) =>
        rail.Find($"[data-testid='{name}']").TextContent;
}
