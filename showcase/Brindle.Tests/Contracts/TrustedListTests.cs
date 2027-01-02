using Scry.Linq;

/// <summary>
/// A server given <c>contracts/trusted.json</c>. The browser tests run over one as well, and say that
/// the list leaves nothing out of what a page asks. They would say the same of a server whose setting was
/// misspelled and that kept no list, which is what this is for.
/// </summary>
public class TrustedListTests
{
    [Test]
    public async Task AServerGivenTheListAnswersNothingElse()
    {
        await using var app = await BrindleApp.Start(
            "TrustedList",
            _ => _[Brindle.Server.TrustedList.Setting] = Path.Combine(Releases.Folder(), "trusted.json"));
        var desk = await app.As("marcus");

        // The workboard's own question, with a search nobody recorded.
        var board = await desk.Scry.StartBoard(desk.Query, new(Text: "gale"), size: 5);
        await Assert.That(board.Page.Items).IsNotEmpty();
        await Assert.That(app.Log.Lines.Where(_ => _.Text.Contains("trusted"))).IsEmpty();

        // One that is allowed in every other way, and that no page of Brindle asks.
        var refused = await Assert.ThrowsAsync<ScryRequestException>(
            () => desk.Query
                .Claim
                .Where(_ => _.ClaimedAmount > 1000)
                .CountAsync());

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(refused.Code).IsEqualTo(ScryErrorCode.UnlistedQuery);
        await Assert.That(refused.Body).DoesNotContain("claimedAmount", StringComparison.OrdinalIgnoreCase);

        var logged = app.Log.Lines.Where(_ => _.Text.Contains("trusted")).ToList();
        await Assert.That(logged).HasSingleItem();
        await Assert.That(logged[0].Text).Contains("ClaimedAmount");
    }
}
