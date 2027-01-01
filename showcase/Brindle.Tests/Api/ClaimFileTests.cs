using Scry.Linq;

/// <summary>
/// A claim's page is one round trip. These read it as the page does, through the same call, and hold
/// what it costs and what each kind of caller gets back.
/// </summary>
public class ClaimFileTests
{
    // begin-snippet: brindleOneRoundTrip
    [Test]
    public async Task TheWholeFileIsOneRoundTrip()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Kitchen(app), ClaimParts.All);

        await Assert.That(file).IsNotNull();

        // Two requests, sent together. One is the value no cache may keep, by itself. The other is
        // the rest of the page, which is eleven queries: the claim, what may be done to it, its
        // policy and its customer, four parts of its file, and the three kinds of other people.
        var sent = desk.Traffic.Requests;
        string[] paths = [ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/batch"];
        await Assert.That(sent.Select(_ => _.Path)).IsEquivalentTo(paths);
        string[] expected =
        [
            "Claim",
            "Claim",
            "Policy",
            "Policyholder",
            "ClaimNote",
            "ClaimDocument",
            "Payment",
            "RepairJob",
            "Party",
            "Party",
            "Party"
        ];
        await Assert.That(sent.Single(_ => _.Path != ApiHost.QueryRoute).Batch).IsEquivalentTo(expected);
    }
    // end-snippet

    [Test]
    public async Task APartNobodyAskedForIsNotInTheRequest()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("tomas");

        var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Roof(app), ClaimParts.Documents | ClaimParts.Jobs);

        await Assert.That(file).IsNotNull();
        string[] expected = ["Claim", "Claim", "Policy", "Policyholder", "ClaimDocument", "RepairJob"];
        await Assert.That(desk.Traffic.Requests.Single().Batch).IsEquivalentTo(expected);
    }

    [Test]
    [Arguments("priya")]
    [Arguments("marcus")]
    [Arguments("dana")]
    [Arguments("felix")]
    public async Task TheKitchenFireAsEachDeskReadsIt(string login)
    {
        // Edwin's kitchen: more than an adjuster may approve, with counsel's advice on file and a
        // payment waiting. Everyone here asks for all of it. An adjuster is sent no fraud score and
        // no privileged note; only finance is sent the account the payment would go to.
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Kitchen(app), ClaimParts.All);

        await Verify(file).UseParameters(login);
    }

    [Test]
    [Arguments("harriet")]
    [Arguments("tomas")]
    [Arguments("priya")]
    public async Task TheRoofAsItsCustomerItsRooferAndItsAdjusterReadIt(string login)
    {
        // Asking for a part is no way to be sent it: all three ask for the whole file. The customer
        // and the firm are sent no notes, and the firm none of the money.
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Roof(app), ClaimParts.All);

        await Verify(file).UseParameters(login);
    }

    [Test]
    public async Task ASettledClaimKeepsTheOtherDriverAndWhatWasPaid()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("felix");

        var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Car(app), ClaimParts.All);

        await Assert.That(file!.ThirdParties.Select(_ => _.Name)).Contains("Rufus Penhaligon");
        await Assert.That(file.Payments.Single().ApprovedBy).IsEqualTo("Marcus Bell");
    }

    [Test]
    [Arguments("priya")]
    [Arguments("harriet")]
    [Arguments("tomas")]
    public async Task AClaimTheCallerMayNotReadIsNoClaimAtAll(string login)
    {
        // Celia's burglary is in the South, and is nobody's here. The answer is the one a claim that
        // does not exist gets, so asking by id tells a caller nothing about what is there.
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        var hidden = await desk.Scry.ReadClaimFile(desk.Query, Stories.Burglary(app), ClaimParts.All);
        var absent = await desk.Scry.ReadClaimFile(desk.Query, int.MaxValue, ClaimParts.All);

        await Assert.That(hidden).IsNull();
        await Assert.That(absent).IsNull();
    }

    [Test]
    public async Task ThePartsOfAClaimTheCallerMayNotReadAreEmptyToo()
    {
        // Each query in the batch answers for itself, through its own source's policy. So the notes
        // of a claim a caller may not read are not reachable by asking for them beside it.
        var app = await SharedApp.Instance;
        var desk = await app.As("priya");
        var burglary = Stories.Burglary(app);

        await Assert.That(await desk.Query.NotesOn(burglary).CountAsync()).IsEqualTo(0);
        await Assert.That(await desk.Query.PaymentsOn(burglary).CountAsync()).IsEqualTo(0);
        await Assert.That(await desk.Query.WitnessesOn(burglary).CountAsync()).IsEqualTo(0);
    }
}
