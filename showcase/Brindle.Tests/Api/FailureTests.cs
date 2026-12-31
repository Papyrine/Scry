using Scry.Linq;

/// <summary>
/// A query that is allowed and then fails in the database. A client can make one at will, so what it
/// is told matters, and so does whether whoever runs the host can find out what happened.
/// </summary>
public class FailureTests
{
    // ReSharper disable once NotAccessedPositionalProperty.Local
    sealed record Ratio(decimal? Value);

    // begin-snippet: brindleFailureTest
    [Test]
    public async Task AFailureTellsTheClientNothingAndTheLogWhatItWas()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var zero = 0m;

        // Every part of this is allowed: the member, the operator and the constant. It fails where
        // SQL Server divides.
        var refused = await Assert.ThrowsAsync<ScryRequestException>(
            () => desk.Query
                .Claim
                .OrderBy(_ => _.Id)
                .Select(_ => new Ratio(_.ClaimedAmount / zero))
                .Take(1)
                .ToListAsync());

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
        await Assert.That(refused.Body).DoesNotContain("zero");

        var logged = app.Log.Lines.Where(_ => _.Text.Contains("query on Claim")).ToList();
        await Assert.That(logged).HasSingleItem();
        await Assert.That(logged[0].Level).IsEqualTo(LogLevel.Error);
        await Assert.That(logged[0].Text).Contains("Divide by zero");
    }
    // end-snippet
}
