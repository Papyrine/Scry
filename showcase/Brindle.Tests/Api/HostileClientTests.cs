using Scry.Linq;

/// <summary>
/// Scry assumes the client is hostile, so these tests are one. Each asks for something its caller
/// must not have, by the most direct route, and passes only when the server says no.
/// </summary>
public class HostileClientTests
{
    // ReSharper disable NotAccessedPositionalProperty.Local
    sealed record FirmJobs(string Name, int Jobs);

    sealed record NoteText(string Text);
    // ReSharper restore NotAccessedPositionalProperty.Local

    sealed record Approval(int Id, string? Approver);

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
    public async Task AFirmReadsThePolicyOfItsJobAndNoneOfItsSums()
    {
        // A firm has to ring the customer whose roof it is mending, and the way from a claim to its
        // customer is the policy. So a firm reads that policy's row. What the policy insures, the
        // excess on it and what the customer claimed are no part of booking a job, and are masked.
        var app = await SharedApp.Instance;
        var desk = await app.As("tomas");

        var rows = await desk.Query.OpenClaims().Take(200).ToListAsync();

        await Assert.That(rows).IsNotEmpty();
        await Assert.That(rows.All(_ => _.Customer is not null)).IsTrue();
        await Assert.That(rows.All(_ => _.ClaimedAmount is null)).IsTrue();
        await Assert.That(await desk.Query.Policy.CountAsync()).IsEqualTo(1);
        await Assert.That(await desk.Query.Policy.CountAsync(_ => _.SumInsured != null || _.Excess != null)).IsEqualTo(0);
    }

    // begin-snippet: brindleLeastReadableStep
    [Test]
    public async Task ACustomerReachesNoApproverThroughAPaymentTheyMayRead()
    {
        // Harriet may read the payments on her claims. Who approved one is a member of staff, and a
        // customer reads the adjuster on their claim and nobody else. A path is as readable as its
        // least readable step, so the name at the end of it is null for her and there for finance.
        var app = await SharedApp.Instance;
        var customer = await app.As("harriet");
        var finance = await app.As("felix");

        var hers = await customer.Query
            .Payment
            .OrderBy(_ => _.Id)
            .Select(_ => new Approval(_.Id, _.ApprovedBy!.Name))
            .Take(200)
            .ToListAsync();
        var ids = hers.Select(_ => _.Id).ToList();
        var same = await finance.Query
            .Payment
            .Where(_ => ids.Contains(_.Id))
            .OrderBy(_ => _.Id)
            .Select(_ => new Approval(_.Id, _.ApprovedBy!.Name))
            .Take(200)
            .ToListAsync();

        await Assert.That(hers).IsNotEmpty();
        await Assert.That(hers.All(_ => _.Approver is null)).IsTrue();
        await Assert.That(same.Count).IsEqualTo(hers.Count);
        await Assert.That(same.Any(_ => _.Approver is not null)).IsTrue();
    }
    // end-snippet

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

    // begin-snippet: brindleHostileArchive
    [Test]
    [Arguments("priya")]
    [Arguments("tomas")]
    [Arguments("harriet")]
    public async Task TheArchiveIsNotReadByAskingPastItsFilter(string login)
    {
        // A query may ask to read past the filter that hides archived claims, and anyone can write
        // one. From a caller without the archive it is refused outright. Answering it with the
        // claims the filter leaves would look, to the caller, like an archive with nothing in it.
        var app = await SharedApp.Instance;
        var desk = await app.As(login);

        // A 403, which reaches a client as an exception of its own: asking again will not help.
        await Assert.ThrowsAsync<ScryPermissionException>(
            () => desk.Query.Claim.IgnoreQueryFilters().CountAsync());
    }
    // end-snippet

    [Test]
    public async Task AnArchivedClaimIsNotReachedThroughSomethingElse()
    {
        // The filter is on the claim and on everything filed under one, so an archived claim's
        // payments are not found by asking for payments. The supervisor reads the archive, and
        // without saying so in the query reads none of it.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var archived = Stories.Archived(app);

        await Assert.That(await desk.Query.Claim.CountAsync(_ => _.Id == archived)).IsEqualTo(0);
        await Assert.That(await desk.Query.ClaimNote.CountAsync(_ => _.ClaimId == archived)).IsEqualTo(0);
        await Assert.That(await desk.Query.Policy.CountAsync(_ => _.Claims.Any(made => made.Id == archived))).IsEqualTo(0);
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

    // begin-snippet: brindleHostileCursor
    [Test]
    public async Task ACursorThatWasAlteredIsRefused()
    {
        // A cursor is sealed: one character changed and it is no cursor at all. Not that it would
        // matter if it opened, which the next test is about.
        var app = await SharedApp.Instance;
        var desk = await app.As("marcus");
        var everything = new BoardFilter(Stage: Stage.All);
        var start = await desk.Scry.StartBoard(desk.Query, everything, size: 5);
        var cursor = start.Page.Cursor!;
        var altered = (cursor[0] == 'A' ? 'B' : 'A') + cursor[1..];

        var refused = await Assert.ThrowsAsync<ScryRequestException>(
            () => desk.Query.MoreOfBoard(everything, altered, size: 5));

        await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(refused.Code).IsEqualTo(ScryErrorCode.InvalidCursor);
    }

    [Test]
    public async Task ACursorCarriesNoPermission()
    {
        // A cursor says where a page ended, and nothing about who may read on from there. The
        // supervisor's, in the hands of the North's adjuster, resumes her board and not his.
        var app = await SharedApp.Instance;
        var supervisor = await app.As("marcus");
        var adjuster = await app.As("priya");
        var everything = new BoardFilter(Stage: Stage.All);
        var start = await supervisor.Scry.StartBoard(supervisor.Query, everything, size: 5);
        var last = start.Page.Items[^1];

        var resumed = await adjuster.Query.MoreOfBoard(everything, start.Page.Cursor!, size: 200);

        var hers = await adjuster.Query.Board(everything).Take(200).ToListAsync();
        var after = hers
            .Where(_ => _.DueAt > last.DueAt || (_.DueAt == last.DueAt && _.Id > last.Id))
            .Select(_ => _.Id);
        await Assert.That(hers.Count).IsLessThan(start.Total);
        await Assert.That(resumed.Items).IsNotEmpty();
        await Assert.That(resumed.Items.Select(_ => _.Id)).IsEquivalentTo(after, CollectionOrdering.Matching);
    }
    // end-snippet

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
        var json = JsonSerializer.Serialize(request, ScryJson.Options).Replace("\"Number\"", "\"Version\"");

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, content);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Verify(await response.Content.ReadAsStringAsync());
    }
    // end-snippet
}
