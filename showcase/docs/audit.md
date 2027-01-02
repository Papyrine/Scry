# The record

Who was sent a customer's data, what they were sent, and how the privacy officer asks.

An insurer holds addresses, dates of birth, bank accounts and the story of the worst week of somebody's year. The person it is about may ask who has seen it, and so may a regulator, and "the access log shows a request to `/api/query`" is not an answer to either. Brindle keeps a record of every row and value it has sent: to whom, when, by which node, on whose behalf, and the bytes themselves. It is Scry's [disclosure audit](/docs/disclosure-audit.md), turned on in every host that answers a query.

The record is not a log. An answer is written to it before the answer is sent, and an answer the record does not take is not given. [Security](security.md) covers who may read what in the first place; this page is about proving afterwards what was read.


## What is recorded

Every answer that carries a row about a person or a claim: a query's rows, a page, a single figure, a file, a command's receipt, the capabilities a page was told. A batch is recorded as its queries. A live query is recorded each time it sends something new.

Each is recorded under the caller's sign-in name, with the node that answered, the sources and members the query read and what each was used for, the key of every row sent, and the content, kept once however many times it is sent.

<!-- snippet: brindleWhoWasSent -->
<a id='snippet-brindleWhoWasSent'></a>
```cs
[Test]
public async Task WhoWasSentTheKitchenFire()
{
    await using var app = await BrindleApp.Start("RecordReceivers");
    var kitchen = Stories.Kitchen(app);

    // Its adjuster opens the file, the fraud analyst reads one line of it, and a repair firm
    // with no job on it asks for every claim it may read.
    var priya = await app.As("priya");
    await priya.Scry.ReadClaimFile(priya.Query, kitchen, ClaimParts.All);
    var dana = await app.As("dana");
    await dana.Query.ClaimById(kitchen).FirstOrDefaultAsync();
    var tomas = await app.As("tomas");
    await tomas.Query.OpenClaims().ToListAsync();

    // The question a customer may put to an insurer, and a regulator will: who has seen this?
    var record = app.Services.GetRequiredService<IScryDisclosureReader>();
    var received = new List<ScryRowDisclosure>();
    await foreach (var row in record.ReceiversOf("Claim", [kitchen]))
    {
        received.Add(row);
    }

    // The firm asked, and was answered, and is not here: the row was never among what it was sent.
    string?[] callers = ["dana", "priya"];
    await Assert.That(received.Select(_ => _.Event.Caller).Distinct().Order()).IsEquivalentTo(callers);
    await Verify(
        received
            .Select(_ => new
            {
                _.Event.Caller,
                _.Event.Kind,
                _.Event.Source,
                _.Via,
                Versioned = _.Version is not null
            })
            .Distinct()
            .OrderBy(_ => _.Caller)
            .ThenBy(_ => _.Source)
            .ThenBy(_ => _.Via)
            .ThenBy(_ => _.Kind));
}
```
<sup><a href='/showcase/Brindle.Tests/Api/RecordTests.cs#L13-L56' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWhoWasSent' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The firm in that test asked for claims and was answered. It is not among those who received this one, because the row policies never sent it the row: the record is of what left, and not of what was asked for.

What was sent can be read back as it was sent:

