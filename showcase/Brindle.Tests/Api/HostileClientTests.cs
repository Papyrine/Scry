using Scry.Linq;

/// <summary>
/// Scry assumes the client is hostile, so these tests are one. Each asks for something its caller
/// must not have, by the most direct route, and passes only when the server says no.
/// </summary>
public class HostileClientTests
{
    sealed record FirmJobs(string Name, int Jobs);

    sealed record NoteText(string Text);

    [Test]
    public async Task ASupplierCannotReadTheDeskNotes()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("tomas");

        await Assert.That(await desk.Query.ClaimNote.CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task ASupplierCannotReadNotesThroughAClaimItCanSee()
    {
        // The claim is theirs to read. Its notes are a collection of another source, and are read
        // through that source's policy, not the claim's.
        var app = await SharedApp.Instance;
        var desk = await app.As("tomas");

        var notes = await desk.Query
            .Claim
            .SelectMany(_ => _.Notes)
            .OrderBy(_ => _.Id)
            .Select(_ => new NoteText(_.Text))
            .Take(200)
            .ToListAsync();

        await Assert.That(notes).IsEmpty();
    }

    [Test]
    public async Task ASupplierReachesNoCustomerThroughAPolicyItMayNotRead()
    {
        // A firm may read the customer whose job it has: it has to ring them. It may not read their
        // policy. The workboard names a customer by way of the policy, and a path is as readable as
        // its least readable step, so the name is null there and readable where it is asked directly.
        var app = await SharedApp.Instance;
        var desk = await app.As("tomas");

        var rows = await desk.Query.OpenClaims().Take(200).ToListAsync();
        var direct = await desk.Query.Policyholder.CountAsync();

        await Assert.That(rows).IsNotEmpty();
        await Assert.That(rows.All(_ => _.Customer is null)).IsTrue();
        await Assert.That(direct).IsEqualTo(1);
    }

    [Test]
    public async Task ThePolicyOnPartyCoversTheSourcesBelowIt()
    {
        // Claimant, ThirdParty and Witness are sources in their own right. A policy on their base is
        // inherited, so asking for the subclass by name is no way round it.
        var app = await SharedApp.Instance;
        var desk = await app.As("harriet");

        await Assert.That(await desk.Query.Party.CountAsync()).IsEqualTo(0);
        await Assert.That(await desk.Query.Claimant.CountAsync()).IsEqualTo(0);
        await Assert.That(await desk.Query.ThirdParty.CountAsync()).IsEqualTo(0);
        await Assert.That(await desk.Query.Witness.CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task ACustomerCountsOnlyTheirOwnJobsOnAFirm()
    {
        // Harriet may read the firm working on her roof. Its jobs for other customers are a
        // collection she reaches through it, and the count is of the ones she may read.
        var app = await SharedApp.Instance;
        var desk = await app.As("harriet");

        var firms = await desk.Query
            .Supplier
            .OrderBy(_ => _.Name)
            .Select(_ => new FirmJobs(_.Name, _.Jobs.Count))
            .Take(200)
            .ToListAsync();
        var own = await desk.Query.RepairJob.CountAsync();

        await Assert.That(firms).IsNotEmpty();
        await Assert.That(firms.Sum(_ => _.Jobs)).IsEqualTo(own);
    }

    [Test]
    public async Task APrivilegedNoteStaysWithThoseWhoMayReadIt()
    {
        var app = await SharedApp.Instance;
        var adjuster = await app.As("priya");
        var supervisor = await app.As("marcus");

        await Assert.That(await adjuster.Query.ClaimNote.CountAsync(_ => _.Privileged)).IsEqualTo(0);
        await Assert.That(await supervisor.Query.ClaimNote.CountAsync(_ => _.Privileged)).IsGreaterThan(0);
    }

    [Test]
    public async Task AskingForMoreRowsThanTheLimitIsRefused()
    {
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");

        var refused = await Assert.ThrowsAsync<ScryRequestException>(
            () => desk.Query.Claim.OrderBy(_ => _.Id).Take(201).ToListAsync());

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        // Refused for its size, and not for something else about the request.
        await Assert.That(refused.Body).Contains("maximum page size");
    }

    // begin-snippet: brindleHostileRequest
    [Test]
    public async Task AMemberTheModelHidesCannotBeAskedFor()
    {
        // Claim.Version is [QueryIgnore]: it is not in the generated model, so no query a client can
        // write names it. A hostile client writes the request by hand instead.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var request = desk.Query
            .Claim
            .Where(_ => _.Number == "x")
            .ToScryRequest();
        var json = System.Text.Json.JsonSerializer.Serialize(request, ScryJson.Options).Replace("\"Number\"", "\"Version\"");

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, content);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Verify(await response.Content.ReadAsStringAsync());
    }
    // end-snippet
}
