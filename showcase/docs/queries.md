# Queries

What each screen of the staff app asks the server, and what the asking costs.

Every query is a named method in `Brindle.Client/Queries`, an ordinary LINQ expression over the generated types. A page calls the method and so does the test of it, which makes the list of what Brindle asks one folder long. [Architecture](architecture.md#the-projects-and-what-may-reference-what) shows the workboard's, the first of them.

No query here says whose rows it wants, or which values its caller may read. The server decides both for each caller, and [Security](security.md) covers how.


## The workboard

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardSearch.verified.png" border="1" alt="The workboard as a supervisor, with roof typed into its search and the stage set to All: three claims, two of hail damage to a conservatory roof and one of roof tiles lifted in a gale">

The first page anyone sees, and the longest list in the app: every claim the caller may read, soonest promise first. A supervisor's runs to hundreds of rows. It is narrowed by what is typed, by stage, by what was lost, and for staff to the claims already late.


### What it is narrowed to

The filter is put together at runtime, one `Where` for each thing set, and is still one LINQ expression over the generated types by the time it is sent:

<!-- snippet: brindleBoardFilter -->
<a id='snippet-brindleBoardFilter'></a>
```cs
public static IQueryable<ClaimQueryModel> Matching(this ScryQuery query, BoardFilter filter)
{
    var claims = filter.Stage switch
    {
        Stage.Open => query.Claim.Where(_ =>
            _.Status == ClaimStatus.Lodged ||
            _.Status == ClaimStatus.Assessing ||
            _.Status == ClaimStatus.Approved),
        Stage.Closed => query.Claim.Where(_ =>
            _.Status == ClaimStatus.Declined ||
            _.Status == ClaimStatus.Settled ||
            _.Status == ClaimStatus.Withdrawn),

        // Past the model's filter, to the claims it hides. The server asks its own policy
        // whether this caller may, and answers 403 where not.
        Stage.Archived => query.Claim.IgnoreQueryFilters().Where(_ => _.Archived),
        _ => query.Claim
    };

    if (filter.Loss is { } loss)
    {
        claims = claims.Where(_ => _.LossType == loss);
    }

    if (filter.DueBefore is { } moment)
    {
        claims = claims.Where(_ => _.DueAt < moment);
    }

    // What was typed is a value in the request, never part of the query's text. The customer's
    // name is read through the policy, so a name the caller may not read matches nothing.
    var text = filter.Text.Trim();
    if (text.Length > 0)
    {
        claims = claims.Where(_ =>
            _.Number.Contains(text) ||
            _.Summary.Contains(text) ||
            _.Policy!.Policyholder!.Name.Contains(text));
    }

    return claims;
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L72-L115' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardFilter' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

What was typed travels as a value in the request. The server never reads it as part of a query, so nothing typed can change what is asked: `WorkboardTests.WhatIsTypedIsAValueAndNeverPartOfTheQuery` types a quote, a wildcard and a bracket, and each is searched for as the characters it is.

The search reads the customer's name two steps away from the claim, through sources with row policies of their own. A name the caller may not read matches nothing, and neither does a claim they may not read: an adjuster in the North who types the name on a claim in the South is told there is no such claim.


### An order a cursor can resume

<!-- snippet: brindleBoard -->
<a id='snippet-brindleBoard'></a>
```cs
public static IQueryable<WorkboardRow> Board(this ScryQuery query, BoardFilter filter) =>
    query
        .Matching(filter)
        .OrderBy(_ => _.DueAt)
        .ThenBy(_ => _.Id)
        .Select(_ => new WorkboardRow(
            _.Id,
            _.Number,
            _.Summary,
            _.LossType,
            _.Status,
            _.Policy!.Policyholder!.Name,
            _.Adjuster!.Name,
            _.Region!.Name,
            _.LodgedAt,
            _.DueAt,
            _.ClaimedAmount));
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L125-L143' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A board is read a page at a time, and the question is what "the next page" means. Counting rows off from the top is the obvious answer and the wrong one for a list this long: the database reads and throws away every row before the page asked for, and a claim that closes while someone scrolls shifts every row after it by one. Scry pages by [keyset](/docs/paging.md) instead. Each page comes with a cursor, and the next page is a seek to the row the last one ended on, as cheap for page forty as for page two.

The server hands back a cursor only for an order it can resume exactly, and two things about this query are what earn one:

 * Every `Where` comes before the `OrderBy`. The filter can then change between pages and the cursor still says where to carry on from.
 * The order is two members of the claim itself, neither of which is ever null and neither masked from anybody: the promise date, then the id to settle ties.

The second was not true of the first version of the model. A closed claim had no promise date, and an order over a member that may be null is one the server will not seek on. So every claim now keeps one, and [a migration](database.md#a-change-that-needs-the-rows-filled-in) filled in the claims already closed. `WorkboardTests.ABoardWalkedByCursorListsEveryClaimOnceAndInOrder` would fail on a board that fell back to counting:

<!-- snippet: brindleBoardWalk -->
<a id='snippet-brindleBoardWalk'></a>
```cs
[Test]
public async Task ABoardWalkedByCursorListsEveryClaimOnceAndInOrder()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");

    var start = await desk.Scry.StartBoard(desk.Query, everything, size: 7);
    var walked = start.Page.Items.ToList();
    var page = start.Page;
    while (page.HasMore)
    {
        // A page with more after it always says where they start. A null here would be the
        // server saying this order is not one it can resume, and the board falling back to
        // counting rows off from the top.
        await Assert.That(page.Cursor).IsNotNull();
        page = await desk.Query.MoreOfBoard(everything, page.Cursor!, size: 7);
        walked.AddRange(page.Items);
    }

    var asked = await desk.Query.Board(everything).Take(200).ToListAsync();

    await Assert.That(walked.Count).IsEqualTo(start.Total);
    await Assert.That(walked.Select(_ => _.Id)).IsEquivalentTo(asked.Select(_ => _.Id), CollectionOrdering.Matching);
    await Assert.That(walked.Count).IsGreaterThan(7 * 3);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/WorkboardTests.cs#L11-L37' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardWalk' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### The top, in one request

A page says whether there is more after it, and not how many rows there are in all. The count beside the heading is a query of its own, over the same filter, and the two go as [one request](/docs/batching.md):

<!-- snippet: brindleBoardStart -->
<a id='snippet-brindleBoardStart'></a>
```cs
public static async Task<BoardStart> StartBoard(
    this ScryClient client,
    ScryQuery query,
    BoardFilter filter,
    int size = PageSize,
    Cancel cancel = default)
{
    var batch = client.Batch();
    var page = query.Board(filter).InBatch(batch).ToPageAsync(size);
    var total = query.Matching(filter).InBatch(batch).CountAsync();
    await batch.SendAsync(cancel);
    return new(await page, await total);
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L153-L167' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardStart' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each page after the first is a query by itself, and small enough that the client sends it as a `GET` with the query in the address:

<!-- snippet: brindleBoardMore -->
<a id='snippet-brindleBoardMore'></a>
```cs
public static Task<ScryPage<WorkboardRow>> MoreOfBoard(
    this ScryQuery query,
    BoardFilter filter,
    string cursor,
    int size = PageSize,
    Cancel cancel = default) =>
    query
        .Board(filter)
        .ToPageAsync(size, cursor, cancel);
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L170-L180' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardMore' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### The page

The table is a Blazor `Virtualize`: it draws the rows in view and a few either side, and calls back for rows by index as it is scrolled. The page keeps what it has read and where the next page starts:

<!-- snippet: brindleWorkboardPage -->
<a id='snippet-brindleWorkboardPage'></a>
```cs
async Task Show(BoardFilter filter, bool restarted = false)
{
    Board.Filter = filter;
    var mine = ++asked;
    try
    {
        var start = await Client.StartBoard(Query, filter, PageSize);

        // Answers come back in whatever order the network likes. Only the last one asked for is shown.
        if (mine == asked)
        {
            listing = new(filter, start, restarted);
            error = null;
        }
    }
    catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
    {
        if (exception is ScryPermissionException)
        {
            // Refused for who is asking, on a board the page offered: what the page was told
            // this caller may do is out of date. Asked again, so the page stops offering it.
            await Client.RefreshCapabilitiesAsync();
        }

        if (mine == asked)
        {
            listing = null;
            error = Format.Failure(exception);
        }
    }
}

// What the list calls as it is scrolled: the rows from one index on. Rows already read are
// handed back as they are. The rest are read from where the last page ended, since a cursor
// only goes forward: a jump to the foot of a long board is read in a few long pages, and a
// step past the last row in one short one.
async ValueTask<ItemsProviderResult<WorkboardRow>> More(ItemsProviderRequest request)
{
    if (listing is not { } board)
    {
        return new([], 0);
    }

    var cancel = request.CancellationToken;
    var wanted = request.StartIndex + request.Count;
    await board.Gate.WaitAsync(cancel);
    try
    {
        while (board.Rows.Count < wanted &&
               board.Cursor is { } cursor)
        {
            var size = Math.Clamp(wanted - board.Rows.Count, PageSize, WorkboardQueries.LongestPage);
            board.Add(await Query.MoreOfBoard(board.Filter, cursor, size, cancel));
        }
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
    {
        // The list has scrolled on and no longer wants these rows. It lets a cancellation pass
        // where it carries the list's own token, and an HTTP client may throw one that does not.
        throw new OperationCanceledException(cancel);
    }
    catch (ScryRequestException exception)
    {
        // A cursor the server will not take is a place lost, and nothing else: the rows are all
        // still there, so the board starts again from its top. Once. A second refusal is shown.
        if (exception.Code == ScryErrorCode.Validation &&
            !board.Restarted)
        {
            await Show(board.Filter, restarted: true);
        }
        else
        {
            listing = null;
            error = exception.Message;
        }

        StateHasChanged();
        return new([], 0);
    }
    catch (ScryPermissionException exception)
    {
        listing = null;
        error = Format.Failure(exception);
        StateHasChanged();
        return new([], 0);
    }
    finally
    {
        board.Gate.Release();
    }

    return new(board.Rows.Skip(request.StartIndex).Take(request.Count), board.Reach);
}
```
<sup><a href='/showcase/Brindle.Web/Pages/Workboard.razor.cs#L124-L218' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkboardPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Three things about it were learned from the running app, and each is now held by a test or a comment where it is decided.

**The list is told the true count.** Telling it only how many rows had been read so far made the scrollbar grow as it was dragged, and dragging it to the foot of a board of several hundred left the table blank. The count from the opening batch is how long the list is. It can be a little out by the time the foot is reached, since claims come and go, so once the last page is in, the rows themselves say.

**A long jump is a few long pages.** A cursor only goes forward, so reaching row 400 means reading the rows before it. A cursor says where a page starts and nothing about how long it is, so the page that closes a gap is as long as the gap, up to the 200 rows the server allows any page to be. Dragging to the foot of a 458-claim board is three requests, and stepping past the last row read is one of 25.

**One request at a time.** The list asks again before the last answer is back when it is scrolled fast. Each page starts where the one before it ended, so the page holds them to a queue.


### A cursor the server no longer takes

A cursor is sealed by the server that issued it, and refused by one holding another key. [Every node is given the same key](architecture.md#the-key-the-nodes-share), so that does not happen between two nodes. It does happen when the key is changed, which a deployment is free to do.

The page treats a refused cursor as a place lost and nothing more. The rows are all still there, so it reads the board again from its top, once, and shows no error:

<!-- snippet: brindleLostCursor -->
<a id='snippet-brindleLostCursor'></a>
```cs
[Test]
public async Task ABoardWhoseCursorTheServerNoLongerTakesStartsAgain()
{
    // A server of this test's own, because its key is about to change under it: what a caller
    // sees when the node that sealed their cursor is replaced by one holding another key.
    await using var app = await BrindleApp.Start("LostCursor");
    await using var context = await PageHost.SignedIn("marcus", app: app);
    var traffic = context.Services.GetRequiredService<Traffic>();
    var options = app.Services.GetRequiredService<ScryOptions>();
    var changed = false;
    traffic.Before = request =>
    {
        // The first request for a second page finds the server no longer able to open its cursor.
        if (!changed &&
            request.RequestUri!.AbsolutePath == ApiHost.QueryRoute)
        {
            changed = true;
            options.CursorKey = RandomNumberGenerator.GetBytes(32);
        }
    };

    var page = await Open(context, size: 5);
    var total = Total(page);
    await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

    // Refused, begun again from the top, and read to the end under the new key. Nobody is shown
    // an error for it: every row is still there.
    string[] opening = [$"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute];
    await Assert.That(traffic.Requests.Take(4).Select(_ => _.Path)).IsEquivalentTo(opening, CollectionOrdering.Matching);
    await Assert.That(page.FindAll("[role='alert']")).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/WorkboardPageTests.cs#L187-L219' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLostCursor' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Held to its requests

The API's side: the top is one request of two queries, and a page after it one more.

<!-- snippet: brindleBoardRoundTrips -->
<a id='snippet-brindleBoardRoundTrips'></a>
```cs
[Test]
public async Task TheTopOfABoardIsOneRequestAndEachPageAfterItOneMore()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");

    var start = await desk.Scry.StartBoard(desk.Query, everything, size: 10);

    // The first page and the count of the whole board: two queries of the claims, one round trip.
    var top = desk.Traffic.Requests.Single();
    string[] expected = ["Claim", "Claim"];
    await Assert.That(top.Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
    await Assert.That(top.Batch).IsEquivalentTo(expected);

    await desk.Query.MoreOfBoard(everything, start.Page.Cursor!, size: 10);

    await Assert.That(desk.Traffic.Requests.Count).IsEqualTo(2);
    await Assert.That(desk.Traffic.Requests[1].Path).IsEqualTo(ApiHost.QueryRoute);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/WorkboardTests.cs#L39-L59' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardRoundTrips' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page in bUnit, where a list has no screen to fit and asks at once for every row it will ever hold:

<!-- snippet: brindleBoardPages -->
<a id='snippet-brindleBoardPages'></a>
```cs
[Test]
public async Task ABoardReadPastItsFirstPageAsksOnceForTheRowsItLacks()
{
    await using var context = await PageHost.SignedIn("marcus");

    var page = await Open(context, size: 5);
    var total = Total(page);
    await page.WaitForStateAsync(() => page.FindAll(".row").Count == total, patience);

    // The top of the board with its count, then one request by cursor for the rows after it:
    // as long a page as closes the gap, and never one for rows the board already holds.
    var sent = context.Services.GetRequiredService<Traffic>().Requests.Select(_ => _.Path);
    string[] expected = [$"{ApiHost.QueryRoute}/batch", ApiHost.QueryRoute];
    var numbers = page.FindAll(".row td.mono").Select(_ => _.TextContent).ToList();
    await Assert.That(total).IsGreaterThan(10);
    await Assert.That(sent).IsEquivalentTo(expected, CollectionOrdering.Matching);
    await Assert.That(numbers.Distinct().Count()).IsEqualTo(total);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/WorkboardPageTests.cs#L51-L70' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardPages' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And in a browser, which is the one place a row can be off the screen:

<!-- snippet: brindleBoardScroll -->
<a id='snippet-brindleBoardScroll'></a>
```cs
[Test]
public async Task TheNextPageIsAskedForWhenItIsScrolledToAndNoSooner()
{
    var page = await SignedIn("marcus");
    var asked = Requests(page);
    var rows = page.Locator("[data-testid='workboard'] .row");

    // Every claim the supervisor can read, open or closed: more than one page of them.
    await page.Locator("[data-testid='stage-all']").ClickAsync();
    await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync(new Regex("^\\d+ claims$"));
    await rows.First.WaitForAsync();
    var total = int.Parse((await page.Locator("[data-testid='board-count']").InnerTextAsync()).Split(' ')[0]);
    await Assert.That(total).IsGreaterThan(WorkboardQueries.PageSize);

    // The top of the board was one request, and the page holds the rows in view and a few
    // either side: not the board, and not even the page it was sent.
    string[] top = [$"POST {Routes.Query}/batch"];
    await Assert.That(asked).IsEquivalentTo(top);
    await Assert.That(await rows.CountAsync()).IsLessThan(WorkboardQueries.PageSize);

    // Scrolled to the end, where the rows of the next page would be. That asks for them, once,
    // by cursor: a single query, small enough to be sent as an address, and not the batch that
    // opened the board.
    await page.Locator("[data-testid='board']").EvaluateAsync("_ => _.scrollTop = _.scrollHeight");
    var last = (await (await Topology.As("marcus")).Query.Board(new(Stage: Stage.All)).Take(200).ToListAsync())[^1];
    await Assertions.Expect(rows.Last).ToContainTextAsync(last.Number);

    string[] both = [$"POST {Routes.Query}/batch", $"GET {Routes.Query}"];
    await Assert.That(asked).IsEquivalentTo(both, CollectionOrdering.Matching);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L15-L46' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardScroll' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The archive

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardArchive.verified.png" border="1" alt="The workboard as a supervisor with its fourth stage, Archive, chosen: seventeen archived claims from the year before, each settled, declined or withdrawn">

A claim closed for long enough is archived. It is not deleted and nobody is being kept from it. It is off every list, so that a board, a count and a search are of the work in hand. That is a rule of the data and the same for every caller, so it is the model's own [query filter](/docs/query-filters.md) and not a policy:

<!-- snippet: brindleArchivedFilter -->
<a id='snippet-brindleArchivedFilter'></a>
```cs
// Named, so that a query a supervisor sends can lift this one filter and nothing else.
claim.HasQueryFilter(ArchivedFilter, _ => !_.Archived);

// What hangs off a claim is archived with it. Under the same name, so that lifting the filter
// shows an archived claim whole and not as a claim with nothing on it.
builder.Entity<ClaimNote>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
builder.Entity<ClaimDocument>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
builder.Entity<Payment>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
builder.Entity<RepairJob>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
builder.Entity<Party>().HasQueryFilter(ArchivedFilter, _ => !_.Claim!.Archived);
```
<sup><a href='/showcase/Brindle.Model/ClaimsContext.cs#L76-L87' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchivedFilter' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Every query Brindle sends is answered without archived claims, and without anything filed under one, having said nothing about it.


### Reading past the filter

The people with a reason to look back can: a supervisor reviewing how a claim was handled, the fraud team looking for a pattern, the privacy officer answering someone who asked what Brindle holds about them. A query of theirs says so with `IgnoreQueryFilters()`, as an EF Core query would. On the workboard that is the fourth stage, and one line of [the filter](#what-it-is-narrowed-to):

```cs
Stage.Archived => query.Claim.IgnoreQueryFilters().Where(_ => _.Archived),
```

It applies to the whole query. An archived claim's notes, payments and repair work are hidden by the same filter under the same name, so a claim's page read past it is the whole file. The page asks past it whenever its caller may, which is what lets a link to an archived claim open: see `Past` in [the batch below](#a-claim).

A server lifts nothing until its host says so. Brindle's allows that one filter by name, and names who may ask:

<!-- snippet: brindleArchivePolicy -->
<a id='snippet-brindleArchivePolicy'></a>
```cs
sealed class ArchivePolicy :
    IQueryFilterPolicy,
    ICapabilityPolicy<ReadArchive>
{
    public bool Allow(ScryPolicyContext context) =>
        Refuse(context) is null;

    public string? Refuse(ScryPolicyContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        if (caller.ReadsArchive)
        {
            return null;
        }

        return "The archive is open to supervisors, the fraud team and the privacy officer.";
    }
}
```
<sup><a href='/showcase/Brindle.Server/Policies/ArchivePolicy.cs#L10-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchivePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Lifting the filter lifts no policy and no mask. The privacy officer reads the archive, and still reads no note carrying legal advice, archived or not: `ArchiveTests.ReadingPastTheFilterLiftsNoPolicy`.


### Whether to offer it

An adjuster's board has three stages and a supervisor's has four. The page does not work that out from a role. It reads a [capability](/docs/capabilities.md), which is something a caller may or may not do that is not a command:

<!-- snippet: brindleCapability -->
<a id='snippet-brindleCapability'></a>
```cs
[Capability]
public class ReadArchive;
```
<sup><a href='/showcase/Brindle.Model/Capabilities/ReadArchive.cs#L11-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCapability' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The class is all there is to it in the model. The server decides it with the policy above, the same class that decides the query, so a stage offered and a query refused cannot come apart. The client asks once, with the sign-in, and a page then reads the answer as a property:

```cs
Stage[] Stages => Query.Commands.CanReadArchive ? stagesWithArchive : stages;
```

That is advice to the page and enforces nothing. A caller without the archive who writes the query anyway is answered 403, and not with the claims the filter leaves, which would look like an archive with nothing in it.

One test asks both questions of every persona, and its snapshot is the reviewed record of who reads the archive:

<!-- snippet: brindleArchiveWho -->
<a id='snippet-brindleArchiveWho'></a>
```cs
[Test]
public async Task WhoMayReadTheArchive()
{
    // A line for each persona: what the capability tells their screen, and what the server does
    // when a query of theirs asks to read past the filter. The first is advice and the second
    // is the decision, and on every line here the two agree.
    var app = await SharedApp.Instance;
    var record = new Dictionary<string, object>();
    foreach (var login in everyone)
    {
        var desk = await app.As(login);
        await desk.Scry.Ready;

        string asked;
        try
        {
            var count = await desk.Query.Claim.IgnoreQueryFilters().Where(_ => _.Archived).CountAsync();
            asked = $"{count} archived claims";
        }
        catch (ScryPermissionException refused)
        {
            // What a 403 reaches a client as.
            asked = $"Refused. {refused.Message}";
        }

        record[login] = new
        {
            Can = desk.Query.Commands.CanReadArchive,
            WhyNot = desk.Query.Commands.WhyNotReadArchive,
            Asked = asked
        };
    }

    await Verify(record);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ArchiveTests.cs#L13-L49' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchiveWho' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: ArchiveTests.WhoMayReadTheArchive.verified.txt -->
<a id='snippet-ArchiveTests.WhoMayReadTheArchive.verified.txt'></a>
```txt
{
  dana: {
    Can: true,
    Asked: 17 archived claims
  },
  felix: {
    Can: false,
    WhyNot: The archive is open to supervisors, the fraud team and the privacy officer.,
    Asked: Refused. This caller may not lift the query filters.
  },
  harriet: {
    Can: false,
    WhyNot: The archive is open to supervisors, the fraud team and the privacy officer.,
    Asked: Refused. This caller may not lift the query filters.
  },
  marcus: {
    Can: true,
    Asked: 17 archived claims
  },
  olive: {
    Can: true,
    Asked: 17 archived claims
  },
  priya: {
    Can: false,
    WhyNot: The archive is open to supervisors, the fraud team and the privacy officer.,
    Asked: Refused. This caller may not lift the query filters.
  },
  sam: {
    Can: false,
    WhyNot: The archive is open to supervisors, the fraud team and the privacy officer.,
    Asked: Refused. This caller may not lift the query filters.
  },
  tomas: {
    Can: false,
    WhyNot: The archive is open to supervisors, the fraud team and the privacy officer.,
    Asked: Refused. This caller may not lift the query filters.
  }
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ArchiveTests.WhoMayReadTheArchive.verified.txt#L1-L39' title='Snippet source file'>snippet source</a> | <a href='#snippet-ArchiveTests.WhoMayReadTheArchive.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In a browser, from the board to an archived claim and back:

<!-- snippet: brindleArchiveJourney -->
<a id='snippet-brindleArchiveJourney'></a>
```cs
[Test]
public async Task TheArchiveOpensFromTheBoardAndAnArchivedClaimFromItsRow()
{
    var page = await SignedIn("marcus");

    await page.Locator("[data-testid='stage-archived']").ClickAsync();
    await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync(new Regex("^\\d+ archived$"));
    var first = page.Locator("[data-testid='workboard'] .row a").First;
    var number = await first.InnerTextAsync();

    await first.ClickAsync();
    await ClaimLoaded(page);

    // The claim's page asked past the filter too, or there would be no claim here.
    await Assertions.Expect(page.Locator("[data-testid='claim']")).ToContainTextAsync(number);
    await Assertions.Expect(page.Locator("[data-testid='archived']")).ToBeVisibleAsync();

    await page.Locator(".back").ClickAsync();

    await Assertions.Expect(page.Locator("[data-testid='stage-archived']")).ToHaveAttributeAsync("aria-pressed", "true");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L95-L117' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchiveJourney' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## A claim

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.Claim.verified.png" border="1" alt="A claim's page as a supervisor reads it: the claim and its figures across the top, then notes, documents, payments and repair work, with the customer, the policy and the other people involved down the side">

A claim's page is the claim, its policy, its customer, and up to seven lists: notes, documents, payments, repair work, and the three kinds of other people. Ten queries, and one request. Each is written as it would be alone, and [a batch](/docs/batching.md) carries them:

<!-- snippet: brindleClaimFile -->
<a id='snippet-brindleClaimFile'></a>
```cs
public static async Task<ClaimFile?> ReadClaimFile(
    this ScryClient client,
    ScryQuery query,
    int id,
    ClaimParts parts,
    bool archive = false,
    Cancel cancel = default)
{
    var batch = client.Batch();

    // Each terminal hands back a task and sends nothing. The batch is the request, and every
    // task completes when it comes back.
    var claim = Past(query.ClaimById(id)).InBatch(batch).SingleOrDefaultAsync();
    var policy = Past(query.PolicyOf(id)).InBatch(batch).SingleOrDefaultAsync();
    var customer = Past(query.CustomerOf(id)).InBatch(batch).SingleOrDefaultAsync();
    var notes = Asked(ClaimParts.Notes, query.NotesOn(id));
    var documents = Asked(ClaimParts.Documents, query.DocumentsOn(id));
    var payments = Asked(ClaimParts.Payments, query.PaymentsOn(id));
    var jobs = Asked(ClaimParts.Jobs, query.JobsOn(id));
    var thirdParties = Asked(ClaimParts.People, query.ThirdPartiesOn(id));
    var witnesses = Asked(ClaimParts.People, query.WitnessesOn(id));
    var claimants = Asked(ClaimParts.People, query.ClaimantsOn(id));

    await batch.SendAsync(cancel);

    if (await claim is not { } detail)
    {
        return null;
    }

    return new(
        detail,
        await policy,
        await customer,
        await notes,
        await documents,
        await payments,
        await jobs,
        await thirdParties,
        await witnesses,
        await claimants);

    // A part nobody asked for is not in the batch at all, and reads as empty.
    async Task<IReadOnlyList<T>> Asked<T>(ClaimParts part, IQueryable<T> rows)
    {
        if (!parts.HasFlag(part))
        {
            return [];
        }

        return await Past(rows).Take(most).InBatch(batch).ToListAsync();
    }

    // An archived claim's notes, payments and the rest are hidden by the same filter as the
    // claim, so the whole file is read past it or none is.
    IQueryable<T> Past<T>(IQueryable<T> rows) =>
        archive ? rows.IgnoreQueryFilters() : rows;
}
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L230-L289' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That call is the whole of what the page fetches:

<!-- snippet: brindleClaimPage -->
<a id='snippet-brindleClaimPage'></a>
```cs
protected override async Task OnParametersSetAsync()
{
    now = Clock.GetUtcNow();
    loaded = false;
    file = null;
    error = null;
    try
    {
        // The whole page, in one request. A caller who may read the archive asks past the
        // filter that hides an archived claim, so a link to one opens it.
        file = await Client.ReadClaimFile(Query, Id, Parts, Query.Commands.CanReadArchive);
    }
    catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
    {
        error = Format.Failure(exception);
    }

    loaded = true;
}
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L86-L106' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The claim comes back null where there is no such claim, and where there is one the caller may not read. The server gives one answer for both, and so does the page.


### Asked of its own source

The policy and the customer could be read off the claim, as `_.Policy.Policyholder.Name` and a dozen members like it. That is one query, and it reads well. It costs more than it looks. A step into a source with a row policy is read through that policy, and the server writes that once for every member read at the end of the path. A header that reads a dozen members that way is a dozen filtered lookups in one statement.

Asked of their own sources, each is one row, and each source's policy runs once:

<!-- snippet: brindleRootedQueries -->
<a id='snippet-brindleRootedQueries'></a>
```cs
public static IQueryable<PolicyDetail> PolicyOf(this ScryQuery query, int claim) =>
    query
        .Policy
        .Where(_ => _.Claims.Any(made => made.Id == claim))
        .Select(_ => new PolicyDetail(_.Number, _.CoverType!.Name, _.SumInsured, _.Excess));

public static IQueryable<CustomerDetail> CustomerOf(this ScryQuery query, int claim) =>
    query
        .Policyholder
        .Join(
            query.Policy.Where(_ => _.Claims.Any(made => made.Id == claim)),
            _ => _.Id,
            _ => _.PolicyholderId,
            (holder, policy) => new CustomerDetail(
                holder.Name,
                holder.Email,
                holder.Phone,
                holder.Address!.Line1,
                holder.Address!.Town,
                holder.Address!.Postcode,
                holder.DateOfBirth,
                holder.BankAccount,
                holder.NationalId));
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L128-L152' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRootedQueries' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The customer is found with [a join](/docs/querying.md#joins), since the claim is two steps away and Scry refuses a subquery inside a subquery. Each side of a join is narrowed by its own row policy before the two are matched, so a customer the caller may not read is not found by way of a policy they may.


### One table, three kinds

The other people in a claim are one table of three kinds: third parties, witnesses and claimants. Each kind is a source of its own. Narrowing to it with `OfType` is what puts its own members there to be named:

<!-- snippet: brindleOfType -->
<a id='snippet-brindleOfType'></a>
```cs
public static IQueryable<ThirdPartyRow> ThirdPartiesOn(this ScryQuery query, int claim) =>
    query
        .Party
        .Where(_ => _.ClaimId == claim)
        .OfType<ThirdPartyQueryModel>()
        .OrderBy(_ => _.Id)
        .Select(_ => new ThirdPartyRow(_.Id, _.Name, _.Phone, _.Insurer, _.VehicleRegistration));
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L196-L204' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOfType' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The row policy on `Party` covers all three, so asking for a kind by name is no way round it.


### What a screen has room for

The page asks for the parts its reader has a use for. A repair firm's screen has no place for the desk's notes, so the firm's page does not ask for them:

<!-- snippet: brindleClaimParts -->
<a id='snippet-brindleClaimParts'></a>
```cs
// What this caller's page has room for. It decides what is asked, and nothing about what is
// answered: a customer who asked for the notes would be sent none.
ClaimParts Parts =>
    Kind switch
    {
        "Supplier" => ClaimParts.Documents | ClaimParts.Jobs,
        "Policyholder" => ClaimParts.Documents | ClaimParts.Payments | ClaimParts.Jobs,
        _ => ClaimParts.All
    };
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L70-L80' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimParts' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That is economy, and it protects nothing. A firm that asked for the notes would be sent none: `HostileClientTests` asks for them as the firm, directly and through a claim it may read. Each query in a batch answers for itself, through its own source's policy, so nothing is reached by being asked for beside a claim.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimAsTheFirm.verified.png" border="1" alt="The roof claim as the firm re-tiling it reads it: the claim, its photographs and quote, the firm's own job, the customer's name and address, and the policy's number and cover. Its own quote is the only amount on the page">


### Held to one request

Three tests hold the cost, each at a different distance from the page.

The call the page makes, counted at the API:

<!-- snippet: brindleOneRoundTrip -->
<a id='snippet-brindleOneRoundTrip'></a>
```cs
[Test]
public async Task TheWholeFileIsOneRequest()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");

    var file = await desk.Scry.ReadClaimFile(desk.Query, Stories.Kitchen(app), ClaimParts.All);

    await Assert.That(file).IsNotNull();

    // One round trip, and in it the ten queries the page is made of: the claim, its policy and
    // its customer, four parts of its file, and the three kinds of other people.
    var sent = desk.Traffic.Requests;
    await Assert.That(sent).HasSingleItem();
    await Assert.That(sent[0].Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
    string[] expected =
    [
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
    await Assert.That(sent[0].Batch).IsEquivalentTo(expected);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ClaimFileTests.cs#L9-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOneRoundTrip' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page itself, rendered in bUnit, as a supervisor, a customer and a repair firm:

<!-- snippet: brindlePageBudget -->
<a id='snippet-brindlePageBudget'></a>
```cs
[Test]
[Arguments("marcus", 10)]
[Arguments("harriet", 6)]
[Arguments("tomas", 5)]
public async Task ThePageIsOneRoundTripWhoeverOpensIt(string login, int queries)
{
    var app = await SharedApp.Instance;
    await using var context = await PageHost.SignedIn(login);

    await Open(context, Stories.Roof(app));

    // A page with less on it asks for less, and still asks once.
    var sent = context.Services.GetRequiredService<Traffic>().Requests;
    await Assert.That(sent).HasSingleItem();
    await Assert.That(sent[0].Batch.Count).IsEqualTo(queries);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/ClaimPageTests.cs#L36-L53' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePageBudget' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And the real app in a browser, counted by the browser:

<!-- snippet: brindleBrowserRoundTrip -->
<a id='snippet-brindleBrowserRoundTrip'></a>
```cs
[Test]
public async Task TheBrowserSendsOneRequestForTheWholePage()
{
    var page = await SignedIn("marcus");
    var asked = new ConcurrentQueue<string>();
    page.Request += (_, request) =>
    {
        var path = new Uri(request.Url).AbsolutePath;
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            asked.Enqueue($"{request.Method} {path}");
        }
    };

    await OpenClaim(page, kitchen);
    await Assertions.Expect(page.Locator("[data-testid='notes'] .note")).ToHaveCountAsync(3);

    // A supervisor's page is ten queries: the claim, its policy, its customer, four parts of its
    // file and three kinds of other people. The network saw one request.
    string[] expected = [$"POST {Routes.Query}/batch"];
    await Assert.That(asked).IsEquivalentTo(expected);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/ClaimPageTests.cs#L31-L54' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserRoundTrip' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A query added to the page moves the counts in the second, and a query made outside the batch fails all three.