<!-- snippet: brindleRecordedAnswer -->
<a id='snippet-brindleRecordedAnswer'></a>
```cs
[Test]
public async Task WhatACallerWasSentCanBeReadBackAsItWasSent()
{
    await using var app = await BrindleApp.Start("RecordReadBack");
    var roof = Stories.Roof(app);
    var desk = await app.As("harriet");

    var sent = await desk.Query.ClaimById(roof).FirstOrDefaultAsync();

    var record = app.Services.GetRequiredService<IScryDisclosureReader>();
    var entry = (await Received(app, "harriet")).Single();
    var answer = await record.Reconstruct(entry.Event.Id);

    // Not a log line saying that a claim was asked for: the bytes that were sent, which name
    // the customer's own claim and hold no reserve, since a customer is not shown one.
    var text = Encoding.UTF8.GetString(answer!.Units.Single().Content.Bytes.Span);
    await Assert.That(text).Contains(sent!.Number);
    await Assert.That(entry.Close!.Outcome).IsEqualTo(ScryDisclosureOutcome.Released);
    await Assert.That(answer.Units.Single().Entities.Select(_ => _.Source)).Contains("Claim");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/RecordTests.cs#L72-L93' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordedAnswer' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### What is left out

Not everything a server sends is about somebody.

<!-- snippet: brindleRecordScope -->
<a id='snippet-brindleRecordScope'></a>
```cs
static void Audit(ScryDisclosureOptions audit, IConfiguration configuration)
{
    Settings(audit, configuration);

    // Reference data, the same for everyone and about no one: an answer of nothing else is sent
    // as it would be with the audit off, and can be cached as it was.
    audit.Exclude<Region>();
    audit.Exclude<CoverType>();
    audit.Exclude<CatastropheEvent>();
    audit.Exclude<Freeze>();
    audit.Exclude<ServicePromise>();

    // A view has no key, and a row sent from one is recorded by what identifies it.
    audit.Key<RegionWorkload>(_ => _.Region);

    // Which version of a claim was sent: its row version, read beside its key and never sent.
    audit.Version<Claim>(_ => _.Version);

    // A node's own disk in front of the store, where a folder is named for it: an answer then
    // waits on a flush to that disk and not on the record's database.
    if (configuration[JournalSetting] is {Length: > 0} folder)
    {
        audit.UseJournal(folder);
    }
}
```
<sup><a href='/showcase/Brindle.Server/Record/BrindleRecord.cs#L180-L206' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Regions, cover types, the catastrophe feed and the freeze are the same for every caller. An answer of nothing but those is sent exactly as it was before the record existed, and can be kept by a browser as before. An answer that reads anything else is recorded whole, with a marker where an excluded value was.

A view has no key, so the workload view is recorded by the region each of its rows is for. A claim is recorded with its row version, read beside its key and never sent, so the record says which version of a claim somebody was shown.

### A copy that still stands

A query asked by URL is answered `304 Not Modified` while nothing has been written, and the browser shows its own copy again. The caller saw the rows a second time, so the record says so: a confirmation is written before the `304` is sent, with no content of its own. `RecordTests.BeingToldACopyStillStandsIsRecordedToo` holds it.

That is also why the record has a database of its own. The `304` depends on the claims database's change marker, which every write moves. A record kept beside the claims would move it with every answer, and no copy would ever be found to still stand.


## Where it is kept

<!-- snippet: brindleRecordStore -->
<a id='snippet-brindleRecordStore'></a>
```cs
options.UseSqlServerDisclosureAudit(
    Connection(configuration),
    _ => Kept(_, configuration),
    _ => Audit(_, configuration));
```
<sup><a href='/showcase/Brindle.Server/Record/BrindleRecord.cs#L142-L147' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordStore' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three stores, chosen by configuration:

| Store | Where | Chosen by |
| --- | --- | --- |
| SQL Server | A database of the record's own, named by `ConnectionStrings:BrindleRecord` | That connection string being set |
| Memory | The process, and gone with it. [Scenario 1](scenario-tests.md) | `Record:Store` set to `Memory` |
| None | Nothing is recorded | Neither, and only in Development |

A node outside Development with nowhere to record refuses to start:

<!-- snippet: brindleRecordRequired -->
<a id='snippet-brindleRecordRequired'></a>
```cs
[Test]
public async Task OutsideDevelopmentANodeWillNotStartWithNowhereToRecordWhatItSends()
{
    var builder = Builder("Production");
    builder.Configuration["Brindle:CursorKey"] = Convert.ToBase64String(new byte[32]);
    builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = null;

    var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Configure(builder));

    await Assert.That(refused!.Message).Contains("Nothing says where the record of what is sent is kept");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/StartupTests.cs#L60-L72' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordRequired' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In SQL Server the record is kept as a log is:

