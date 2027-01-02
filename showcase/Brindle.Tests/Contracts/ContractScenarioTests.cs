using Brindle.Model;
using Microsoft.EntityFrameworkCore;
using Channel = Brindle.Model.Channel;

/// <summary>
/// What a client of an older release meets at the server as it is now, a kind of change at a time.
/// The gate in <see cref="ReleaseTests"/> says every old request is still answered; these say what
/// the answer is, and what is not bridged. Each sends what the older client would: its names, and
/// its stamp. See docs/contracts.md, which tells the same scenarios in the same order.
/// </summary>
public class ContractScenarioTests
{
    static readonly Lazy<Task<BrindleApp>> scenarios = new(async () => Stories.Remember(await BrindleApp.Start("Contracts")));

    // begin-snippet: brindleBehindTest
    [Test]
    public async Task AClientOfTheFirstReleaseIsAnsweredAndLearnsItIsBehind()
    {
        var app = await scenarios.Value;
        var desk = await app.As("priya");

        // What makes a client one release's or another's: the stamp its model was generated with.
        desk.Scry.SchemaStamp = Releases.Stamp(1);
        SchemaDrift? drift = null;
        desk.Scry.SchemaStaleDetected += _ => drift = _;

        var regions = await Scry.Linq.ScryQueryableExtensions.ToListAsync(desk.Query.Regions());

        // Answered, since nothing it asked for has gone. And told, on the same answer, that the
        // server has moved on, which is what the banner across the app is drawn from.
        await Assert.That(regions.Count).IsEqualTo(4);
        await Assert.That(desk.Scry.SchemaStale).IsTrue();
        await Assert.That(drift!.ClientStamp).IsEqualTo(Releases.Stamp(1));

        // What it asked was kept under its release: what says when the first release's clients
        // have gone, and until then which of what they read can go.
        var kept = await app.Services.GetRequiredService<IScryUsageStore>().Read(Cancel.None);
        var first = kept.Clients.Single(_ => _.Release == "v1");
        await Assert.That(first.Shapes.Any(_ => _.Shape.Contains("\"root\":\"Region\""))).IsTrue();
    }
    // end-snippet

    // begin-snippet: brindleUsageFile
    [Test]
    public async Task WhatADeploymentWasSentIsAFileForWhoeverRunsTheDesk()
    {
        var app = await scenarios.Value;
        var desk = await app.As("priya");
        desk.Scry.SchemaStamp = Releases.Stamp(2);
        await Scry.Linq.ScryQueryableExtensions.ToListAsync(desk.Query.Regions());

        // Sam runs operations. An adjuster is refused it, and so is anybody not signed in.
        var operations = await app.As("sam");
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, await operations.Http.GetByteArrayAsync(ApiHost.UsageRoute));
            var usage = ScryClientUsage.Load(path);

