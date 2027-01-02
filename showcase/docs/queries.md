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

    if (filter.Region is { } region)
    {
        claims = claims.Where(_ => _.RegionId == region);
    }

    if (filter.Channel is { } channel)
    {
        claims = claims.Where(_ => _.Channel == channel);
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
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L76-L129' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardFilter' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L139-L157' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoard' title='Start of snippet'>anchor</a></sup>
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
    var asking = new Asking(client);
    var page = asking.For("Claims", query.Board(filter)).ToPageAsync(size, cancel);
    var total = asking.For("Claims", query.Matching(filter)).CountAsync(cancel);
    await asking.SendAsync(cancel);
    return new(await page, await total);
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L167-L181' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardStart' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each page after the first is a query by itself, and small enough that the client sends it as a `GET` with the query in the address:

<!-- snippet: brindleBoardMore -->
<a id='snippet-brindleBoardMore'></a>
```cs
public static async Task<ScryPage<WorkboardRow>> MoreOfBoard(
    this ScryQuery query,
    BoardFilter filter,
    string cursor,
    int size = PageSize,
    Cancel cancel = default)
{
    using (Purpose.Of("Claims"))
    {
        return await query
            .Board(filter)
            .ToPageAsync(size, cursor, cancel);
    }
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Workboard.cs#L184-L199' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardMore' title='Start of snippet'>anchor</a></sup>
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
            moved = false;
            Watch(filter);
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
        if (listing != board)
        {
            // Begun again, or narrowed, while this waited its turn. The rows are the new board's.
            return await More(request);
        }

        while (board.Rows.Count < wanted &&
               board.Cursor is { } cursor)
        {
            // Given up on between pages and never during one. The list changes its mind as it opens
            // and as it is scrolled, and whatever it wants next starts with this same page: one
            // stopped part way would only be asked for again.
            cancel.ThrowIfCancellationRequested();
            var size = Math.Clamp(wanted - board.Rows.Count, PageSize, WorkboardQueries.LongestPage);
            board.Add(await Query.MoreOfBoard(board.Filter, cursor, size));
        }
    }
    catch (Exception exception) when (
        listing != board &&
        exception is ScryRequestException or ScryPermissionException)
    {
        // More of a board that is no longer the one on screen. What became of it is nobody's concern.
        return new([], 0);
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
        if (exception.Code == ScryErrorCode.InvalidCursor &&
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
<sup><a href='/showcase/Brindle.Web/Pages/Workboard.razor.cs#L155-L268' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleWorkboardPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Four things about it were learned from the running app, and each is now held by a test or a comment where it is decided.

**The list is told the true count.** Telling it only how many rows had been read so far made the scrollbar grow as it was dragged, and dragging it to the foot of a board of several hundred left the table blank. The count from the opening batch is how long the list is. It can be a little out by the time the foot is reached, since claims come and go, so once the last page is in, the rows themselves say.

**A long jump is a few long pages.** A cursor only goes forward, so reaching row 400 means reading the rows before it. A cursor says where a page starts and nothing about how long it is, so the page that closes a gap is as long as the gap, up to the 200 rows the server allows any page to be. Dragging to the foot of a 458-claim board is three requests, and stepping past the last row read is one of 25.

**One request at a time.** The list asks again before the last answer is back when it is scrolled fast. Each page starts where the one before it ended, so the page holds them to a queue.

**A page asked for is seen through.** On a screen tall enough to want rows of the second page, the list asks for them as it opens, measures itself, gives that up, and asks again. Handing its token to the request made the browser abandon the first and send a second for the same rows, on every visit. Those rows are wanted either way, so the list is let go between pages and never during one.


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
<sup><a href='/showcase/Brindle.Tests/Pages/WorkboardPageTests.cs#L216-L248' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLostCursor' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Tests/Pages/WorkboardPageTests.cs#L47-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardPages' title='Start of snippet'>anchor</a></sup>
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
    string[] top = [$"GET {Routes.Query}/batch"];
    await Assert.That(asked).IsEquivalentTo(top);
    await Assert.That(await rows.CountAsync()).IsLessThan(WorkboardQueries.PageSize);

    // Scrolled to the end, where the rows of the next page would be. That asks for them, once,
    // by cursor: a single query, and not the batch that opened the board.
    await page.Locator("[data-testid='board']").EvaluateAsync("_ => _.scrollTop = _.scrollHeight");
    var last = (await (await Topology.As("marcus")).Query.Board(new(Stage: Stage.All)).Take(200).ToListAsync())[^1];
    await Assertions.Expect(rows.Last).ToContainTextAsync(last.Number);

    string[] both = [$"GET {Routes.Query}/batch", $"GET {Routes.Query}"];
    await Assert.That(asked).IsEquivalentTo(both, CollectionOrdering.Matching);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L12-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardScroll' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On a screen taller than a page, with the server put as far away as a deployed one is, the next page is still asked for once:

<!-- snippet: brindleBoardTall -->
<a id='snippet-brindleBoardTall'></a>
```cs
[Test]
public async Task AScreenTallerThanAPageAsksOnceForTheNext()
{
    // Tall enough to want rows of a second page, and not so tall that the whole board is in view:
    // a list that can see its own end has nothing to measure twice.
    var page = await SignedIn("marcus");
    await page.SetViewportSizeAsync(Desktop.Width, 1000);
    await page.Locator("[data-testid='stage-all']").ClickAsync();
    await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync(new Regex("^\\d+ claims$"));
    await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
    await DashboardLoaded(page);

    var asked = Requests(page);
    var abandoned = new ConcurrentQueue<string>();
    page.RequestFailed += (_, request) => abandoned.Enqueue($"{request.Method} {request.Failure}");

    // As far away as a server is. One on this machine answers before the list has measured itself.
    await page.RouteAsync(
        _ => new Uri(_).AbsolutePath == Routes.Query,
        async route =>
        {
            await Task.Delay(500);
            await route.ContinueAsync();
        });
    await page.Locator(".rail-link", hasText: "Workboard").ClickAsync();

    // More rows in view than the first page brought. The list asks for them as it opens, and again
    // a moment later when it has measured itself, giving up on what it asked the first time.
    var read = page.Locator("[data-testid='workboard'] .row a");
    await Assertions.Expect(read.Nth(WorkboardQueries.PageSize)).ToBeAttachedAsync();
    await Assertions.Expect(page.Locator("[data-testid='workboard'] .row-wait")).ToHaveCountAsync(0);

    // The page of rows is wanted either way, so it is asked for once and seen through.
    string[] both = [$"GET {Routes.Query}/batch", $"GET {Routes.Query}"];
    await Assert.That(asked).IsEquivalentTo(both, CollectionOrdering.Matching);
    await Assert.That(abandoned).IsEmpty();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L44-L82' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBoardTall' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Model/ClaimsContext.cs#L103-L114' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchivedFilter' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L131-L153' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleArchiveJourney' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## A claim

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.Claim.verified.png" border="1" alt="A claim's page as a supervisor reads it: the claim and its figures across the top, then notes, documents, payments and repair work, with the customer, the policy and the other people involved down the side">

A claim's page is the claim, what its caller may do to it, its policy, its customer, and up to seven lists: notes, documents, payments, repair work, and the three kinds of other people. Eleven queries, and one request for them. Each is written as it would be alone, and [a batch](/docs/batching.md) carries them. The batch here is `Asking`, Brindle's thin wrapper over `client.Batch()`, which also notes in the browser which part of the page each query is for, so that [the Lens](lens.md#which-part-a-query-was-for) can say; nothing of that is sent:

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
    // The one value no cache may keep, asked for by itself so that the rest of the file can be.
    var identity = Identity();

    // One batch, in which each query says which part of the page it is for.
    var asking = new Asking(client);

    // Each terminal hands back a task and sends nothing. The batch is the request, and every
    // task completes when it comes back.
    var claim = asking.For("The claim", Past(query.ClaimById(id))).SingleOrDefaultAsync(cancel);
    var actions = asking.For("Actions", Past(query.ActionsOn(id))).SingleOrDefaultAsync(cancel);
    var policy = asking.For("Customer and policy", Past(query.PolicyOf(id))).SingleOrDefaultAsync(cancel);
    var customer = asking.For("Customer and policy", Past(query.CustomerOf(id))).SingleOrDefaultAsync(cancel);
    var notes = Asked(ClaimParts.Notes, "Notes", query.NotesOn(id));
    var documents = Asked(ClaimParts.Documents, "Documents", query.DocumentsOn(id));
    var payments = Asked(ClaimParts.Payments, "Payments", query.PaymentsOn(id));
    var jobs = Asked(ClaimParts.Jobs, "Repair work", query.JobsOn(id));
    var thirdParties = Asked(ClaimParts.People, "Other people", query.ThirdPartiesOn(id));
    var witnesses = Asked(ClaimParts.People, "Other people", query.WitnessesOn(id));
    var claimants = Asked(ClaimParts.People, "Other people", query.ClaimantsOn(id));

    await Task.WhenAll(identity, asking.SendAsync(cancel));

    if (await claim is not { } detail)
    {
        return null;
    }

    return new(
        detail,
        await actions,
        await policy,
        await customer,
        await identity,
        await notes,
        await documents,
        await payments,
        await jobs,
        await thirdParties,
        await witnesses,
        await claimants);

    // A part nobody asked for is not in the batch at all, and reads as empty.
    async Task<IReadOnlyList<T>> Asked<T>(ClaimParts part, string name, IQueryable<T> rows)
    {
        if (!parts.HasFlag(part))
        {
            return [];
        }

        return await asking.For(name, Past(rows).Take(most)).ToListAsync(cancel);
    }

    async Task<CustomerIdentity?> Identity()
    {
        if (!parts.HasFlag(ClaimParts.Identity))
        {
            return null;
        }

        using (Purpose.Of("Customer and policy"))
        {
            return await Past(query.IdentityOf(id)).SingleOrDefaultAsync(cancel);
        }
    }

    // An archived claim's notes, payments and the rest are hidden by the same filter as the
    // claim, so the whole file is read past it or none is.
    IQueryable<T> Past<T>(IQueryable<T> rows) =>
        archive ? rows.IgnoreQueryFilters() : rows;
}
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L310-L389' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimFile' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That call is the whole of what the page fetches:

<!-- snippet: brindleClaimPage -->
<a id='snippet-brindleClaimPage'></a>
```cs
protected override async Task OnParametersSetAsync()
{
    loaded = false;
    file = null;
    shown = null;
    draft.Form = null;
    waiting = null;
    sending.Clear();
    await Read();
    loaded = true;

    // The link that led here went with the page it was on. What was opened is read out first.
    next = ["h1"];
    Watch();
}

async Task Read()
{
    now = Clock.GetUtcNow();
    error = null;
    frozen = Client.ReadOnly ?? frozen;
    try
    {
        // The whole page, in one round trip. A caller who may read the archive asks past the
        // filter that hides an archived claim, so a link to one opens it.
        file = await Client.ReadClaimFile(Query, Id, Parts, Query.Commands.CanReadArchive);
    }
    catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException)
    {
        error = Format.Failure(exception);
    }
}
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L152-L185' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimPage' title='Start of snippet'>anchor</a></sup>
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
                holder.BankAccount));
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L188-L211' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRootedQueries' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The customer is found with [a join](/docs/querying.md#joins), since the claim is two steps away and Scry refuses a subquery inside a subquery. Each side of a join is narrowed by its own row policy before the two are matched, so a customer the caller may not read is not found by way of a policy they may.


### One value asked for apart

A twelfth query goes at the same moment as the batch and not in it. It reads one value, the customer's national identifier:

<!-- snippet: brindleIdentityOf -->
<a id='snippet-brindleIdentityOf'></a>
```cs
public static IQueryable<CustomerIdentity> IdentityOf(this ScryQuery query, int claim) =>
    query
        .Policy
        .Where(_ => _.Claims.Any(made => made.Id == claim))
        .Select(_ => new CustomerIdentity(_.Policyholder!.NationalId));
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L217-L223' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleIdentityOf' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The model marks that member [`[Sensitive]`](/docs/annotations.md#sensitive): it is never sent in a URL, and an answer with it in is one no cache may keep. A batch is one answer, kept or not as a whole ([Kept by the client](#once-changed)). In the batch, that one value would have kept the whole file out of the browser's cache for everyone who opens a claim, and most of them are not shown it. Apart, it is sent each time and kept nowhere, and the rest of the file is kept:

<!-- snippet: brindleSensitiveApart -->
<a id='snippet-brindleSensitiveApart'></a>
```cs
[Test]
public async Task AClaimOpenedAgainIsConfirmedButForTheValueNoCacheKeeps()
{
    await using var app = await BrindleApp.Start("CachingClaim");
    Stories.Remember(app);
    var desk = await app.As("dana", new());
    var claim = Stories.Kitchen(app);

    var first = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All);
    desk.Traffic.Clear();
    var second = await desk.Scry.ReadClaimFile(desk.Query, claim, ClaimParts.All);

    // Dana is shown the national identifier. It is in an answer of its own, sent in full each
    // time and kept nowhere, and the eleven queries of the rest of the file are one 304: the
    // photos' previews among them, which come as bytes beside the JSON and are kept with it.
    var statuses = desk.Traffic.Statuses.Order();
    await Assert.That(statuses).IsEquivalentTo([200, 304], CollectionOrdering.Matching);
    await Assert.That(second!.Identity!.NationalId).IsNotNull();
    await Assert.That(second.Identity).IsEqualTo(first!.Identity);
    await Assert.That(second.Documents.Count(_ => _.Thumbnail is {Length: > 0})).IsGreaterThan(0);

    // Asked as the page asks it, to read what a cache is told of each.
    using var identity = await desk.Http.GetAsync(
        $"{ApiHost.QueryRoute}?{QueryUrl.Parameter}={QueryUrl.Encode(desk.Query.IdentityOf(claim).ToScryRequest())}");
    await Assert.That(identity.Headers.CacheControl!.NoStore).IsTrue();
    await Assert.That(identity.Headers.ETag).IsNull();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CachingTests.cs#L135-L163' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSensitiveApart' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A repair firm's page has no row for it, and does not ask.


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
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L271-L279' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOfType' title='Start of snippet'>anchor</a></sup>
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
        "Policyholder" => ClaimParts.Documents | ClaimParts.Payments | ClaimParts.Jobs | ClaimParts.Identity,
        _ => ClaimParts.All
    };
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L138-L148' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimParts' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That is economy, and it protects nothing. A firm that asked for the notes would be sent none: `HostileClientTests` asks for them as the firm, directly and through a claim it may read. Each query in a batch answers for itself, through its own source's policy, so nothing is reached by being asked for beside a claim.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimAsTheFirm.verified.png" border="1" alt="The roof claim as the firm re-tiling it reads it: the claim, its photographs and quote, the firm's own job, the customer's name and address, and the policy's number and cover. Its own quote is the only amount on the page">


### Held to one round trip

Three tests hold the cost, each at a different distance from the page.

The call the page makes, counted at the API:

<!-- snippet: brindleOneRoundTrip -->
<a id='snippet-brindleOneRoundTrip'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Tests/Api/ClaimFileTests.cs#L9-L42' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOneRoundTrip' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page itself, rendered in bUnit, as a supervisor, a customer and a repair firm:

<!-- snippet: brindlePageBudget -->
<a id='snippet-brindlePageBudget'></a>
```cs
[Test]
[Arguments("marcus", 11, 2)]
[Arguments("harriet", 7, 2)]
[Arguments("tomas", 6, 1)]
public async Task ThePageIsOneRoundTripWhoeverOpensIt(string login, int queries, int requests)
{
    var app = await SharedApp.Instance;
    await using var context = await PageHost.SignedIn(login);

    await Open(context, Stories.Roof(app));

    // A page with less on it asks for less, and still asks once. Beside the batch goes the one
    // value no cache may keep, where the page has a place for it: a firm's has none.
    var sent = context.Services.GetRequiredService<Traffic>().Requests;
    await Assert.That(sent.Count).IsEqualTo(requests);
    await Assert.That(sent[^1].Batch.Count).IsEqualTo(queries);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/ClaimPageTests.cs#L34-L52' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePageBudget' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And the real app in a browser, counted by the browser:

<!-- snippet: brindleBrowserRoundTrip -->
<a id='snippet-brindleBrowserRoundTrip'></a>
```cs
[Test]
public async Task TheBrowserReadsTheWholePageInOneRoundTrip()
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

    // A supervisor's page is eleven queries: the claim, what may be done to it, its policy, its
    // customer, four parts of its file and three kinds of other people. The network saw one
    // request for them. The other, sent at the same moment, is for the one value no cache may
    // keep, which would otherwise have kept all of this out of the browser's.
    string[] expected = [$"GET {Routes.Query}", $"GET {Routes.Query}/batch"];
    await Assert.That(asked).IsEquivalentTo(expected);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/ClaimPageTests.cs#L31-L56' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserRoundTrip' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A query added to the page moves the counts in the second, and another made outside the batch fails all three.


## Documents

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimPhoto.verified.png" border="1" alt="A claim with the Lens on and a photo open: the documents list shows a small preview beside the photo and an icon beside the report, and under the list the photo itself, a drawing of a house with a scorched patch, with Save and Close beside its name">

A claim's files are a photo of the damage, a repairer's quote, an assessor's report. A list of them wants to say what each is and show a small preview of a photo. It does not want the files: a page that lists six photos should not download six photos. The model says so with two attributes on two columns:

<!-- snippet: brindleDocumentModel -->
<a id='snippet-brindleDocumentModel'></a>
```cs
/// <summary>
/// The file itself. No query reads it: a row comes back with a handle, and the bytes are fetched
/// by the row's key when somebody opens the file. The server says who may, and what the file is
/// served as, since one column holds pictures and pages alike.
/// </summary>
[Attachment]
public byte[]? Content { get; set; }

/// <summary>
/// A small preview of a photo, drawn in lists. Read with the row like any other member, and
/// sent beside the JSON as the bytes it is.
/// </summary>
[BinaryTransfer]
public byte[]? Thumbnail { get; set; }
```
<sup><a href='/showcase/Brindle.Model/Entities/ClaimDocument.cs#L38-L53' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDocumentModel' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The seed's files are made by the seed: a drawing for a photo and a one-page PDF for anything else, each a file that opens. They are kilobytes where a real one is megabytes, and everything below is the same at either size.


### What a list carries

<!-- snippet: brindleDocumentListing -->
<a id='snippet-brindleDocumentListing'></a>
```cs
[Test]
public async Task AListCarriesAPreviewOfEachPhotoAndNoFile()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");

    var documents = await desk.Query.DocumentsOn(Stories.Kitchen(app)).ToListAsync();

    // One request, however many files there are and whatever they weigh.
    await Assert.That(desk.Traffic.Requests.Select(_ => _.Path)).IsEquivalentTo([ApiHost.QueryRoute]);

    // The photo's preview came with its row, as the bytes of a picture. A report has none.
    var photo = documents.Single(_ => _.Kind == DocumentKind.Photo);
    var report = documents.Single(_ => _.Kind == DocumentKind.AssessorReport);
    await Assert.That(photo.Thumbnail!.Take(4)).IsEquivalentTo(png, CollectionOrdering.Matching);
    await Assert.That(photo.Thumbnail!.Length).IsLessThan(2_000);
    await Assert.That(report.Thumbnail).IsNull();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DocumentTests.cs#L13-L32' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDocumentListing' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The preview is a member like any other and is read with its row. What `[BinaryTransfer]` changes is how it travels: as a part of its own beside the JSON, in the bytes it is, where a `byte[]` otherwise goes as base64 text a third longer. The generated type is `byte[]` either way.

The file is not read at all. Its member is generated as a `ScryAttachment`, a handle holding the source, the member and the row's key, and a query can do nothing with it but carry it.


### Opening one

<!-- snippet: brindleOpenDocument -->
<a id='snippet-brindleOpenDocument'></a>
```cs
// The list said what the file is and carried a handle to it. This is the first time its bytes
// are asked for, by this row's key, and the server decides again whether this caller is handed
// them: the handle is no permission, and the answer may have changed since the list was read.
async Task Open(DocumentRow document)
{
    if (opening is not null)
    {
        return;
    }

    opening = document.Id;
    fileError = null;
    try
    {
        await using var stream = await document.File.OpenAsync();
        if (stream is null)
        {
            fileError = $"{document.FileName} has nothing in it.";
            return;
        }

        var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var bytes = buffer.ToArray();
        if (document.Kind == DocumentKind.Photo)
        {
            await ShownChanged.InvokeAsync(new(document, bytes));
        }
        else
        {
            await Save(document, bytes);
        }
    }
    catch (ScryRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
    {
        // Refused, removed and never there are one answer, so the page cannot say which.
        fileError = $"{document.FileName} is not available to you.";
    }
    finally
    {
        opening = null;
    }
}
```
<sup><a href='/showcase/Brindle.Web/Claims/DocumentsPanel.razor.cs#L28-L72' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOpenDocument' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A photo is drawn in the page and anything else is handed to the browser to save:

<!-- snippet: brindleDocumentPage -->
<a id='snippet-brindleDocumentPage'></a>
```cs
[Test]
public async Task APhotoIsFetchedWhenItIsLookedAtAndNotBefore()
{
    var app = await SharedApp.Instance;
    await using var context = await PageHost.SignedIn("marcus");
    var traffic = context.Services.GetRequiredService<Traffic>();

    var page = await Open(context, Stories.Kitchen(app));

    // The list drew the photo's preview from what came with the page's batch.
    await Assert.That(page.FindAll("img.file-thumb").Count).IsEqualTo(1);
    await Assert.That(traffic.Requests.Any(_ => _.Path.EndsWith("/attachment", StringComparison.Ordinal))).IsFalse();

    await page.Find("[data-testid='documents'] .file:has(img) [data-testid='file-open']").ClickAsync(new());
    await page.WaitForStateAsync(() => page.FindAll("[data-testid='photo']").Count == 1, TimeSpan.FromSeconds(20));

    // Looking at it was one request more, for that one file.
    await Assert.That(traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(
        [ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/batch", $"{ApiHost.QueryRoute}/attachment"],
        CollectionOrdering.Matching);
    await Assert.That(page.Find("[data-testid='photo'] img").GetAttribute("src")).StartsWith("data:image/png;base64,");
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/ClaimPageTests.cs#L116-L139' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDocumentPage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In a browser the saved file is the file:

<!-- snippet: brindleBrowserDownload -->
<a id='snippet-brindleBrowserDownload'></a>
```cs
[Test]
public async Task AReportIsFetchedWhenAskedForAndSavedAsWhatItIs()
{
    var page = await SignedIn("marcus");
    await OpenClaim(page, kitchen);
    var asked = new ConcurrentQueue<string>();
    page.Request += (_, request) =>
    {
        var path = new Uri(request.Url).AbsolutePath;
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            asked.Enqueue($"{request.Method} {path}");
        }
    };

    var download = await page.RunAndWaitForDownloadAsync(
        () => page.Locator("[data-testid='documents'] .file:not(:has(img)) [data-testid='file-open']").ClickAsync());

    // One request, for the one file, and the browser saved what came back under its own name.
    string[] expected = [$"POST {Routes.Query}/attachment"];
    await Assert.That(asked).IsEquivalentTo(expected);
    await Assert.That(download.SuggestedFilename).IsEqualTo("assessor-report-2.pdf");

    var saved = await File.ReadAllBytesAsync(await download.PathAsync());
    await Assert.That(Encoding.ASCII.GetString(saved, 0, 5)).IsEqualTo("%PDF-");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/ClaimPageTests.cs#L82-L109' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserDownload' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

One column holds pictures and pages alike, so the model declares no type for it and each fetch is served as the type its own row records:

<!-- snippet: brindleDocumentOpened -->
<a id='snippet-brindleDocumentOpened'></a>
```cs
[Test]
public async Task AFileIsFetchedWhenItIsOpenedAndIsWhatItsRowSays()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");
    var documents = await desk.Query.DocumentsOn(Stories.Kitchen(app)).ToListAsync();
    var photo = documents.Single(_ => _.Kind == DocumentKind.Photo);
    var report = documents.Single(_ => _.Kind == DocumentKind.AssessorReport);

    var picture = await Bytes(photo.File);
    var page = await Bytes(report.File);

    // Each open was a request of its own, to its own address.
    string[] paths = [ApiHost.QueryRoute, $"{ApiHost.QueryRoute}/attachment", $"{ApiHost.QueryRoute}/attachment"];
    await Assert.That(desk.Traffic.Requests.Select(_ => _.Path)).IsEquivalentTo(paths, CollectionOrdering.Matching);

    await Assert.That(picture.Take(4)).IsEquivalentTo(png, CollectionOrdering.Matching);
    await Assert.That(picture.LongLength).IsEqualTo(photo.Size);
    await Assert.That(Encoding.ASCII.GetString(page, 0, 5)).IsEqualTo("%PDF-");
    await Assert.That(page.LongLength).IsEqualTo(report.Size);

    // One column holds both, and each is served as the type its own row records.
    using var asPicture = await Fetch(desk.Http, photo.Id);
    using var asPage = await Fetch(desk.Http, report.Id);
    await Assert.That(asPicture.Content.Headers.ContentType!.MediaType).IsEqualTo("image/png");
    await Assert.That(asPage.Content.Headers.ContentType!.MediaType).IsEqualTo("application/pdf");

    // A download and never a page: a browser sent to this address saves what it is given.
    await Assert.That(asPicture.Content.Headers.ContentDisposition!.DispositionType).IsEqualTo("attachment");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DocumentTests.cs#L34-L65' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDocumentOpened' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Who is handed one

A file is fetched by its row's key, and a key can be guessed. Two things stand in the way, and both are asked on every fetch.

The first is the row policy. The fetch finds its row through the same narrowed source a query reads, so nobody is handed the file of a document they could not have listed. The second is a check that exists for attachments alone, and Scry refuses to start a server that has a file and no such check:

<!-- snippet: brindleAttachmentPolicy -->
<a id='snippet-brindleAttachmentPolicy'></a>
```cs
sealed class DocumentFetchPolicy :
    IAttachmentPolicy<ClaimDocument>
{
    public bool Authorize(ScryAttachmentContext context)
    {
        var caller = context.Services.GetRequiredService<CurrentCaller>().Value;
        if (caller.Kind == CallerKind.Nobody ||
            context.KeyValues is not [int id])
        {
            return false;
        }

        var supplier = caller.Kind == CallerKind.Supplier ? caller.Id : 0;
        var document = context.Db
            .Set<ClaimDocument>()
            .Where(_ => _.Id == id)
            .Select(_ => new
            {
                _.ContentType,
                Working = _.Claim!.Jobs.Any(job =>
                    job.SupplierId == supplier &&
                    job.Status != JobStatus.Completed &&
                    job.Status != JobStatus.Cancelled)
            })
            .SingleOrDefault();
        if (document is null)
        {
            return false;
        }

        // One column holds pictures and pages alike, so the model declares no type for it and each
        // file is served as the type its row records. Read on a refusal too, so that refusing
        // takes as long as a file that is not there.
        context.ContentType = document.ContentType;
        return caller.Kind != CallerKind.Supplier || document.Working;
    }
}
```
<sup><a href='/showcase/Brindle.Server/Policies/DocumentFetchPolicy.cs#L12-L50' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAttachmentPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The rule it adds is one a row policy could not: a firm goes on *listing* the photos of a job it has finished, and is no longer *handed* them.

<!-- snippet: brindleDocumentFinishedJob -->
<a id='snippet-brindleDocumentFinishedJob'></a>
```cs
[Test]
public async Task AFirmIsNotHandedTheFilesOfAJobItHasFinished()
{
    await using var app = await BrindleApp.Start("DocumentsFinished");
    var roof = Stories.Roof(app);
    var firm = await app.As("tomas");
    var listed = await firm.Query.DocumentsOn(roof).ToListAsync();
    var photo = listed.First(_ => _.Kind == DocumentKind.Photo);

    // Working on the roof, it is handed the photo of it.
    await Assert.That((await Bytes(photo.File)).Length).IsGreaterThan(0);

    await using (var context = app.NewContext())
    {
        var job = context.RepairJobs.Single(_ => _.ClaimId == roof);
        job.Status = JobStatus.Completed;
        await context.SaveChangesAsync();
    }

    // The job done, the list is what it was: the firm's record of the work. The handle it
    // holds is the same handle, and it opens nothing.
    var after = await firm.Query.DocumentsOn(roof).ToListAsync();
    await Assert.That(after.Count).IsEqualTo(listed.Count);

    var refused = await Assert.ThrowsAsync<ScryRequestException>(() => Bytes(photo.File));
    await Assert.That(refused!.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DocumentTests.cs#L99-L127' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDocumentFinishedJob' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A refusal, a document hidden by the row policy and a key that was never issued are one answer, a `404` with nothing in it, so the address cannot be used to find out which documents exist. Every file on two claims, asked for by key as each persona:

<!-- snippet: DocumentTests.WhoIsHandedWhichFile.verified.txt -->
<a id='snippet-DocumentTests.WhoIsHandedWhichFile.verified.txt'></a>
```txt
[
  {
    Login: priya,
    Title: Claims adjuster, North,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: marcus,
    Title: Supervisor,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: dana,
    Title: Fraud analyst,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: felix,
    Title: Finance,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: olive,
    Title: Privacy officer,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: sam,
    Title: Operations,
    Handed: {
      kitchen/assessor-report-2.pdf: 200,
      kitchen/damage-1.png: 200,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: tomas,
    Title: Reyes Roofing,
    Handed: {
      kitchen/assessor-report-2.pdf: 404,
      kitchen/damage-1.png: 404,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  },
  {
    Login: harriet,
    Title: Policyholder,
    Handed: {
      kitchen/assessor-report-2.pdf: 404,
      kitchen/damage-1.png: 404,
      roof/damage-1.png: 200,
      roof/damage-2.png: 200,
      roof/repair-quote-3.pdf: 200
    }
  }
]
```
<sup><a href='/showcase/Brindle.Tests/Api/DocumentTests.WhoIsHandedWhichFile.verified.txt#L1-L90' title='Snippet source file'>snippet source</a> | <a href='#snippet-DocumentTests.WhoIsHandedWhichFile.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The check is given the key before the row is read, and is synchronous. `DocumentFetchPolicy` needs the row's type and the state of a job, so it reads them itself in one statement, and reads them on a refusal as well so that a refusal takes as long as a file that is not there.


### What it does not do

- **Cache.** A fetch carries no tag and is never a `304`: every open is a request, decided afresh. That is the point of it, and the price.
- **Upload.** Reading only. Scry sends a file with a command ([Files](../../docs/commands.md#files)), and no command here carries one yet.
- **Stream to the page.** The staff app reads a file whole before drawing or saving it, which suits files of this size. `OpenAsync` returns a stream, and a client with somewhere to put one need not hold the file in memory.


## The dashboard

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.Dashboard.verified.png" border="1" alt="The dashboard as a supervisor: four figures across the top, open claims by region and by type of loss drawn as bars, payments by stage, four declared catastrophes, and the six latest notes and payments">

What the desk has open and where it stands, for staff. No claim comes to the browser to be counted: every figure on the page is worked out by the database, over the rows the caller may read, and sent as a number. An adjuster's dashboard is their region's, from the same request as a supervisor's.

It is ten queries over five sources, and each part of the page is there for a different reason.


### Four numbers

The figures across the top are queries that end in an aggregate, `CountAsync` three times and `SumAsync` once. Each comes back as one value.

The reserve is [masked](security.md#which-values) from everyone outside Brindle. A masked value reads as null, and a sum passes over a null, so the sum of a figure a caller is not shown is nought: what a caller with no claims at all is answered. A total cannot be used to learn what the rows would not say.


### A view

The regions are a database view, `RegionWorkload`, opted in to the model like a table:

<!-- snippet: brindleView -->
<a id='snippet-brindleView'></a>
```cs
public static IQueryable<RegionLoad> Workload(this ScryQuery query) =>
    query
        .RegionWorkload
        .OrderBy(_ => _.Region)
        .Select(_ => new RegionLoad(_.Region, _.Open, _.Unassigned, _.Reserve));
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L58-L64' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleView' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is a view and not a grouped query for one reason: it is written from the regions outward, so a region with nothing open still has its line. A query that grouped the claims would have no group for it. A view has no key and nothing can be written to it, and its [row policy](security.md#who-reads-what) narrows it like any other source: an adjuster is answered with one line.

The view once counted overdue claims too, by reading the server's clock, and [that was taken out](database.md#a-view-that-read-the-clock).


### Grouped

The kinds of loss are grouped on the server, with two counts and a sum for each group:

<!-- snippet: brindleGroupBy -->
<a id='snippet-brindleGroupBy'></a>
```cs
public static IQueryable<LossShare> OpenByLoss(this ScryQuery query, DateTimeOffset now) =>
    query
        .Open()
        .GroupBy(_ => _.LossType)
        .Select(_ => new LossShare(
            _.Key,
            _.Count(),
            _.Count(claim => claim.DueAt < now),
            _.Sum(claim => claim.ClaimedAmount)));
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L73-L83' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleGroupBy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The second count is of the claims in the group that are late. The moment they are late by is the caller's and travels as a value in the request, so the database is never asked what time it is, and the same question at the same moment has the same answer wherever it is asked from. A test pins that moment, and so does a screenshot.

A grouped answer has no order a query can ask for, since its rows are no longer rows of the source. The page's order, most claims first, is made in the browser from the six groups that came back.

A group can be keyed on two things, one of them read through a navigation:

<!-- snippet: brindleGroupByTwo -->
<a id='snippet-brindleGroupByTwo'></a>
```cs
public static IQueryable<Exposure> OpenByRegionAndLoss(this ScryQuery query) =>
    query
        .Open()
        .GroupBy(_ => new {Region = _.Region!.Code, _.LossType})
        .Select(_ => new Exposure(_.Key.Region, _.Key.LossType, _.Count()));
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L93-L99' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleGroupByTwo' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Rows that are in no table

The declared catastrophes come from an industry feed. The model marks the type `[QueryablePoco]` and the server hands Scry its rows, held in memory. The query is written like any other and is checked against the same allow-list:

<!-- snippet: brindlePoco -->
<a id='snippet-brindlePoco'></a>
```cs
public static IQueryable<Catastrophe> Catastrophes(this ScryQuery query) =>
    query
        .CatastropheEvent
        .OrderByDescending(_ => _.DeclaredOn)
        .Select(_ => new Catastrophe(_.Code, _.Name, _.LossType, _.DeclaredOn, _.RegionCode));
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L105-L111' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindlePoco' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Beside each catastrophe is how many claims of its kind its region has open, which the page reads off the grouped answer above. The feed says nothing about a person or a claim and has no policy. What it is read beside does: an adjuster in the North sees the feed entire and a count for the North alone.


### Two sources as one list

The latest on the desk is the newest notes and the newest payments together. The two sources have nothing in common but that each row is something that happened to a claim at a moment, so each side is cut to its newest few, given the one shape, and the two are put end to end:

<!-- snippet: brindleConcat -->
<a id='snippet-brindleConcat'></a>
```cs
public static IQueryable<DeskEvent> Latest(this ScryQuery query) =>
    query
        .ClaimNote
        .OrderByDescending(_ => _.WrittenAt)
        .Take(Newest)
        .Select(_ => new DeskEvent(_.ClaimId, _.Claim!.Number, _.WrittenAt, _.Text))
        .Concat(
            query
                .Payment
                .OrderByDescending(_ => _.ProposedAt)
                .Take(Newest)
                .Select(_ => new DeskEvent(_.ClaimId, _.Claim!.Number, _.ProposedAt, "Payment proposed to " + _.Payee)));
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L122-L135' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleConcat' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each side is narrowed by its own row policy before the two are combined. A customer who sent this would be answered with payments and no notes, the desk's notes being closed to them.

Three things about it are worth knowing before reaching for one:

- A combined row does not say which side it came from. Here the payment side says so in its own text, which is built on the server from a member of the row.
- The combined list has no order, and none can be asked for. Each side is ordered and cut before it is projected, and the twelve rows that come back are put in order where they arrive.
- Each side's shape has to match the other's: the same names, in the same order, of the same types.

Where two lists are shown apart, two queries in the batch are the better tool, since each keeps its own shape. This is one list.


### One request

All ten go as one batch:

<!-- snippet: brindleDashboard -->
<a id='snippet-brindleDashboard'></a>
```cs
public static async Task<Dashboard> ReadDashboard(
    this ScryClient client,
    ScryQuery query,
    DateTimeOffset now,
    Cancel cancel = default)
{
    // To the minute. The moment is part of what is asked, and so of the address it is asked by:
    // to the second, no two visits would ask the same thing, and nothing kept of one would serve
    // the next. A promise is made in days.
    now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));

    // One batch. Each query says which part of the page it is for, which the Lens reads and
    // the server never sees.
    var asking = new Asking(client);

    // Four numbers. Each is a query that ends in an aggregate, so each comes back as one value.
    var open = asking.For("Headline", query.Open()).CountAsync(cancel);
    var overdue = asking.For("Headline", query.Open().Where(_ => _.DueAt < now)).CountAsync(cancel);
    var unassigned = asking.For("Headline", query.Open().Where(_ => _.AdjusterId == null)).CountAsync(cancel);
    var reserve = asking.For("Headline", query.Open()).SumAsync(_ => _.Reserve, cancel);

    var regions = asking.For("Regions", query.Workload()).ToListAsync(cancel);
    var losses = asking.For("Kinds of loss", query.OpenByLoss(now)).ToListAsync(cancel);
    var payments = asking.For("Payments", query.PaymentsByStatus()).ToListAsync(cancel);
    var catastrophes = asking.For("Catastrophes", query.Catastrophes()).ToListAsync(cancel);
    var exposures = asking.For("Catastrophes", query.OpenByRegionAndLoss()).ToListAsync(cancel);
    var latest = asking.For("Latest", query.Latest()).ToListAsync(cancel);

    await asking.SendAsync(cancel);

    return new(
        new(await open, await overdue, await unassigned, await reserve),
        await regions,

        // A grouped answer has no order the query can ask for, so the page's order is made here.
        [.. (await losses).OrderByDescending(_ => _.Claims).ThenBy(_ => _.Loss)],
        [.. (await payments).OrderBy(_ => _.Status)],
        await catastrophes,
        [.. (await exposures).OrderBy(_ => _.Region, StringComparer.Ordinal).ThenBy(_ => _.Loss)],
        Feed(await latest));
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Dashboard.cs#L139-L181' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboard' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Held, like every page, at three distances. The call, counted at the API:

<!-- snippet: brindleDashboardRoundTrip -->
<a id='snippet-brindleDashboardRoundTrip'></a>
```cs
[Test]
public async Task TheWholeDashboardIsOneRequest()
{
    var app = await SharedApp.Instance;
    var desk = await app.As("marcus");

    await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);

    // Ten queries over five sources, one of them not a table at all, and one round trip.
    var sent = desk.Traffic.Requests.Single();
    string[] expected =
    [
        "Claim", "Claim", "Claim", "Claim",
        "RegionWorkload", "Claim", "Payment", "CatastropheEvent", "Claim", "ClaimNote"
    ];
    await Assert.That(sent.Path).IsEqualTo($"{ApiHost.QueryRoute}/batch");
    await Assert.That(sent.Batch).IsEquivalentTo(expected, CollectionOrdering.Matching);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DashboardTests.cs#L29-L48' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboardRoundTrip' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The page in bUnit:

<!-- snippet: brindleDashboardBudget -->
<a id='snippet-brindleDashboardBudget'></a>
```cs
[Test]
public async Task TheWholePageIsOneRoundTrip()
{
    await using var context = await PageHost.SignedIn("marcus");

    await Open(context);

    var sent = context.Services.GetRequiredService<Traffic>().Requests;
    await Assert.That(sent).HasSingleItem();
    await Assert.That(sent[0].Batch.Count).IsEqualTo(10);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/DashboardPageTests.cs#L19-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboardBudget' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

And the browser, through the gateway, where the headline is also checked against the workboard's own count:

<!-- snippet: brindleDashboardJourney -->
<a id='snippet-brindleDashboardJourney'></a>
```cs
[Test]
public async Task TheDashboardIsOneRequestAndItsFiguresAreTheBoards()
{
    var page = await SignedIn("marcus");
    var board = await page.Locator("[data-testid='board-count']").InnerTextAsync();
    var asked = new ConcurrentQueue<string>();
    page.Request += (_, request) =>
    {
        var path = new Uri(request.Url).AbsolutePath;
        if (path.StartsWith("/api/", StringComparison.Ordinal))
        {
            asked.Enqueue($"{request.Method} {path}");
        }
    };

    await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
    await DashboardLoaded(page);

    // Four figures, three breakdowns, a feed that is not a table and a list made of two
    // sources. The network saw one request.
    string[] expected = [$"GET {Routes.Query}/batch"];
    await Assert.That(asked).IsEquivalentTo(expected);

    // And the headline is the workboard's own count, reached another way.
    var open = await page.Locator("[data-testid='total-open']").InnerTextAsync();
    await Assert.That(board).IsEqualTo($"{open.Trim()} open");
    await Assertions.Expect(page.Locator("[data-testid='regions'] tbody tr")).ToHaveCountAsync(4);
    await Assertions.Expect(page.Locator("[data-testid='catastrophes'] .feed-item")).ToHaveCountAsync(4);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/DashboardTests.cs#L9-L39' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboardJourney' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Three ways to the same claims

The headline is four aggregates, the regions are a view written in SQL, and the kinds of loss are a grouped query. They are three routes to the same claims through the same policy, and a dashboard is only worth reading if they agree. One test adds them up against one another and against the workboard, for every desk:

<!-- snippet: brindleDashboardAgrees -->
<a id='snippet-brindleDashboardAgrees'></a>
```cs
[Test]
[MethodDataSource(nameof(Staff))]
public async Task EveryFigureIsTheSameClaimsCountedAnotherWay(string login)
{
    // The headline is four aggregates, the regions are a view written in SQL, and the kinds of
    // loss are a grouped query. Three ways to the same claims, narrowed by the same policy, and
    // they have to add up to one another for every desk.
    var app = await SharedApp.Instance;
    var desk = await app.As(login);

    var dashboard = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
    var board = await desk.Query.OpenClaims().Take(200).ToListAsync();

    await Assert.That(dashboard.Totals.Open).IsEqualTo(board.Count);
    await Assert.That(dashboard.Totals.Overdue).IsEqualTo(board.Count(_ => _.DueAt < Seed.ReferenceTime));
    await Assert.That(dashboard.Totals.Unassigned).IsEqualTo(board.Count(_ => _.Adjuster is null));
    await Assert.That(dashboard.Regions.Sum(_ => _.Open)).IsEqualTo(board.Count);
    await Assert.That(dashboard.Regions.Sum(_ => _.Unassigned)).IsEqualTo(dashboard.Totals.Unassigned);
    await Assert.That(dashboard.Regions.Sum(_ => _.Reserve)).IsEqualTo(dashboard.Totals.Reserve ?? 0);
    await Assert.That(dashboard.Losses.Sum(_ => _.Claims)).IsEqualTo(board.Count);
    await Assert.That(dashboard.Losses.Sum(_ => _.Overdue)).IsEqualTo(dashboard.Totals.Overdue);
    await Assert.That(dashboard.Losses.Sum(_ => _.Claimed)).IsEqualTo(board.Sum(_ => _.ClaimedAmount));
    await Assert.That(dashboard.Exposures.Sum(_ => _.Claims)).IsEqualTo(board.Count);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DashboardTests.cs#L50-L75' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboardAgrees' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`DashboardTests.TheDashboardAsEachDeskReadsIt` keeps the whole answer for a supervisor, an adjuster, finance and a repair firm as reviewed records beside the test.


### Who it is for

The page is offered to staff, and a repair firm or a customer who opens its address is told what it is for and nothing is asked on their behalf. That is the page's manners and no part of the security. The request is theirs to send all the same, and it is answered like any other:

<!-- snippet: brindleDashboardOutside -->
<a id='snippet-brindleDashboardOutside'></a>
```cs
[Test]
public async Task AskedFromOutsideTheDashboardIsOnlyTheCallersOwn()
{
    // The page is not offered to a repair firm or a customer. The request is theirs to send all
    // the same, and it is answered like any other: from the rows they may read. The workload
    // view is management information and has no line for them, the desk's notes are not theirs,
    // and the reserve is masked. A masked value reads as null and a sum skips a null, so the
    // sum of a figure nobody showed them is nought: the answer a caller with no claims gets.
    var app = await SharedApp.Instance;
    var firm = await app.As("tomas");
    var customer = await app.As("harriet");

    var asFirm = await firm.Scry.ReadDashboard(firm.Query, Seed.ReferenceTime);
    var asCustomer = await customer.Scry.ReadDashboard(customer.Query, Seed.ReferenceTime);

    await Assert.That(asFirm.Totals.Open).IsEqualTo(1);
    await Assert.That(asFirm.Totals.Reserve).IsEqualTo(0);
    await Assert.That(asFirm.Regions).IsEmpty();
    await Assert.That(asFirm.Payments).IsEmpty();
    await Assert.That(asFirm.Latest).IsEmpty();
    await Assert.That(asFirm.Losses.Single().Claimed).IsEqualTo(0);

    await Assert.That(asCustomer.Totals.Reserve).IsEqualTo(0);
    await Assert.That(asCustomer.Regions).IsEmpty();
    await Assert.That(asCustomer.Latest.All(_ => _.What.StartsWith("Payment proposed to ", StringComparison.Ordinal))).IsTrue();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DashboardTests.cs#L129-L156' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDashboardOutside' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The bars are drawn as SVG, each bar's length an attribute of the drawing. A length set with an inline style would be refused by the [content policy](security.md#what-a-browser-is-told) the page is served under.

## Reference data

The regions and the kinds of cover change a few times a year and are read on almost every page. They are asked for once in a session, and after that the server is asked only whether they have changed.

<!-- snippet: brindleReferenceQueries -->
<a id='snippet-brindleReferenceQueries'></a>
```cs
public static IQueryable<RegionRow> Regions(this ScryQuery query) =>
    query
        .Region
        .OrderBy(_ => _.Name)
        .Select(_ => new RegionRow(_.Id, _.Code, _.Name));

public static IQueryable<CoverRow> CoverTypes(this ScryQuery query) =>
    query
        .CoverType
        .OrderBy(_ => _.Name)
        .Select(_ => new CoverRow(_.Id, _.Code, _.Name, _.Availability));

/// <summary>The desk's promise for each stage still being worked, soonest first.</summary>
public static IQueryable<PromiseRow> Promises(this ScryQuery query) =>
    query
        .ServicePromise
        .OrderBy(_ => _.Days)
        .Select(_ => new PromiseRow(_.Stage, _.Days));
```
<sup><a href='/showcase/Brindle.Client/Queries/Reference.cs#L24-L43' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReferenceQueries' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Neither has a row policy, so the answer is the same for everyone who has signed in. Each is one query, and leaves a client as a URL: `GET /api/query?q=...`. That makes it something HTTP already knows how to keep.


### Once in a session

`ReferenceData` is one object for the life of the app, and it holds the task and not the rows, so two pages that want the regions at the same moment share one request:

<!-- snippet: brindleReferenceData -->
<a id='snippet-brindleReferenceData'></a>
```cs
public sealed class ReferenceData(ScryQuery query)
{
    Task<List<RegionRow>>? regions;
    Task<List<CoverRow>>? covers;
    Task<List<PromiseRow>>? promises;

    public async Task<IReadOnlyList<RegionRow>> Regions() =>
        await Once(ref regions, () => Asked(query.Regions()));

    public async Task<IReadOnlyList<CoverRow>> CoverTypes() =>
        await Once(ref covers, () => Asked(query.CoverTypes()));

    public async Task<IReadOnlyList<PromiseRow>> Promises() =>
        await Once(ref promises, () => Asked(query.Promises()));

    static async Task<List<T>> Asked<T>(IQueryable<T> rows)
    {
        using (Purpose.Of("Reference data"))
        {
            return await rows.ToListAsync();
        }
    }

    /// <summary>Drops what is held, so the next page to ask checks with the server.</summary>
    public void Forget()
    {
        regions = null;
        covers = null;
        promises = null;
    }

    // The task is what is kept, so two pages asking at once share one request. A request that
    // failed is not kept: the next to ask tries again.
    static Task<T> Once<T>(ref Task<T>? held, Func<Task<T>> ask)
    {
        if (held is null or {IsFaulted: true} or {IsCanceled: true})
        {
            held = ask();
        }

        return held;
    }
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Reference.cs#L56-L100' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleReferenceData' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The workboard's region filter and the dashboard's region names both read from it. A supervisor's sign-in fetches the regions with the session, so neither page asks.


### Once changed

What is read here is true of everything a page reads, and not of reference data alone. A page's batch is a URL too: `GET /api/query/batch?q=...`.

The server gives every answer to a URL a tag, and a client that sends the tag back is told `304 Not Modified` and sent no rows:

<!-- snippet: brindleNotModified -->
<a id='snippet-brindleNotModified'></a>
```cs
[Test]
public async Task ReferenceDataAskedAgainIsConfirmedAndNotSent()
{
    await using var app = await BrindleApp.Start("CachingRepeat");
    var cache = new AnswerCache();
    var desk = await app.As("priya", cache);

    var first = await desk.Query.Regions().ToListAsync();
    var second = await desk.Query.Regions().ToListAsync();

    // Both went to the server, as a URL. The first was answered with the rows and a tag, the
    // second with a status and nothing else, and the caller cannot tell them apart.
    int[] statuses = [200, 304];
    await Assert.That(desk.Traffic.Requests.Select(_ => _.Method)).IsEquivalentTo(["GET", "GET"]);
    await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
    await Assert.That(second).IsEquivalentTo(first, CollectionOrdering.Matching);
    await Assert.That(cache.Confirmed).IsEqualTo(1);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CachingTests.cs#L10-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleNotModified' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The tag is made from four things: the model's stamp, the query, who asked, and where the database's transaction log ended when the answer was read. `UseDeltaFreshness` in [what every host shares](architecture.md#what-every-host-shares) supplies the last. Reading it is one cheap statement that touches no table, and it means the server needs no list of which query reads which table: any committed write moves the log, and every tag issued before it stops matching.

That is the marker for a host that may read the server's state. One that may not reads the database's change tracking version in its place, which a write to any tracked table moves, and every table is tracked: [Database](database.md#from-localdb-to-sql-server) has why, and what the first deployment did before they were.

<!-- snippet: brindleModified -->
<a id='snippet-brindleModified'></a>
```cs
[Test]
public async Task AWriteAnywhereMeansTheNextAskIsAnsweredInFull()
{
    await using var app = await BrindleApp.Start("CachingWrite");
    var desk = await app.As("marcus", new());
    await desk.Query.Regions().ToListAsync();

    await using (var context = app.NewContext())
    {
        context.Regions.Add(
            new()
            {
                Code = "ISL",
                Name = "Islands"
            });
        await context.SaveChangesAsync();
    }

    var after = await desk.Query.Regions().ToListAsync();

    // No stale list: the marker moved with the write, so the tag the client held matched
    // nothing and the rows were sent again, the new one among them.
    int[] statuses = [200, 200];
    await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
    await Assert.That(after.Select(_ => _.Name)).Contains("Islands");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CachingTests.cs#L31-L58' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleModified' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That is coarse on purpose. A note added to a claim costs every client its next `304` on the regions, which nothing about the note changed. What is bought with that is that no answer is ever confirmed stale, with nothing to register and nothing to forget.

A page's batch is one address with one tag, so the whole page is confirmed by one answer. The dashboard is ten queries, and coming back to it runs none of them:

<!-- snippet: brindleBatchNotModified -->
<a id='snippet-brindleBatchNotModified'></a>
```cs
[Test]
public async Task APagesWholeBatchIsConfirmedAsOne()
{
    await using var app = await BrindleApp.Start("CachingBatch");
    var desk = await app.As("marcus", new());

    // The dashboard's ten queries, asked twice. They go as one address, so they have one tag,
    // and the second asking is answered with a status and nothing else. A few seconds on, it is
    // still the same question.
    var first = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime);
    var second = await desk.Scry.ReadDashboard(desk.Query, Seed.ReferenceTime.AddSeconds(20));

    int[] statuses = [200, 304];
    await Assert.That(desk.Traffic.Requests.Select(_ => _.Method)).IsEquivalentTo(["GET", "GET"]);
    await Assert.That(desk.Traffic.Statuses).IsEquivalentTo(statuses, CollectionOrdering.Matching);
    await Assert.That(second.Totals).IsEqualTo(first.Totals);
    await Assert.That(second.Losses).IsEquivalentTo(first.Losses, CollectionOrdering.Matching);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CachingTests.cs#L81-L100' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBatchNotModified' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Two things make that so, and a page that lacked either would look no different. Every query has to be the same query the next time, so the moment the dashboard counts late claims by is cut to the minute. And a page further down a list is asked for by the cursor the one before it came with, which Scry makes the same each time ([Paging](/docs/paging.md)).

In a browser nothing in the app does any of this. The response says `Cache-Control: private, no-cache`, the browser keeps it, and on the next visit sends the tag itself:

<!-- snippet: brindleBrowserNotModified -->
<a id='snippet-brindleBrowserNotModified'></a>
```cs
[Test]
public async Task ComingBackTheBrowserIsToldItsReferenceDataIsStillCurrent()
{
    var page = await SignedIn("marcus");
    var answers = new ConcurrentQueue<IResponse>();
    page.Response += (_, response) =>
    {
        if (new Uri(response.Url).AbsolutePath == Routes.Query)
        {
            answers.Enqueue(response);
        }
    };

    // The page again, as on any later visit. The regions are asked for with the sign-in, as a
    // URL, and the browser holds the answer it was given the first time.
    await page.ReloadAsync();
    await Loaded(page);

    // The browser made the request, and sent with it the tag of the answer it holds. Nothing
    // in the app did that: a query that is a URL is an ordinary cacheable GET.
    var answer = answers.Single();
    var sent = await answer.Request.AllHeadersAsync();
    await Assert.That(sent.ContainsKey("if-none-match")).IsTrue();

    // What the server says to that tag, asked directly with this sign-in's cookie: a status and
    // no rows. The browser shows the page the rows it kept, and reports the exchange as a 200.
    var asked = await page.Context.APIRequest.GetAsync(
        answer.Url,
        headers: new Dictionary<string, string>
        {
            ["If-None-Match"] = sent["if-none-match"]
        });
    await Assert.That(asked.Status).IsEqualTo(304);
    await Assert.That((await asked.BodyAsync()).Length).IsEqualTo(0);
    await Assertions.Expect(page.Locator("[data-testid='board-region'] option")).ToHaveCountAsync(5);
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L181-L218' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserNotModified' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A browser reports a revalidated response to the page, and to Playwright, as a `200` with the rows it kept. So the test reads the tag off the browser's own request and puts it to the server directly.

Going round the desk is where it counts. The dashboard, the workboard and the same claim, a second time:

<!-- snippet: brindleBrowserComesBack -->
<a id='snippet-brindleBrowserComesBack'></a>
```cs
[Test]
public async Task GoingBackToAPageAsksOnlyWhetherItHasChanged()
{
    // The databases these tests share are read and never written, so nothing moves the marker.
    var page = await SignedIn("marcus");
    var claim = page.Locator("[data-testid='workboard'] .row a").First;
    await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
    await DashboardLoaded(page);
    await page.Locator(".rail-link", hasText: "Workboard").ClickAsync();
    await claim.ClickAsync();
    await ClaimLoaded(page);

    var asked = new ConcurrentQueue<IRequest>();
    page.Request += (_, request) =>
    {
        if (new Uri(request.Url).AbsolutePath.StartsWith(Routes.Query, StringComparison.Ordinal))
        {
            asked.Enqueue(request);
        }
    };

    // Round again: the dashboard, the workboard and the same claim.
    await page.Locator("[data-testid='nav-dashboard']").ClickAsync();
    await DashboardLoaded(page);
    await page.Locator(".rail-link", hasText: "Workboard").ClickAsync();
    await claim.ClickAsync();
    await ClaimLoaded(page);

    // Each page is one address the browser has asked before, so it sent the tag of the answer it
    // holds. The one it holds nothing of is the customer's national identifier, which the server
    // lets nobody keep.
    var held = new List<string>();
    foreach (var request in asked)
    {
        var headers = await request.AllHeadersAsync();
        var path = new Uri(request.Url).AbsolutePath;
        if (!headers.TryGetValue("if-none-match", out var tag))
        {
            held.Add($"{path} in full");
            continue;
        }

        // What the server says to that tag, asked directly: the browser reports it as a 200.
        held.Add($"{path} {await Confirmed(page, request.Url, tag)}");
    }

    string[] expected =
    [
        $"{Routes.Query}/batch 304",
        $"{Routes.Query}/batch 304",
        $"{Routes.Query}/batch 304",
        $"{Routes.Query} in full"
    ];
    await Assert.That(held).IsEquivalentTo(expected).Because($"the browser asked {string.Join(", ", held)}");
}

// A node records a 304 from what it recorded the answer as, so it gives one only for an answer it
// has given itself. The gateway takes the two in turn, and the one that has not been asked this
// before answers it in full, once, under the same tag.
static async Task<int> Confirmed(IPage page, string url, string tag)
{
    for (var asked = 1;; asked++)
    {
        var answer = await page.Context.APIRequest.GetAsync(
            url,
            headers: new Dictionary<string, string> {["If-None-Match"] = tag});
        if (answer.Status != 200 ||
            asked == 10)
        {
            return answer.Status;
        }

        await Assert.That(answer.Headers["etag"]).IsEqualTo(tag);
    }
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/WorkboardTests.cs#L220-L296' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleBrowserComesBack' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A client with no browser under it has to keep the answers itself. The tests use a handler that does what a browser does, and any .NET client can:

<!-- snippet: brindleAnswerCacheHandler -->
<a id='snippet-brindleAnswerCacheHandler'></a>
```cs
public sealed class AnswerCacheHandler(AnswerCache cache) :
    DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        // Only what was asked by address has an answer that can be known again: a query, or a page's
        // whole batch of them. One too long for an address, a command and a sign-in are passed
        // straight through.
        if (request.Method != HttpMethod.Get ||
            request.RequestUri is not { } address ||
            !address.Query.StartsWith($"?{QueryUrl.Parameter}=", StringComparison.Ordinal))
        {
            return await base.SendAsync(request, cancel);
        }

        var key = address.ToString();
        var held = cache.Get(key);
        if (held is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", held.ETag);
        }

        var response = await base.SendAsync(request, cancel);

        if (response.StatusCode == HttpStatusCode.NotModified &&
            held is not null)
        {
            cache.Count(notModified: true);
            return Rebuilt(request, response, held, held.Stamp);
        }

        cache.Count(notModified: false);
        if (!response.IsSuccessStatusCode ||
            response.Headers.ETag?.ToString() is not { } tag ||
            response.Content.Headers.ContentType?.ToString() is not { } type)
        {
            // Nothing to keep: a refusal, or an answer the server would not have kept.
            return response;
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancel);
        var answer = new KeptAnswer(tag, body, type, Stamp(response));
        cache.Keep(key, answer);
        return Rebuilt(request, response, answer, null);
    }
```
<sup><a href='/showcase/Brindle.Client/AnswerCache.cs#L94-L140' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAnswerCacheHandler' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Whose answer it is

Most answers depend on who asked, and a browser profile outlives a sign-out. The tag carries the caller, so the next person to sign in on the same machine is confirmed nothing:

<!-- snippet: brindleCacheScope -->
<a id='snippet-brindleCacheScope'></a>
```cs
[Test]
public async Task OneCallersTagConfirmsNothingForAnother()
{
    // A browser profile outlives a sign-out. Whoever signs in next sends the tags the last
    // person was given, and must not be told that those answers are still current: they were
    // never theirs. The tag is made from who asked, so it matches for nobody else.
    await using var app = await BrindleApp.Start("CachingScope");
    var cache = new AnswerCache();
    var supervisor = await app.As("marcus", cache);
    var all = await supervisor.Query.OpenClaims().Take(200).ToListAsync();

    var adjuster = await app.As("priya", cache);
    var hers = await adjuster.Query.OpenClaims().Take(200).ToListAsync();

    await Assert.That(adjuster.Traffic.Statuses).IsEquivalentTo([200]);
    await Assert.That(hers.Count).IsLessThan(all.Count);
    await Assert.That(hers.All(_ => _.Region == "North")).IsTrue();
}
```
<sup><a href='/showcase/Brindle.Tests/Api/CachingTests.cs#L60-L79' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCacheScope' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry refuses to start with freshness on and no `CacheScope` where any source has a row policy or a mask, which is every Brindle host.

The caller is not all of it. A claim's row says what its caller may do, and during the month-end [freeze](commands.md) that is nothing. A node reads whether the desk is frozen at most once a second, so for up to a second after the freeze starts it answers as if it had not. The database's marker has moved by then, so that answer is tagged as current, and nothing would move the marker again. So what the node believes of the freeze is part of the scope too, and its next answer is a different one. `CachingTests.AFreezeIsNeverHiddenByAnAnswerMadeBeforeTheNodeHeardOfIt` holds it.


### What is never confirmed

- **An answer with the national identifier in it.** The model marks it `[Sensitive]`, and the server tells every cache to keep nothing. That is why it is [asked for apart](#one-value-asked-for-apart).
- **A query that is held open.** It is sent again when its answer moves, and not when somebody asks.
- **Anything, straight after a write.** By design.
- **An answer another node gave.** What is sent is [recorded](audit.md), a `304` included, and a node records one from what it recorded the answer as. So each node answers a page in full once before it confirms it. With two nodes, a page may be sent twice before it is confirmed, and is confirmed by either from then on.
- **The first few answers on a new database.** SQL Server makes statistics for a column the first time a query filters on it, and making them is a write. For its first minutes a new database moves its own log, and a tag issued then may not be confirmed. It stops once each column in use has been seen. The test template makes every column's statistics up front, since a test's database is always new: see [the database](scenario-tests.md#the-database).
- **Anything, on a database that writes about itself.** Query Store, and a database that records every read, each move the log with no change to a row. [Database](database.md#from-localdb-to-sql-server) says what to check.

| Test | Holds |
| --- | --- |
| `CachingTests.ReferenceDataAskedAgainIsConfirmedAndNotSent` | A repeat is a `304` |
| `CachingTests.AWriteAnywhereMeansTheNextAskIsAnsweredInFull` | A write is seen by the next request |
| `CachingTests.APagesWholeBatchIsConfirmedAsOne` | The dashboard come back to is one `304` |
| `CachingTests.ABoardComeBackToIsConfirmedPageByPage` | So is each page of a board, however far down it was read |
| `CachingTests.AClaimOpenedAgainIsConfirmedButForTheValueNoCacheKeeps` | So is a claim's file, and the national identifier is not kept |
| `CachingTests.OneCallersTagConfirmsNothingForAnother` | A tag is its caller's alone |
| `CachingTests.AFreezeIsNeverHiddenByAnAnswerMadeBeforeTheNodeHeardOfIt` | Nor does one outlive what a node did not know yet |
| `CachingTests.EveryAnswerToAUrlSaysWhoMayKeepIt` | `private, no-cache`, and a tag |
| `CachingTests.ReferenceDataIsAskedForOnceHoweverManyPagesWantIt` | One request a session, and a `304` after it is forgotten |
| `WorkboardTests.ComingBackTheBrowserIsToldItsReferenceDataIsStillCurrent` | The same through the gateway, two nodes and a real browser |
| `WorkboardTests.GoingBackToAPageAsksOnlyWhetherItHasChanged` | The same for the dashboard, the workboard and a claim |