<!-- snippet: brindleRecordKept -->
<a id='snippet-brindleRecordKept'></a>
```cs
public static void Kept(ScrySqlServerDisclosureOptions store, IConfiguration configuration)
{
    // The migrator makes the tables, under a login that may. A node's login may only write rows.
    store.CreateTables = false;
    store.Clock = DeskClocks.From(configuration, TimeProvider.System);

    // Kept as a log is: a segment a month, and seven years of them, which is how long a claim's
    // file has to be kept. The oldest is then dropped whole.
    store.RollAfter = TimeSpan.FromDays(30);
    store.Keep = 84;
}
```
<sup><a href='/showcase/Brindle.Server/Record/BrindleRecord.cs#L166-L178' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordKept' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An answer is accepted into an outbox table in one short transaction, which is all a request waits for, and moved a moment later into the tables it is read from. The migrator makes those tables, as it makes everything else: a node is told not to, and so its login needs no right to. `Record:Journal` names a folder for a journal on the node's own disk in front of the store, for a deployment whose record database is far away or sometimes slow; [Scry's page](/docs/disclosure-audit.md) says what that buys and what it costs.

Both nodes write the one record:

<!-- snippet: brindleRecordAcrossNodes -->
<a id='snippet-brindleRecordAcrossNodes'></a>
```cs
[Test]
public async Task WhatEitherNodeSentIsInTheOneRecord()
{
    var pipe = await Claim("Burst pipe in loft flooded two bedrooms", 6_200);

    // One caller answered by each node, by going to it directly.
    var adjuster = await Topology.As("priya", Topology.Nodes[0].Url);
    await adjuster.Query.ClaimById(pipe).FirstOrDefaultAsync();
    var supervisor = await Topology.As("marcus", Topology.Nodes[1].Url);
    await supervisor.Query.ClaimById(pipe).FirstOrDefaultAsync();

    // Each answer was committed to the record's database before it was sent, by the node that
    // sent it. Read here past every host, as the audit host reads it.
    await Topology.RecordSettled();
    var received = new List<string>();
    await foreach (var row in Topology.Record().ReceiversOf("Claim", [pipe]))
    {
        received.Add($"{row.Event.Caller} from {row.Event.Node}");
    }

    await Assert.That(received.Order()).IsEquivalentTo(["marcus from node-b", "priya from node-a"]);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/RecordNodeTests.cs#L12-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordAcrossNodes' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

### The settings every host shares

<!-- snippet: brindleRecordSettings -->
<a id='snippet-brindleRecordSettings'></a>
```cs
public static void Settings(ScryDisclosureOptions audit, IConfiguration configuration)
{
    audit.Node = Node.Name(configuration);

    // Timed by the desk's clock, so a test that pins the desk pins the record with it.
    audit.Clock = DeskClocks.From(configuration, TimeProvider.System);

    // An address outlives the content it names: it is what is left of an erased value. Under a
    // key, nobody without the key can confirm a guess at what a short value was.
    if (configuration[KeySetting] is {Length: > 0} key)
    {
        audit.AddressKey = Convert.FromBase64String(key);
    }

    // What asked on the caller's behalf, where something did. Read from the sign-in, which for
    // an agent is the key it was issued, and never from anything the request says of itself.
    audit.Agent = _ => _.GetService<IHttpContextAccessor>()?.HttpContext?.User.FindFirst(AgentClaim)?.Value;
}
```
<sup><a href='/showcase/Brindle.Server/Record/BrindleRecord.cs#L88-L107' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRecordSettings' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Brindle:RecordKey` is 32 random bytes in base64, the same on every node and on the audit host. It makes each address in the record a keyed hash. An address is what stays when content is erased, and a plain hash of a short value, a status or a yes, can be confirmed by guessing at it. A deployment keeps the key as a secret and keeps it for as long as it keeps the record: content recorded under another key is not recognised as the same.


## Reading it back

The record is read through a host of its own, `Brindle.Audit`.

<!-- snippet: brindleAuditHost -->
<a id='snippet-brindleAuditHost'></a>
```cs
var builder = WebApplication.CreateBuilder(args);

// The sign-in every node shares, so that the cookie the staff app was given is read here too.
// No model and no Scry: this host answers no query. It reads the record the nodes keep.
builder.AddBrindleSignIn();
builder.AddBrindleRecordReader();
builder.AddBrindleHealth();
builder.AddBrindleTelemetry("brindle-audit");

var app = builder.Build();
app.UseNodeName();
app.UseHandOver(BrindleRecord.ExplorerRoute);
app.UseAuthentication();
app.UseAuthorization();
app.MapBrindleHealth();

// Who was sent a row, what a caller received, whether anyone was ever shown a member. Shut to
// everybody but the privacy officer, whose job the questions are, and each question asked here
// is itself written to the record before it is answered.
app.MapScryDisclosureExplorer(
    _ =>
    {
        _.Route = BrindleRecord.ExplorerRoute;
        _.EnableGuard = PrivacyOfficer;
        _.EnableExport = PrivacyOfficer;

        // Erasing what the record holds about a person, where the law says they may ask for it.
        // It cannot be taken back, and the record says who did it.
        _.EnableErase = PrivacyOfficer;
    });

await app.RunAsync();

static bool PrivacyOfficer(HttpContext context) =>
    context.RequestServices.GetRequiredService<CurrentCaller>().Value.Is(StaffRole.PrivacyOfficer);
```
<sup><a href='/showcase/Brindle.Audit/Program.cs#L5-L41' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAuditHost' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It has no model and answers no query. It shares the nodes' sign-in, reads the record's database, and serves Scry's disclosure explorer at `/audit`, which the gateway forwards to it. Being at the staff app's origin is what lets it read the cookies a node issued, and `/audit/?as=olive` is a link that opens it as her ([Several people in one browser](security.md#several-people-in-one-browser)); being a separate process is what lets a deployment put the record's reader somewhere the claims desk's nodes are not, with rights of its own.

Only the privacy officer is served it. Anyone else is answered `404`, as for an address with nothing at it. The staff app shows the privacy officer a link to it in the rail, and nobody else.

<img src="../Brindle.IntegrationTests/Browser/AuditJourneyTests.ThePrivacyOfficerAsksWhoWasSentAClaim.verified.png" border="1" alt="The record's explorer answering who received claim 43: one line, the fraud analyst, with the members of the claim that were sent, and under it a form to erase what was sent of the row">

<!-- snippet: brindleAuditInTheBrowser -->
<a id='snippet-brindleAuditInTheBrowser'></a>
```cs
[Test]
public async Task ThePrivacyOfficerAsksWhoWasSentAClaim()
{
    var burglary = await Recorded.Scalar<int>(
        "SELECT Id FROM Claims WHERE Summary = 'Jewellery and laptop stolen while away' AND ClaimedAmount = 23900");

    // An agent, working for the fraud analyst, reads the claim the screen flagged. With a query
    // the claim's own page has: these nodes answer no other.
    using (var agent = Topology.Agent(Recorded.Url))
    {
        var asked = new ScryQuery(ScryClient.ForHttp(agent, Routes.Query));
        await asked.ClaimById(burglary).SingleOrDefaultAsync();
    }

    await Recorded.RecordSettled();

    // The privacy officer signs in as anyone does, and opens the record at the question.
    var page = await Audit("olive", $"row?source=Claim&key={burglary}");
    var rows = page.Locator("[data-testid='row-table'] tbody tr");
    await Assertions.Expect(rows).ToHaveCountAsync(1, timeout: slow);
    await Assertions.Expect(rows).ToContainTextAsync("dana");

    // The row's version is the database's own counter, which is whatever the seed left it at.
    await Verify(await Capture(page, masked: "[data-testid='row-table'] tbody td:nth-child(5)"), "png");

    // And reads what was sent: the answer itself, as the bytes that left.
    await rows.Locator("[data-testid='open-event']").ClickAsync();
    await page.Locator("[data-testid='event-view']").WaitForAsync(timeout: slow);
    var answer = page.Locator("[data-testid='event-view']");
    await Assertions.Expect(answer).ToContainTextAsync("fraudScore");
    await Assertions.Expect(answer).ToContainTextAsync("claims-assistant");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/AuditJourneyTests.cs#L16-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAuditInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three questions are asked of it: who received a row, what a caller received between two dates, and whether a caller was ever sent a member. Each answer opens to the response as it was sent. Every question asked is itself written to the record before it is answered, so the record also says who has been reading the record.


## Erasing

A customer may ask for what is held about them to be erased, and where the law agrees the record has to forget too. Erasing removes the content of every answer that carried the row. That it was sent, to whom and when stays, and so does that it was erased, and by whom.

<!-- snippet: brindleErasure -->
<a id='snippet-brindleErasure'></a>
```cs
[Test]
public async Task ACustomerErasedFromTheRecordLeavesWhoWasSentThemAndNotWhatWasSent()
{
    await using var app = await BrindleApp.Start("RecordErasure");
    var roof = Stories.Roof(app);
    var desk = await app.As("priya");
    await desk.Query.CustomerOf(roof).FirstAsync();
    int customer;
    await using (var context = app.NewContext())
    {
        customer = context.Claims.Where(_ => _.Id == roof).Select(_ => _.Policy!.PolicyholderId).Single();
    }

    var services = app.Services;
    var erased = await services.GetRequiredService<IScryDisclosureEraser>().EraseAsync("Policyholder", [customer], "olive");

    // The record still says that Priya was sent this customer, and when. What she was sent is gone.
    var record = services.GetRequiredService<IScryDisclosureReader>();
    var entry = (await Received(app, "priya")).Single();
    var answer = await record.Reconstruct(entry.Event.Id);
    await Assert.That(erased.Units).IsGreaterThan(0);
    await Assert.That(answer!.Units.Single().Erased).IsTrue();
    await Assert.That(answer.Units.Single().Content.Held).IsFalse();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/RecordTests.cs#L113-L138' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleErasure' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It cannot be taken back. In the explorer the key is typed a second time before the button works, and only the privacy officer is offered it.


## A request log is something else

Every host also writes a line to its own log for each thing Scry was asked:

<!-- snippet: brindleRequestLog -->
<a id='snippet-brindleRequestLog'></a>
```cs
sealed partial class RequestLog(ILogger<RequestLog> log, IHttpContextAccessor http) :
    IScryAuditor
{
    public void Record(ScryAuditEntry entry)
    {
        if (!log.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var asked = entry switch
        {
            {Command: { } command} => $"command {command.Command}",
            {Attachment: { } attachment} => $"attachment {attachment.Root}.{attachment.Member}",
            {Request: { } request} => $"{(entry.Subscribed ? "live query" : "query")} on {request.Root}",
            {Batch: { } batch} => $"batch of {batch.Queries.Count}",
            _ => "request"
        };
        var user = http.HttpContext?.User;
        Asked(
            log,
            asked,
            user?.Identity?.Name ?? "nobody",
            user?.FindFirst(BrindleRecord.AgentClaim)?.Value,
            entry.Outcome,
            entry.Rows,
            entry.Duration.TotalMilliseconds,
            entry.Disclosure);
    }

    [LoggerMessage(
        LogLevel.Information,
        "Scry {Asked} by {Caller} (agent {Agent}): {Outcome}, {Rows} rows, {Milliseconds:0.0} ms, recorded as {Disclosure}")]
    static partial void Asked(
        ILogger log,
        string asked,
        string caller,
        string? agent,
        ScryQueryOutcome outcome,
        int? rows,
        double milliseconds,
        Guid? disclosure);
}
```
<sup><a href='/showcase/Brindle.Server/RequestLog.cs#L10-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRequestLog' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That is for whoever is watching a host run, and it holds no content. It names the record's entry for the same answer, so a line in a log can be followed to what was sent. [Architecture](architecture.md#telemetry) says where the log goes.


## Tests

| Test | Holds |
| --- | --- |
| `RecordTests.WhoWasSentTheKitchenFire` | A row's receivers are those it was sent to, and not those who asked |
| `RecordTests.AnAnswerOfReferenceDataAloneIsSentAsItWasAndNotRecorded` | What is left out |
| `RecordTests.WhatACallerWasSentCanBeReadBackAsItWasSent` | The content is the response's own bytes |
| `RecordTests.BeingToldACopyStillStandsIsRecordedToo` | A `304` is a showing |
| `RecordTests.ACustomerErasedFromTheRecordLeavesWhoWasSentThemAndNotWhatWasSent` | Erasure |
| `StartupTests.OutsideDevelopmentANodeWillNotStartWithNowhereToRecordWhatItSends` | No deployed node runs unrecorded |
| `RecordNodeTests.WhatEitherNodeSentIsInTheOneRecord` | Two processes, one record in SQL Server |
| `RecordNodeTests.TheRecordIsReadBackByThePrivacyOfficerAndNobodyElse` | The audit host behind the gateway, and its guard |
| `AuditJourneyTests.ThePrivacyOfficerAsksWhoWasSentAClaim` | The explorer in a browser, and the picture above |
| `AuditJourneyTests.TheStaffAppTakesThePrivacyOfficerToTheRecordAndOffersItToNobodyElse` | The link in the rail |