            // The same check as the files kept of each release are put through, over what was sent.
            var report = app.Services.GetRequiredService<ScryProcessor>().CheckClients(usage);
            await Assert.That(report.Clients).Contains("v2");
        }
        finally
        {
            File.Delete(path);
        }

        using var refused = await desk.Http.GetAsync(ApiHost.UsageRoute);
        using var anonymous = app.Anonymous();
        using var unknown = await anonymous.GetAsync(ApiHost.UsageRoute);
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }
    // end-snippet

    [Test]
    public async Task EveryReleaseIsKnownToTheServerByItsLabel()
    {
        var app = await scenarios.Value;

        var known = await app.Services.GetRequiredService<IScryUsageStore>().Read(Cancel.None);

        await Assert.That(known.Clients.Select(_ => $"{_.Release} {_.Stamp}"))
            .IsEquivalentTo(Enumerable.Range(1, Releases.Current).Select(_ => $"v{_} {Releases.Stamp(_)}"));

        // Raised with the contract's own when a release is cut.
        await Assert.That(ClientReleases.Current).IsEqualTo($"v{Releases.Current}");
    }

    // begin-snippet: brindleRenameTest
    [Test]
    public async Task WhatWasRenamedIsStillAnsweredToByItsOldName()
    {
        var app = await scenarios.Value;
        var desk = await app.As("marcus");
        var kitchen = Stories.Kitchen(app);
        var roof = Stories.Roof(app);

        // Three requests as the first release's client wrote them: a source, a member and an enum
        // value, each by the name it had then.
        var freeze = Old(desk.Query.Freeze.Select(_ => new {_.Reason}), ("\"Freeze\"", "\"DeskFreeze\""));
        var jobs = Old(
            desk.Query.RepairJob.Where(_ => _.ClaimId == roof).OrderBy(_ => _.Id).Select(_ => new {_.Scope, _.VisitOn}),
            ("VisitOn", "BookedFor"));
        var reports = Old(
            desk.Query.ClaimDocument
                .Where(_ => _.ClaimId == kitchen && _.Kind == Scry.Generated.DocumentKind.AssessorReport)
                .Select(_ => new {_.FileName, _.Kind}),
            ("AssessorReport", "Report"));

        // Each is answered. The member comes back under the name it was asked by. The enum value
        // comes back under its new one, with a table beside the rows saying what it used to be
        // called, which the older client's reader looks an unknown name up in.
        await VerifyJson(
            $$"""
              {
                "freeze": {{await Answer(desk, freeze)}},
                "jobs": {{await Answer(desk, jobs)}},
                "reports": {{await Answer(desk, reports)}}
              }
              """);
    }
    // end-snippet

    // begin-snippet: brindleOptionalMemberTest
    [Test]
    public async Task AClaimLodgedByTheFirstReleaseArrivedByPhone()
    {
        var app = await scenarios.Value;
        var desk = await app.As("priya");

        // The request the first release's lodging form sent, as it was recorded: no channel in it.
        var lodge = Corpus
            .Read(Releases.Read(1, "requests.json"))
            .Single(_ => _.Name == "Lodge a claim");
        await Assert.That(lodge.Request!["payload"]!["channel"]).IsNull();

        await Assert.That(await Corpus.Replay(desk, lodge)).IsNull();

        await using var data = app.NewContext();
        var newest = await data.Claims.OrderByDescending(_ => _.Id).FirstAsync();
        await Assert.That(newest.Summary).IsEqualTo("Washing machine hose split and flooded the kitchen");
        await Assert.That(newest.Channel).IsEqualTo(Channel.Phone);
    }
    // end-snippet

    // begin-snippet: brindleQueuedMessageTest
    [Test]
    public async Task AMessageQueuedUnderAClasssOldNameIsStillRead()
    {
        // The class a carried command is bound into was renamed, and its name is how a message on
        // the queue says what it is. One put there by the release before, and still waiting when
        // the worker was replaced, names the old class: Wolverine has to find the new one by it.
        var app = await scenarios.Value;
        var runtime = app.Services.GetRequiredService<IWolverineRuntime>();

        // Wolverine keeps its table of names to itself, so it is asked the way it asks itself.
        var handlers = Internal(runtime.Options, "HandlerGraph")!;
        object?[] arguments = ["Brindle.Model.ReassignClaims", null];
        var found = (bool)handlers
            .GetType()
            .GetMethod("TryFindMessageType")!
            .Invoke(handlers, arguments)!;

        await Assert.That(found).IsTrue();
        await Assert.That(arguments[1]).IsEqualTo(typeof(MoveCaseload));
    }
    // end-snippet

    // begin-snippet: brindleRemovedTest
    [Test]
    public async Task AClientThatStillAsksForWhatWasRemovedIsToldItIsStale()
    {
        // The first release's read of the cover types, as it was recorded: it selects the two
        // members the third release took out.
        var app = await scenarios.Value;
        var desk = await app.As("priya");
        var covers = Corpus
            .Read(Releases.Read(1, "requests.json"))
            .Single(_ => _.Name == "Reference data: cover types");

        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(covers.Request!));
        var refusal = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        // Refused whole, as any request for a member that is not there. What makes it more than a
        // bad request is its stamp: the server sees the client was generated from another contract
        // and says so, which a generated client raises as ScryStaleClientException and the staff
        // app answers with its banner. Nothing says which member, to a client or to anyone.
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(refusal["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.StaleClient));
        await Assert.That(refusal.ToJsonString()).DoesNotContain("Retired");

        // The same request with today's stamp is a client that is simply wrong.
        covers.Request!["stamp"] = app.Services.GetRequiredService<ScryProcessor>().SchemaStamp;
        using var wrong = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(covers.Request));
        var plain = JsonNode.Parse(await wrong.Content.ReadAsStringAsync())!;
        await Assert.That(plain["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.Validation));
    }
    // end-snippet

    // begin-snippet: brindleMixedFleetTest
    [Test]
    public async Task AClientNewerThanTheNodeItReachesIsRefused()
    {
        // Mid-deployment, with the client published first: a request from the release after this
        // one, landing on a node that has not been replaced yet. It asks for a member this node has
        // never heard of, and carries a stamp this node does not know.
        var app = await scenarios.Value;
        var desk = await app.As("priya");
        var ahead = Old(desk.Query.Claim.Select(_ => new {_.Number, _.Channel}), ("\"Channel\"", "\"Urgency\""));
        ahead["stamp"] = "a-release-not-out-yet";

        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(ahead));
        var refusal = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        // Refused, and coded as a stale client: all the node can tell is that the stamps differ,
        // so the person is offered a reload that changes nothing. Which is why the nodes are
        // replaced first and the client is published last.
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(refusal["code"]!.GetValue<string>()).IsEqualTo(nameof(ScryErrorCode.StaleClient));

        // A command is the same: a property the node's class does not have is refused, not skipped.
        var lodge = Corpus
            .Read(Releases.Read(Releases.Current, "requests.json"))
            .Single(_ => _.Name == "Lodge a claim");
        lodge.Request!["payload"]!["urgency"] = "High";
        await Assert.That(await Corpus.Replay(desk, lodge)).IsNotNull();
    }
    // end-snippet

    [Test]
    public async Task ARequestInAWireFormatNewerThanTheServersIsRefusedWhole()
    {
        // Upgrading Scry is the other axis: the format of a request, not what it asks for. A
        // server takes every format up to its own and refuses a newer one outright, so the
        // servers are upgraded before any client is.
        var app = await scenarios.Value;
        var desk = await app.As("priya");
        var request = Old(desk.Query.Region.Select(_ => new {_.Name}));
        request["version"] = WireFormat.Version + 1;

        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(request));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await response.Content.ReadAsStringAsync()).Contains("version");
    }

    static object? Internal(object owner, string property) =>
        owner
            .GetType()
            .GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(owner);

    // A query as today's client writes it, with names put back to what they were and the first
    // release's stamp on it.
    static JsonNode Old<T>(IQueryable<T> query, params (string Now, string Then)[] renamed)
    {
        var json = ScryJson.Serialize(Scry.Linq.ScryQueryableExtensions.ToScryRequest(query));
        foreach (var (now, then) in renamed)
        {
            json = json.Replace(now, then, StringComparison.Ordinal);
        }

        var request = JsonNode.Parse(json)!;
        request["stamp"] = Releases.Stamp(1);
        return request;
    }

    static async Task<string> Answer(Desk desk, JsonNode request)
    {
        using var response = await desk.Http.PostAsync(ApiHost.QueryRoute, Json(request));
        var body = await response.Content.ReadAsStringAsync();
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(body);

        // Without the server's stamp, which moves with every change to the model and is not what
        // these are about.
        var answer = JsonNode.Parse(body)!.AsObject();
        answer.Remove("stamp");
        return answer.ToJsonString();
    }

    static StringContent Json(JsonNode request) =>
        new(request.ToJsonString(), Encoding.UTF8, "application/json");
}
