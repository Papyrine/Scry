using Microsoft.EntityFrameworkCore;

/// <summary>
/// Month end: finance freezes the desk while the books close. One test, told in order, on a server of
/// its own, since a freeze stops every other test's writes.
/// </summary>
public class FreezeTests
{
    // begin-snippet: brindleFreezeTest
    [Test]
    public async Task WhileTheDeskIsFrozenOnlyNotesAreTaken()
    {
        await using var app = await BrindleApp.Start("Freeze");
        var claim = Stories.Roof(app);
        var finance = await app.As("felix");
        var desk = await app.As("priya");
        const string frozen = "The desk is frozen for month end: May's books are closing.";

        // Only finance starts it, which a client knows once it has read what its caller may do.
        await desk.Scry.Ready;
        await Assert.That(desk.Query.Commands.WhyNotStartFreeze).IsEqualTo("The month-end freeze is finance's to start and end.");
        var started = await finance.Query.Commands.StartFreeze(new() {Reason = "May's books are closing."});
        await Assert.That(started.Status).IsEqualTo(ScryCommandStatus.Completed);

        // A write is refused, with the reason, as an outcome to show and not an exception.
        var refused = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_500m});
        await Assert.That(refused.Status).IsEqualTo(ScryCommandStatus.Failed);
        await Assert.That(refused.Error).IsEqualTo(frozen);

        // The client read what it may do again on being refused: one place for a banner to read,
        // and every command's own reason says the same.
        await desk.Scry.RefreshCapabilitiesAsync();
        await Assert.That(desk.Scry.ReadOnly).IsEqualTo(frozen);
        await Assert.That(desk.Query.Commands.WhyNotSetReserve).IsEqualTo(frozen);

        // So does the row, which is what turns a button off.
        var row = await Scry.Linq.ScryQueryableExtensions.SingleAsync(
            desk.Query.Claim
                .Where(_ => _.Id == claim)
                .Select(_ => new {_.CanSetReserve, _.WhyNotSetReserve, _.CanAddNote}));
        await Assert.That(row!.CanSetReserve).IsFalse();
        await Assert.That(row.WhyNotSetReserve).IsEqualTo(frozen);

        // A note is marked WhileReadOnly, so the file can still be written on.
        await Assert.That(row.CanAddNote).IsTrue();
        var note = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang; told them of the freeze."});
        await Assert.That(note.Status).IsEqualTo(ScryCommandStatus.Completed);

        // Nobody else ends it, and ending it is itself allowed while frozen.
        var supervisor = await app.As("marcus");
        await Assert.ThrowsAsync<ScryPermissionException>(() => supervisor.Query.Commands.EndFreeze(new()));
        var ended = await finance.Query.Commands.EndFreeze(new());
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

        var taken = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_500m});
        await Assert.That(taken.Status).IsEqualTo(ScryCommandStatus.Completed);
        await desk.Scry.RefreshCapabilitiesAsync();
        await Assert.That(desk.Scry.ReadOnly).IsNull();
    }
    // end-snippet

    // begin-snippet: brindleTransactionTest
    [Test]
    public async Task ACommandThatFailsHalfWayLeavesNothingBehind()
    {
        await using var app = await BrindleApp.Start("Transaction");
        var desk = await app.As("priya");
        var policy = Seeded.PolicyOf(app, Stories.Roof(app));

        // Lodging saves twice: the claim, to learn its key, then the number made from that key.
        // Here the number the next claim would be given is already taken, so the second save fails.
        await using (var data = app.NewContext())
        {
            var last = await data.Claims.IgnoreQueryFilters().MaxAsync(_ => _.Id);
            await data.Claims
                .Where(_ => _.Id == last)
                .ExecuteUpdateAsync(_ => _.SetProperty(claim => claim.Number, $"BR-2026-{last + 1:000000}"));
        }

        var outcome = await desk.Query.Commands.LodgeClaim(
            new()
            {
                PolicyNumber = policy,
                RegionId = desk.Session.RegionId!.Value,
                LossType = LossType.Storm,
                LossDate = new(2026, 5, 29),
                Summary = "Fence panels down along the back garden",
                Items = ["Fence panels"],
                Amounts = [380m]
            });

        // The caller is told it failed and nothing of why: that is in the server's log.
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);

        // And the claim the first save wrote is not there. The host runs every command inside one
        // transaction, so a command is kept whole or not at all.
        await using var after = app.NewContext();
        var kept = await after.Claims
            .IgnoreQueryFilters()
            .CountAsync(_ => _.Summary == "Fence panels down along the back garden");
        await Assert.That(kept).IsEqualTo(0);
    }
    // end-snippet
}
