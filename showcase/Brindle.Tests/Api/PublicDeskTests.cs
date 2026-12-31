using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

/// <summary>
/// A desk anyone can reach: every visitor signs in as one of the same few people, so each reads what
/// the last one wrote. What such a desk refuses to have written on it, how long a freeze of it
/// lasts, and how its data is put back, each of them off unless a setting says otherwise.
/// </summary>
public class PublicDeskTests
{
    static PublicText Text(bool on = true) =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> {["Brindle:Public"] = on ? "true" : "false"})
                .Build());

    [Test]
    [Arguments("Customer rang about the roof; assessor booked for Tuesday.")]
    [Arguments("Class A glass, passed by the assessor at Scunthorpe.")]
    [Arguments("Reserve raised to 455 after the crash on the A55.")]
    [Arguments("Paid to Dick Smith Roofing & Co. for the cockloft repair.")]
    [Arguments("The dyke burst and the spices in the pantry were ruined.")]
    public async Task WhatAClaimIsWrittenInIsTaken(string text) =>
        await Assert.That(Text().Refuse(text)).IsNull();

    [Test]
    [Arguments("See https://example.test/roofs for a quote")]
    [Arguments("cheap roofs at roofdeals.com")]
    [Arguments("WWW.ROOFDEALS.EXAMPLE")]
    public async Task AWebAddressIsNot(string text) =>
        await Assert.That(Text().Refuse(text)).IsEqualTo("Leave web addresses out. Everyone who visits reads what is written here.");

    [Test]
    [Arguments("This is shit")]
    [Arguments("SHIT.")]
    [Arguments("what a sh1t show")]
    [Arguments("s h i t")]
    [Arguments("f.u.c.k this")]
    [Arguments("fuuuuuck")]
    [Arguments("the fucking roof")]
    [Arguments("two arseholes")]
    public async Task NorIsAWordFromTheList(string text) =>
        await Assert.That(Text().Refuse(text)).IsEqualTo("Choose other words. Everyone who visits reads what is written here.");

    [Test]
    public async Task ADeskThatIsNotPublicTakesAnything()
    {
        var text = Text(on: false);

        await Assert.That(text.Refuse("See https://example.test, you shit")).IsNull();
    }

    // begin-snippet: brindlePublicDeskTest
    [Test]
    public async Task APublicDeskRefusesALinkAndSaysWhichFieldItWasIn()
    {
        await using var app = await BrindleApp.Start("Public", _ => _["Brindle:Public"] = "true");
        var claim = Stories.Roof(app);
        var desk = await app.As("priya");

        var refused = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Best roofers in town: roofdeals.com"});
        await Assert.That(refused.Status).IsEqualTo(ScryCommandStatus.Failed);
        var error = refused.Errors.Single();
        await Assert.That(error.Member).IsEqualTo(nameof(Brindle.Model.AddNote.Text));
        await Assert.That(error.Message).IsEqualTo("Leave web addresses out. Everyone who visits reads what is written here.");

        var taken = await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Customer rang; the tarpaulin is holding."});
        await Assert.That(taken.Status).IsEqualTo(ScryCommandStatus.Completed);

        // And its sign-in page is told that the desk is shared, beside the list of who to be.
        var session = new SessionClient(app.Anonymous());
        await session.Personas();
        await Assert.That(session.Shared).IsTrue();
    }
    // end-snippet

    [Test]
    public async Task ADeskThatIsNotPublicSaysNothingOfSharing()
    {
        var app = await SharedApp.Instance;
        var session = new SessionClient(app.Anonymous());
        await session.Personas();

        await Assert.That(session.Shared).IsFalse();
    }

    [Test]
    public async Task AFreezeEndsByItselfWhereItIsToldHowLongToLast()
    {
        // The desk's clock stands still in a test, so the only time a freeze can outlast is none.
        await using var app = await BrindleApp.Start("FreezeLasts", _ => _["Brindle:FreezeLasts"] = "00:00:00");
        var claim = Stories.Roof(app);
        var finance = await app.As("felix");
        var desk = await app.As("priya");

        var started = await finance.Query.Commands.StartFreeze(new() {Reason = "May's books are closing."});
        await Assert.That(started.Status).IsEqualTo(ScryCommandStatus.Completed);

        // Past its time it stops nothing, at once.
        var taken = await desk.Query.Commands.SetReserve(new() {ClaimId = claim, Amount = 4_500m});
        await Assert.That(taken.Status).IsEqualTo(ScryCommandStatus.Completed);

        // And its row is taken away, which is what the banner across every page reads.
        var gone = false;
        for (var attempt = 0; attempt < 100 && !gone; attempt++)
        {
            await Task.Delay(100);
            await using var data = app.NewContext();
            gone = !await data.Freezes.AnyAsync();
        }

        await Assert.That(gone).IsTrue();

        // So the desk can be frozen again.
        var again = await finance.Query.Commands.StartFreeze(new() {Reason = "June's books are closing."});
        await Assert.That(again.Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    [Test]
    public async Task TheDataIsPutBackAsItStartedWithTheKeysItHad()
    {
        await using var app = await BrindleApp.Start("Refresh");
        var claim = Stories.Roof(app);
        var desk = await app.As("priya");
        var finance = await app.As("felix");

        await using var data = app.NewContext();
        var before = await Rows(data);
        var keys = await data.SigningKeys.CountAsync();

        // A day's visitors: a note, a claim of their own, and a desk left frozen.
        await desk.Query.Commands.AddNote(new() {ClaimId = claim, Text = "Written by a visitor."});
        await finance.Query.Commands.StartFreeze(new() {Reason = "Left frozen by a visitor."});
        await Assert.That(await Rows(data)).IsNotEqualTo(before);

        await using (var fresh = app.NewContext())
        {
            await Seed.Again(fresh, Seed.ReferenceTime, SeedSize.Tests);
        }

        await Assert.That(await Rows(data)).IsEqualTo(before);
        await Assert.That(await data.Freezes.AnyAsync()).IsFalse();

        // What sign-ins are protected with is not the seed's, and a visitor signed in across the
        // night is still signed in.
        await Assert.That(await data.SigningKeys.CountAsync()).IsEqualTo(keys);
        await Assert.That(await data.Staff.Where(_ => _.Id == desk.Session.Id).Select(_ => _.Login).SingleAsync()).IsEqualTo("priya");
    }

    // Every claim, note and member of staff by key, as one line to compare.
    static async Task<string> Rows(Brindle.Model.ClaimsContext data)
    {
        var claims = await data.Claims.IgnoreQueryFilters().AsNoTracking().OrderBy(_ => _.Id).Select(_ => $"{_.Id}:{_.Number}:{_.Status}").ToListAsync();
        var notes = await data.ClaimNotes.IgnoreQueryFilters().AsNoTracking().OrderBy(_ => _.Id).Select(_ => $"{_.Id}:{_.ClaimId}").ToListAsync();
        var staff = await data.Staff.AsNoTracking().OrderBy(_ => _.Id).Select(_ => $"{_.Id}:{_.Login}").ToListAsync();
        return string.Join('|', [..claims, "notes", ..notes, "staff", ..staff]);
    }
}
