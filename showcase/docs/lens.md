# The Lens

Brindle is a demonstration of Scry that looks like an application, which leaves a question on every screen: which part of this did Scry do? The Lens answers it in place. Turned on, it outlines each part of the screen that a query answered and names the features behind it. Turned off, which is how the app starts, it is not there at all.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.WorkboardWithTheLensOn.verified.png" border="1" alt="The workboard with the Lens on: the search, the filters and the table of claims are outlined and labelled Claims, with the chips Typed LINQ, Projection, Functions, Keyset paging, One round trip, Row policies, Masked values, Query filters and Capabilities">


The customer portal has a lighter one of its own, which lists what the page asked and no more: see [The customer portal](portal.md#the-lens). The rest of this page is the staff app's.


## Turning it on

- The **Lens** button in the top bar.
- A link: `?lens=1` on any address turns it on, and `?lens=0` off, as the button would.

The choice is remembered in the browser's local storage, so it survives a reload and a new sign-in. A browser that refuses storage still gets the Lens, and forgets it.


## What it shows

Each instrumented part of a page is a region. With the Lens on, a region is outlined, named, and carries a chip for each feature at work in it. Pointing at a chip, or reaching it by the keyboard, says in a sentence what that feature is doing for this part of the screen, and ends in a link to the page of Scry's documentation that covers it, which opens in a new tab.

A page is as many regions as it has parts that were asked for differently. A claim's page has seven:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.ClaimWithTheLensOn.verified.png" border="1" alt="A claim with the Lens on: the claim, its notes, documents, payments and repair work, the customer and policy, and the other people are each outlined and carry their own chips, among them One round trip, Joins, Masked values and Derived types">

And the dashboard has six, since no two parts of it were asked for the same way:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.DashboardWithTheLensOn.verified.png" border="1" alt="An adjuster's dashboard with the Lens on: the headline figures, the regions, the kinds of loss, the payments, the catastrophes and the latest are each outlined and carry their own chips, among them Aggregates, Database views, Grouping, Sources with no table and Set operations">


## Asking a part of the page

Every region has an Inspect button. It opens a panel beside the page that says what that part asked the server and what the server did about it:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.DashboardInspected.verified.png" border="1" alt="The dashboard with the Lens's panel open on its Regions part: the features at work there, that one request carried ten queries and one was for this part, the query written as LINQ, and the SQL the database was sent, which filters on the adjuster's own region">

From the top:

- **At work here** is each of the region's features, in the sentence its chip shows, with the same link to its documentation.
- **What it asked** is the most recent request that carried a query for this part: how it travelled (alone, or with others in a batch, and how many of them were for this part), the status, the size, which API node answered and how long it took.
- **The LINQ** is each of this part's queries, written back as C#.
- **On the wire** is the request itself, as JSON.
- **What the server ran** asks the server for the SQL that query becomes for the person signed in, on request.

The LINQ is not kept from the source. It is rendered from the bytes that were sent, by `ScryQueryRenderer.TryRender`, which writes a snippet that would translate back to the same request. That is why an enum reads as its number and a date as its ticks: the request says no more. It also has no spelling for a query that ends in an aggregate or a page, and none for one that compares a `[Sensitive]` member with a value, since that value is the secret. The panel says so for those and still shows the request.


### Which part a query was for

A request does not say which part of a page it is for, and the Lens does not make it say so. A page's queries are built through `Asking`, which is a batch that also remembers, in the browser, the part each query was added for:

<!-- snippet: brindleAsking -->
<a id='snippet-brindleAsking'></a>
```cs
public sealed class Asking(ScryClient client)
{
    readonly ScryBatch batch = client.Batch();
    readonly List<string> parts = [];

    /// <summary>
    /// Puts a query in the batch, for that part of the page. Whatever terminal follows hands back
    /// a task and sends nothing.
    /// </summary>
    public IQueryable<T> For<T>(string part, IQueryable<T> rows)
    {
        parts.Add(part);
        return rows.InBatch(batch);
    }

    /// <summary>One request, carrying every query put in so far.</summary>
    public async Task SendAsync(Cancel cancel = default)
    {
        using (Purpose.Of(parts))
        {
            await batch.SendAsync(cancel);
        }
    }
}
```
<sup><a href='/showcase/Brindle.Client/Queries/Asking.cs#L8-L33' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleAsking' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A named query uses it in place of a batch, and reads the same:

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

The parts are held in an `AsyncLocal` while the request is sent, and a handler under Scry's client reads them there as the request goes past. The same handler reads the queries back out of what was sent, so what the panel shows is what left, and it notes what the response said of itself:

<!-- snippet: brindleLensTap -->
<a id='snippet-brindleLensTap'></a>
```cs
protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
{
    var path = request.RequestUri!.AbsolutePath;
    // The mailbox stream is left out: it is one connection held open for as long as the app is,
    // not something a page asked, and its answers are the pending-work panel's to show. So is
    // a query held open, which is answered whenever its answer changes and not once.
    if (!path.StartsWith(Routes.Query, StringComparison.Ordinal) ||
        path.EndsWith("/subscribe", StringComparison.Ordinal) ||
        request.Method == HttpMethod.Get && path.EndsWith("/command/mailbox", StringComparison.Ordinal))
    {
        return await base.SendAsync(request, cancel);
    }

    // What each query is for was said by whoever built the request, in this process, and is
    // not in the request: the server is sent exactly what it would be sent with the Lens off.
    var command = await Sent(request, path, cancel);
    var queries = Commands(path) ? [] : await Read(request, path, Purpose.Parts, cancel);
    var id = log.NextId();
    var at = clock.GetUtcNow();
    var started = Stopwatch.GetTimestamp();
    var tagged = request.Headers.IfNoneMatch.Count > 0;
    try
    {
        var response = await base.SendAsync(request, cancel);
        log.Add(
            new(
                id,
                at,
                request.Method.Method,
                path,
                queries,
                (int)response.StatusCode,
                response.Content.Headers.ContentLength,
                Stopwatch.GetElapsedTime(started),
                response.Headers.TryGetValues("Brindle-Node", out var node) ? node.FirstOrDefault() : null,
                tagged,
                null)
            {
                Command = command,
                Encoding = response.Content.Headers.ContentEncoding.FirstOrDefault()
            });
        return response;
    }
    catch (Exception exception) when (exception is not OperationCanceledException)
    {
        var took = Stopwatch.GetElapsedTime(started);
        log.Add(
            new(id, at, request.Method.Method, path, queries, null, null, took, null, tagged, exception.Message)
            {
                Command = command
            });
        throw;
    }
}
```
<sup><a href='/showcase/Brindle.Web/Lens/LensLog.cs#L96-L151' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensTap' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The handler is in the pipeline whether the Lens is on or off, and keeps the last sixty requests in memory. It adds no header and changes no byte: `LensInspectorTests.WhatAPartIsForIsNotSent` reads the dashboard's request as it leaves, and finds no header of the Lens's and none of the parts' names in its body.


### What the server ran

The SQL comes from the server, which is the only place that knows it. The API maps one more endpoint, which validates a query, applies the caller's row policies and masks exactly as for an answer, and returns the SQL in place of running it:

<!-- snippet: brindleExplain -->
<a id='snippet-brindleExplain'></a>
```cs
public static void MapBrindleLens(this WebApplication app)
{
    if (!app.Configuration.GetValue("Brindle:Lens:Explain", app.Environment.IsDevelopment()))
    {
        return;
    }

    app
        .MapPost(
            ExplainRoute,
            async (HttpContext http, ScryProcessor processor) =>
            {
                QueryRequest? request;
                try
                {
                    request = await JsonSerializer.DeserializeAsync<QueryRequest>(http.Request.Body, ScryJson.Options, http.RequestAborted);
                }
                catch (JsonException)
                {
                    request = null;
                }

                if (request is null)
                {
                    return Results.BadRequest(new Explained(null, "That is not a query."));
                }

                try
                {
                    // Validated, narrowed by this caller's row policies and masked as for an
                    // answer, then read back as SQL in place of being run.
                    return Results.Ok(new Explained(processor.ToQueryString(request, http.RequestServices), null));
                }
                catch (ScryValidationException refused)
                {
                    return Results.Ok(new Explained(null, refused.Message));
                }
                catch (ScryPermissionException)
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }
            })
        .RequireAuthorization();
}
```
<sup><a href='/showcase/Brindle.Api/LensEndpoints.cs#L16-L61' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleExplain' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Asked the same query, an adjuster and a supervisor are shown different SQL, since her region is in hers and no query of hers named it. The page test holds the whole panel for an adjuster, and its snapshot is that SQL:

<!-- snippet: brindleInspectorTest -->
<a id='snippet-brindleInspectorTest'></a>
```cs
[Test]
public async Task APartOfThePageSaysWhatItAskedAndWhatTheServerRan()
{
    await using var context = await PageHost.SignedIn("priya", lens: true);
    var page = await Dashboard(context);
    var panel = context.Render<LensInspector>();

    await page.Find("[data-lens-region='Regions'] [data-testid='lens-inspect']").ClickAsync(new());

    // Ten queries went in the page's one request, and the panel picks out the one that filled
    // this part: each said what it was for as it was put in the batch.
    await Assert.That(panel.Find("[data-testid='lens-travel']").TextContent.Trim())
        .IsEqualTo("One request carried 10 queries. 1 was for this part.");

    // The LINQ is written back from the bytes that were sent, not kept from the source.
    await Assert.That(panel.Find("[data-testid='lens-linq']").TextContent).IsEqualTo(
        """
        Query.RegionWorkload
        .OrderBy(_ => _.Region)
        .ToListAsync()
        """);

    await panel.Find("[data-testid='lens-explain']").ClickAsync(new());
    await panel.WaitForStateAsync(() => panel.FindAll("[data-testid='lens-sql']").Count == 1, TimeSpan.FromSeconds(20));

    // The query named no region. The SQL does: Priya's, put there by the row policy.
    await Verify(panel.Find("[data-testid='lens-sql']").TextContent);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LensInspectorTests.cs#L8-L37' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleInspectorTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A query that folds to one value has no SQL the server can show without running it, and the panel gives the server's reason.

This is a demonstration's endpoint. SQL names tables and columns and shows the shape of every policy, which no answer does. It is mapped in Development, and anywhere else only where `Brindle:Lens:Explain` is set, which the AppHost and the integration topology do. Without it the address is not there, and the panel says that a production server has no such endpoint:

<!-- snippet: brindleExplainOff -->
<a id='snippet-brindleExplainOff'></a>
```cs
[Test]
public async Task AServerNotToldToExplainHasNoSuchAddress()
{
    await using var app = await BrindleApp.Start("ExplainOff", _ => _["Brindle:Lens:Explain"] = "false");
    var desk = await app.As("marcus");
    var request = desk.Query.Workload().ToScryRequest();

    using var response = await desk.Http.PostAsync(Routes.Explain, JsonContent.Create(request, options: ScryJson.Options));
    var explained = await new LensClient(desk.Http).Explain(request);

    // Not refused: absent. The Lens says so in place of the SQL, and everything else it shows
    // is the browser's own and needs nothing of the server.
    await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    await Assert.That(explained.Sql).IsNull();
    await Assert.That(explained.Refused).Contains("does not say what it runs");
}
```
<sup><a href='/showcase/Brindle.Tests/Api/ExplainTests.cs#L57-L74' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleExplainOff' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Everything asked

Beside the toggle, while the Lens is on, is Asked. It lists every request to the query endpoint since the app opened, newest first, each with what it carried and the parts of a page it was for:

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.DashboardAsked.verified.png" border="1" alt="The dashboard with the Lens's list of everything asked: a batch of ten queries for the dashboard's six parts, a batch of two for the workboard's claims, a single query for the reference data, and the request for what the caller may do. Above the list is Hold commands, a choice of off, 5 seconds or 15 seconds, set to off">

Opening the workboard and then the dashboard is four requests: what the caller may do, the reference data, the board and its count as one batch, and the dashboard's ten queries as another. Each but the first is an address, which the browser can keep the answer to. Requests are listed in the order they were asked, whichever was answered first. A `304` is listed as one, with nothing changed.

In a browser, through the gateway:

<!-- snippet: brindleInspectorJourney -->
<a id='snippet-brindleInspectorJourney'></a>
```cs
[Test]
public async Task APartOfThePageSaysWhatItAskedAndWhatTheServerRan()
{
    var page = await SignedIn("priya", "dashboard?lens=1");
    await DashboardLoaded(page);

    await page.Locator("[data-lens-region='Regions'] [data-testid='lens-inspect']").ClickAsync();

    // Read back out of the request the browser sent, by code running in the browser.
    await Assertions.Expect(page.Locator("[data-testid='lens-travel']"))
        .ToHaveTextAsync("One request carried 10 queries. 1 was for this part.");
    await Assertions.Expect(page.Locator("[data-testid='lens-linq']")).ToContainTextAsync("Query.RegionWorkload");

    // Asked of the server, through the gateway, as the person signed in.
    await page.Locator("[data-testid='lens-explain']").ClickAsync();
    var sql = page.Locator("[data-testid='lens-sql']");
    await Assertions.Expect(sql).ToContainTextAsync("FROM [RegionWorkload]", timeout: slow);

    // Her query named no region. Her row policy did.
    await Assertions.Expect(sql).ToContainTextAsync("N'North'");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/StaffAppTests.cs#L302-L324' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleInspectorJourney' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->



## Holding commands

Some of what the app does is only seen when a command is slow: the form that closes after three seconds, the panel of pending work, a refusal that comes late and opens the form again. On a developer's machine most commands are answered before anyone could look. Above the list of everything asked is Hold commands, which makes them wait 5 or 15 seconds before they run.

It is this tab's choice and nobody else's. The app keeps it in the tab's session storage, so it outlasts a reload and a change of persona and is not shared with the tab beside it, and asks for it in a header on each command it sends:

<!-- snippet: brindleCommandDelay -->
<a id='snippet-brindleCommandDelay'></a>
```cs
public sealed class CommandDelayHandler(CommandDelay delay) :
    DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        // The command itself, and neither what is asked about one later nor any query.
        if (delay.Seconds > 0 &&
            request.Method == HttpMethod.Post &&
            request.RequestUri!.AbsolutePath == $"{Routes.Query}/command")
        {
            request.Headers.Add(CommandDelay.Header, delay.Seconds.ToString(CultureInfo.InvariantCulture));
        }

        return base.SendAsync(request, cancel);
    }
}
```
<sup><a href='/showcase/Brindle.Client/CommandDelay.cs#L19-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCommandDelay' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

With the Lens off the header is not sent, and while commands are held the Asked button says so, since that goes on with the panel closed.

Where a command waits is where its slow part would be. One that is handled in its request is held by the API before Scry sees it, which is outside the transaction it runs in, so nothing in the database is kept waiting with it:

<!-- snippet: brindleDelayInRequest -->
<a id='snippet-brindleDelayInRequest'></a>
```cs
/// <summary>
/// Holds a command that is handled in its request. Put after authorization, so that nobody who
/// has not signed in can have a request held.
/// </summary>
public static void UseDelayedCommands(this WebApplication app, string route)
{
    if (!Offered(app.Configuration, app.Environment))
    {
        return;
    }

    var path = new PathString($"{route}/command");
    app.Use(async (context, next) =>
    {
        var request = context.Request;
        if (HttpMethods.IsPost(request.Method) &&
            request.Path == path &&
            Asked(request) is { } delay &&
            !await IsCarried(request, context.RequestAborted))
        {
            try
            {
                await Task.Delay(delay, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                // The caller left while it was held, and it never ran.
                return;
            }
        }

        await next(context);
    });
}
```
<sup><a href='/showcase/Brindle.Server/Commands/DelayedCommands.cs#L44-L79' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDelayInRequest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

One that is carried to [the worker](messaging.md#the-worker) is checked, accepted and queued at once. The wait goes with it, as a header on its message, and the worker waits before it runs the handler:

<!-- snippet: brindleDelayOnTheQueue -->
<a id='snippet-brindleDelayOnTheQueue'></a>
```cs
/// <summary>
/// Has a command that is carried to the worker wait there: the host that sends it writes the wait
/// on the message, and the host that handles it waits that long first.
/// </summary>
internal static void DelayCommands(this WolverineOptions options)
{
    options.MetadataRules.Add(new DelayRule());
    options.Policies.AddMiddleware(
        typeof(DelayMiddleware),
        _ => _.MessageType.GetCustomAttribute<CommandAttribute>() is not null);
}
```
<sup><a href='/showcase/Brindle.Server/Commands/DelayedCommands.cs#L81-L93' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDelayOnTheQueue' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

So the two look different from the sender's other windows, as they would if the work itself were slow. A carried command is in the [mailbox](messaging.md#the-mailbox) from the moment it is accepted, and every window of its sender lists it while it waits. A command handled in its request is never in the mailbox, and only the tab that sent it knows of it.

A carried command waits before the stand-ins for the bank and the screening service, and not in place of them: a payment held for 5 seconds takes 9.

This is a demonstration's switch, as the SQL is. A request that can ask to be held is one that ties a server up, so it is honoured in Development, and anywhere else only where `Brindle:Lens:Delay` is set on both the API and the worker, which the AppHost, the integration topology and [the deployment in Azure](scenario-azure.md#a-desk-anyone-can-reach) do. Nobody is held who has not signed in, and nothing is held for more than 30 seconds. A server that honours it says so on the answer that lists who can sign in, and where it does not, the panel offers no choice and the header means nothing:

<!-- snippet: brindleDelayOff -->
<a id='snippet-brindleDelayOff'></a>
```cs
[Test]
public async Task AServerNotToldToHoldCommandsHoldsNone()
{
    var app = await Prompt.Value;
    var claim = Stories.Roof(app);

    // Half a minute asked for, of a client that gives up waiting well before that.
    var desk = await app.As("dana", above: Asking(seconds: 30));
    desk.Scry.CommandWait = TimeSpan.FromSeconds(20);

    var noted = await desk.Query.Commands.AddNote(new()
    {
        ClaimId = claim,
        Text = "Written at once."
    });
    await Assert.That(noted.Status).IsEqualTo(ScryCommandStatus.Completed);

    var screened = await desk.Query.Commands.ScreenClaim(new()
    {
        Id = claim
    });
    await Assert.That(screened.Status).IsEqualTo(ScryCommandStatus.Completed);
}
```
<sup><a href='/showcase/Brindle.Tests/Api/DelayedCommandTests.cs#L90-L114' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleDelayOff' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

In a browser, through the gateway:

<!-- snippet: brindleHeldInTheBrowser -->
<a id='snippet-brindleHeldInTheBrowser'></a>
```cs
[Test]
public async Task TheLensHoldsThisTabsCommandsAndNoOthers()
{
    var page = await SignedIn("marcus", "?lens=1");
    await page.Locator("[data-testid='lens-timeline']").ClickAsync();
    await page.Locator("[data-testid='lens-delay-5']").ClickAsync();
    await page.Locator("[data-testid='lens-close']").ClickAsync();
    await Assertions.Expect(page.Locator("[data-testid='lens-held']")).ToHaveTextAsync("commands held 5 s");

    // A claim no test here takes a picture of, since this one is written on.
    await page.Locator("[data-testid='workboard'] .row", hasText: "Jewellery and laptop stolen while away").First.Locator("a").ClickAsync();
    await ClaimLoaded(page);

    // Another tab of the same browser, so of the same person, and with the same Lens on.
    var other = await page.Context.NewPageAsync();
    await other.GotoAsync(page.Url);
    await ClaimLoaded(other);
    await Assertions.Expect(other.Locator("[data-testid='lens-timeline']")).ToBeVisibleAsync();
    await Assertions.Expect(other.Locator("[data-testid='lens-held']")).ToHaveCountAsync(0);

    // A note is handled in its request, so it is nobody's pending work unless the server is
    // slow. Here it is, for this tab: the note is listed as on its way, and then it is written.
    await page.Locator("[data-testid='note-text']").FillAsync("Insurer has accepted the receipts for the laptop.");
    await page.Locator("[data-testid='form-note'] button[type='submit']").ClickAsync();
    await Assertions.Expect(page.Locator("[data-testid='pending-work-items'] li[data-status='pending']")).ToHaveCountAsync(1);
    await Assertions.Expect(page.Locator("[data-testid='notes']")).ToContainTextAsync("has accepted the receipts", timeout: slow);

    // A reload is the same tab, and still slow.
    await page.ReloadAsync();
    await ClaimLoaded(page);
    await Assertions.Expect(page.Locator("[data-testid='lens-held']")).ToHaveTextAsync("commands held 5 s");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/CommandJourneyTests.cs#L104-L137' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleHeldInTheBrowser' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Off means absent

A region with the Lens off renders its content and nothing else: no wrapper element, no attribute, no class. A page marked up for the Lens measures and looks exactly as it would without it, which is what lets the markup stay in every page.

<!-- snippet: brindleLensOff -->
<a id='snippet-brindleLensOff'></a>
```cs
[Test]
public async Task OffARegionIsItsContentAndNothingElse()
{
    await using var context = await PageHost.SignedIn("priya");

    var region = context.Render<LensRegion>(
        _ => _
            .Add(region => region.Name, "Anything")
            .Add(region => region.Features, features)
            .AddChildContent("<p>inside</p>"));

    // Not "close to": identical. A page wrapped in regions measures and looks exactly as it
    // would without them, which is what lets the Lens be left in every page.
    region.MarkupMatches("<p>inside</p>");
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/LensTests.cs#L5-L21' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensOff' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`WorkboardPageTests.WithTheLensOffThePageCarriesNoTraceOfIt` says the same of a whole page.


## Marking up a page

A page wraps a part of itself in a `LensRegion`, names it, and lists its features. The workboard's table is one region:

```razor
<LensRegion Name="Open claims" Features="features">
```

The component is short enough to read whole:

<!-- snippet: Lens/LensRegion.razor -->
<a id='snippet-Lens/LensRegion.razor'></a>
```razor
@implements IDisposable
@inject LensState Lens

@* With the Lens off this renders its content and nothing else: no wrapper, no attribute, so a page
   looks and measures exactly as it would without it. *@
@if (Lens.On)
{
    <section class="lens-region" data-lens-region="@Name">
        <header class="lens-region-head">
            <span class="lens-region-name">
                @Lucide.ScanEye.Draw(14)
                @Name
            </span>
            <span class="lens-chips">
                @foreach (var feature in Features)
                {
                    var about = $"lens-{Slug}-{feature.Key}";

                    @* Drawn by the stylesheet when the chip is pointed at or reached by the keyboard, and
                       not a title: a browser's own tooltip cannot hold a link. *@
                    <span class="lens-feature">
                        <button type="button" class="lens-chip" data-lens-feature="@feature.Key" aria-describedby="@about">@feature.Name</button>
                        <span class="lens-about" data-testid="lens-about">
                            <span class="lens-about-text" id="@about"><FeatureText Feature="feature" /></span>
                        </span>
                    </span>
                }
            </span>
            <button type="button"
                    class="lens-inspect"
                    data-testid="lens-inspect"
                    aria-label="Inspect @Name"
                    aria-pressed="@(Lens.Inspecting?.Part == Name ? "true" : "false")"
                    title="What this part of the page asked the server, and what the server did"
                    @onclick="() => Lens.Inspect(Name, Features)">
                Inspect
            </button>
        </header>
        @ChildContent
    </section>
}
else
{
    @ChildContent
}

@code {

    /// <summary>What this part of the screen is, in a word or two.</summary>
    [Parameter, EditorRequired]
    public string Name { get; set; } = "";

    /// <summary>The features at work in it.</summary>
    [Parameter, EditorRequired]
    public IReadOnlyList<Feature> Features { get; set; } = [];

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // The part's name as an id may be written. Two parts of a page can use the same feature.
    string Slug => Name.ToLowerInvariant().Replace(' ', '-');

    protected override void OnInitialized()
    {
        Lens.Changed += StateHasChanged;
        Lens.Saw(Features);
    }

    public void Dispose() =>
        Lens.Changed -= StateHasChanged;

}
```
<sup><a href='/showcase/Brindle.Web/Lens/LensRegion.razor#L1-L72' title='Snippet source file'>snippet source</a> | <a href='#snippet-Lens/LensRegion.razor' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

What a chip says is drawn by the stylesheet and not left to a `title`, since a browser's own tooltip cannot hold a link. The browser tests point at one and follow it:

<!-- snippet: brindleLensDocs -->
<a id='snippet-brindleLensDocs'></a>
```cs
[Test]
public async Task AChipSaysWhatItIsAndOpensItsDocsInANewTab()
{
    var page = await SignedIn("priya", "?lens=1");

    // Answered here: what is under test is where the link goes, and not the page that is there.
    await page.Context.RouteAsync("https://github.com/**", _ => _.FulfillAsync(status: 200, contentType: "text/html", body: "docs"));

    var chip = page.Locator("[data-lens-feature='typed-queries']");
    var about = page.Locator(".lens-feature", has: chip).Locator("[data-testid='lens-about']");
    await Assertions.Expect(about).ToBeHiddenAsync();

    // Pointed at, it says what the feature does here, and stays while the pointer goes to the link.
    await chip.HoverAsync();
    await Assertions.Expect(about).ToBeVisibleAsync();
    var docs = await page.Context.RunAndWaitForPageAsync(() => about.Locator("a").ClickAsync());

    await Assertions.Expect(docs).ToHaveURLAsync("https://github.com/WebScry/Scry/blob/main/docs/querying.md");
    await Assertions.Expect(page.Locator("[data-testid='workboard']")).ToBeVisibleAsync();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/StaffAppTests.cs#L124-L145' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensDocs' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## One catalog

Every feature the Lens can name is an entry in one list, `Features` in `Brindle.Web/Lens/Feature.cs`. An entry has a stable key, a name for its chip, the sentence the chip shows, and the page of Scry's documentation that covers it.

<!-- snippet: brindleLensFeature -->
<a id='snippet-brindleLensFeature'></a>
```cs
public static Feature RowPolicies { get; } = new(
    "row-policies",
    "Row policies",
    "The server narrows this to the rows you may read before anything the query asked is applied. " +
    "Sign in as someone else and the same query answers differently.",
    "policies.md");
```
<sup><a href='/showcase/Brindle.Web/Lens/Feature.cs#L27-L34' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLensFeature' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A region is tagged with entries from that list and nowhere else, so the chips on a page and the list of what Brindle demonstrates cannot drift apart. `LensTests.EveryFeatureHasAKeyOfItsOwnAndADocThatExists` fails when two entries share a key, or when an entry names a page of documentation that is not there.

| Key | Chip | Says |
| --- | --- | --- |
| `typed-queries` | Typed LINQ | The query is ordinary LINQ against generated types, captured in the browser and run on the server as SQL |
| `projections` | Projection | The query names the members it wants, and only those columns are read and sent |
| `functions` | Functions | The search is matched on the server with one of a closed set of functions a query may call, and what was typed travels as a value |
| `keyset-paging` | Keyset paging | Each page comes with a sealed cursor, and the next page is a seek to the row the last one ended on |
| `row-policies` | Row policies | The server narrowed the answer to what this caller may read before anything the query asked |
| `masks` | Masked values | Some values here are sent to some callers and not to others, and read as null for the rest wherever a query reads them |
| `query-filters` | Query filters | Archived claims are hidden by the model's own filter, the same for every caller |
| `capabilities` | Capabilities | The server said whether this caller may do something that is not a query, and the page offers it or leaves it out |
| `batching` | One round trip | The parts of the page were asked for in one request, each query answered for itself |
| `derived-types` | Derived types | One table holds several kinds of row, and the query narrowed to one kind to read its own members |
| `joins` | Joins | Two sources matched on the server, each narrowed by its own row policy first |
| `aggregates` | Aggregates | Each figure is a query that ends in a count or a sum, worked out by the database and sent as one number |
| `grouping` | Grouping | Grouped on the server by a key the query names, with a count and a sum for each group |
| `set-operations` | Set operations | Two sources put together as one list, each narrowed by its own row policy and given the one shape first |
| `views` | Database views | Read from a view written in SQL, which the model opts in like a table |
| `poco-sources` | Sources with no table | The rows are held in memory by the server, and the same typed query is answered over them |
| `caching` | 304 Not Modified | What is here was asked for as a URL, and asked again the server says only whether it has changed |
| `attachments` | Attachments | No query read these files: each row came with a handle, and a file is fetched by its key when somebody opens it |
| `binary-transfer` | Binary parts | The previews came with their rows as bytes, in a part of their own beside the JSON |
| `commands` | Commands | Every change is a message the server checks before a handler runs. Nothing writes a row directly |
| `command-capabilities` | Can and WhyNot | Whether each button is on was read with the row, as two of its members |
| `command-reasons` | Refusals with reasons | A command refused says why, in words written for the person |
| `validation` | Validation | Every problem with what was typed comes back at once, each naming its field and, in a list, its line |
| `carried-commands` | Work handed on | Some commands outlast the request: the API checks and queues them, and a worker does them |
| `mailbox` | Command mailbox | Work sent from one tab is listed in every other, and survives a browser closing or a node restarting |
| `read-only` | Read-only mode | One policy stops every write at once, with a reason, and every button says so |
| `transactions` | One transaction | The checks, the handler and everything it saved are kept together or not at all |
| `live-queries` | Live query | The same query held open, and answered again whenever its answer is no longer what was sent |
| `change-signals` | Change signals | A write wakes the held queries that read what it touched, on the node that wrote and on every other |
| `signalr` | SignalR transport | Every query a window holds open shares one web socket, in place of a held response each |
| `disclosure-audit` | Disclosure audit | What is on screen was written to a record before it was sent: which rows, which members, to whom |


## The debug sidecar

The Lens says what a part of a page asked. Scry ships a panel of its own that lists every exchange the app has made, whole: the request, the answer, and the headers of both, with a query held open as one entry and each answer it was given under it. With the Lens on, the **Scry** button in the bottom right corner opens it over any page. <kbd>Alt</kbd>+<kbd>Q</kbd> opens and closes it too. [Debug sidecar](/docs/sidecar.md) is the page for what it shows.

It is registered as any app registers it:

<!-- snippet: brindleSidecar -->
<a id='snippet-brindleSidecar'></a>
```cs
services
    .AddHttpClient("scry", _ => _.BaseAddress = origin)
    .AddHttpMessageHandler<TabCallerHandler>()
    .AddHttpMessageHandler<CommandDelayHandler>()

    // Scry's debug sidecar, listing every exchange. Outside the Lens's handler and not under it: it
    // reads an answer whole and hands on a copy, whose length is not what the server said was sent.
    .AddHttpMessageHandler<ScrySidecarHandler>()

    // The Lens notes each request on its way past, to say afterwards what a part of a page asked.
    .AddHttpMessageHandler<LensTap>();

// With no link from a query to the explorer, which only some hosts serve, and to staff: the app cannot
// tell where it would be a 404.
services.AddScrySidecar(_ => _.ExplorerRoute = null);
```
<sup><a href='/showcase/Brindle.Web/Program.cs#L24-L40' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSidecar' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Two things about it are Brindle's:

- **It is there only while the Lens is on.** `LensSidecar` draws Scry's component inside that condition, so with the Lens off there is no button, nothing listens for the shortcut and its script is never fetched. What it lists is kept either way, up to a hundred exchanges, so turning the Lens on shows what was asked before.
- **It is told of the socket.** The queries a window holds open travel by a web socket, which passes no HTTP handler. `LiveDesk` hands that client to the sidecar as it makes it, and they are listed with the rest.

Its link from a captured query to [the query explorer](agents-and-explorer.md) is left out. The explorer is served to staff and only where a host is told to, and the app has no way to know whether this one was.

<!-- snippet: brindleSidecarTest -->
<a id='snippet-brindleSidecarTest'></a>
```cs
[Test]
public async Task WithTheLensOnTheShortcutListsWhatTheAppHasAsked()
{
    var page = await SignedIn("priya", "?lens=1");

    await OpenSidecar(page);

    // The board, as the one request it was.
    var sidecar = Sidecar(page);
    await sidecar.Locator(".scry-sidecar-row", hasText: "Batch").First.ClickAsync();
    await Assertions.Expect(sidecar.Locator("[data-testid='sidecar-request']")).ToContainTextAsync("\"Claim\"");

    // The queries this window holds open share a socket, which no HTTP handler sees.
    await Assertions.Expect(sidecar.Locator("[data-testid='sidecar-session']").First).ToBeVisibleAsync();
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Browser/SidecarTests.cs#L9-L25' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleSidecarTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## The tour

The Lens answers what is behind the page in front of somebody. The tour answers the other question: what is there to see, and where is it. With the Lens on, **Tour** in the top bar opens it, and it is always at `/tour`.

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.Tour.verified.png" border="1" alt="The tour: a table of every feature with a sentence on each, the pages it can be seen on as links, and the page of Scry's documentation that covers it, a link too. Those on the workboard and the dashboard are ticked, and the count at the top reads how many have been seen, with a Reset beside it. A second table lists what is not on a page of the app, from streaming in the operations tool to the record's own explorer">

Each row is a feature from the catalog, the pages it is at work on, and a link to the page of Scry's documentation that covers it. A tick marks a feature that has been on screen in this tab. It is given by the part of the page that uses it, as that part is drawn, with the Lens on or off:

<!-- snippet: brindleTourSeen -->
<a id='snippet-brindleTourSeen'></a>
```cs
/// <summary>
/// Told by each part of a page as it is drawn, with the Lens on or off: the tour ticks off what
/// somebody has been shown, whether or not they were looking through the Lens at the time.
/// </summary>
public void Saw(IReadOnlyList<Feature> features)
{
    var added = false;
    foreach (var feature in features)
    {
        added |= seen.Add(feature.Key);
    }

    if (added)
    {
        _ = RememberSeen();
    }
}
```
<sup><a href='/showcase/Brindle.Web/Lens/LensState.cs#L48-L66' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTourSeen' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The ticks are kept for the tab, in the browser's session storage, since signing in as someone else starts the app again and a tour is mostly that: the same claim as an adjuster, a supplier and its customer. **Reset**, beside the count, takes them all off and starts the tour again. The tour itself asks the server nothing.

Which pages a feature is on is written once:

<!-- snippet: brindleTourPlaces -->
<a id='snippet-brindleTourPlaces'></a>
```cs
/// <summary>What each page uses. The same lists as the regions on that page, taken together.</summary>
public static IReadOnlyDictionary<Place, IReadOnlyList<Feature>> Uses { get; } =
    new Dictionary<Place, IReadOnlyList<Feature>>
    {
        [Workboard] =
        [
            Features.TypedQueries, Features.Projections, Features.Functions, Features.KeysetPaging,
            Features.RowPolicies, Features.Masks, Features.QueryFilters, Features.Capabilities,
            Features.Batching, Features.Caching, Features.LiveQueries, Features.ChangeSignals
        ],
        [Claim] =
        [
            Features.TypedQueries, Features.Projections, Features.RowPolicies, Features.Masks,
            Features.QueryFilters, Features.Batching, Features.Caching, Features.DerivedTypes,
            Features.Joins, Features.Attachments, Features.BinaryTransfer, Features.Commands,
            Features.CommandCapabilities, Features.CommandReasons, Features.Validation,
            Features.CarriedCommands, Features.ReadOnly, Features.LiveQueries, Features.ChangeSignals,
            Features.SignalR, Features.DisclosureAudit
        ],
        [Dashboard] =
        [
            Features.Functions, Features.RowPolicies, Features.Masks, Features.Batching,
            Features.Aggregates, Features.Grouping, Features.SetOperations, Features.Views,
            Features.PocoSources, Features.Caching, Features.LiveQueries
        ],
        [Lodge] =
        [
            Features.Caching, Features.Commands, Features.CommandReasons, Features.Validation,
            Features.Transactions
        ],
        [Desk] =
        [
            Features.TypedQueries, Features.Commands, Features.CommandReasons, Features.Validation,
            Features.CarriedCommands, Features.Mailbox, Features.ReadOnly
        ]
    };
```
<sup><a href='/showcase/Brindle.Web/Lens/Tour.cs#L51-L88' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTourPlaces' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

That list could come apart from the pages, so a test reads each page's own file and holds the two together:

<!-- snippet: brindleTourTest -->
<a id='snippet-brindleTourTest'></a>
```cs
[Test]
public async Task TheTourSaysOfEachPageWhatThePageSaysOfItself()
{
    var named = typeof(Features)
        .GetProperties(BindingFlags.Public | BindingFlags.Static)
        .Where(_ => _.PropertyType == typeof(Feature))
        .ToDictionary(_ => _.Name, _ => (Feature) _.GetValue(null)!);

    foreach (var (place, features) in Tour.Uses)
    {
        // A page tags its regions with entries from the catalog, by name, in its own file.
        var source = await File.ReadAllTextAsync(Path.Combine(Showcase(), "Brindle.Web", "Pages", $"{place.Page}.razor.cs"));
        var tagged = Regex.Matches(source, @"Features\.(\w+)")
            .Select(_ => named[_.Groups[1].Value].Key)
            .Distinct()
            .Order();

        await Assert.That(features.Select(_ => _.Key).Order()).IsEquivalentTo(tagged, CollectionOrdering.Matching);
    }
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/TourTests.cs#L8-L29' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleTourTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A second table on the page covers what no page of the staff app shows: streaming in [the operations tool](cli.md), the TypeScript client in [the customer portal](portal.md), [the record](audit.md) and its explorer, [agents and the query explorer](agents-and-explorer.md), and [released contracts](contracts.md).

[The feature map](feature-map.md) is the same two tables as a page of these docs. A test writes it from the catalog, and fails while the page is not what it would write:

<!-- snippet: brindleFeatureMapTest -->
<a id='snippet-brindleFeatureMapTest'></a>
```cs
[Test]
public async Task TheFeatureMapInTheDocsIsTheCatalog()
{
    var page = Path.Combine(Showcase(), "docs", "feature-map.md");
    var written = FeatureMap();
    var kept = File.Exists(page) ? (await File.ReadAllTextAsync(page)).ReplaceLineEndings("\n") : "";

    if (kept != written)
    {
        // Accepted the way a snapshot is: by moving this over the page.
        await File.WriteAllTextAsync(Path.ChangeExtension(page, ".received.md"), written);
    }

    await Assert.That(kept).IsEqualTo(written);
}
```
<sup><a href='/showcase/Brindle.Tests/Pages/TourTests.cs#L130-L146' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleFeatureMapTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Tests

| Test | Holds |
| --- | --- |
| `TourTests.TheTourSaysOfEachPageWhatThePageSaysOfItself` | The tour's list for a page is the features that page's own file names |
| `TourTests.EveryFeatureCanBeSeenSomewhere` | No feature in the catalog is on no page |
| `TourTests.APageThatHasBeenOnScreenIsTickedOff` | The workboard, shown with the Lens off, ticks its features and no others |
| `TourTests.TheTourAsksTheServerNothing` | The page sends no request |
| `TourTests.TheFeatureMapInTheDocsIsTheCatalog` | The feature map in the docs is what the catalog would write |
| `LensTests.OffARegionIsItsContentAndNothingElse` | Off is absent |
| `LensTests.OnItNamesItsFeatures` | What a region renders when on, as a snapshot |
| `LensTests.WhatAFeatureSaysEndsInALinkToItsDocs` | Every feature's sentence ends in a link to its own page of the documentation, for a new tab |
| `LensTests.TogglingRedrawsEveryRegion` | The button reaches regions already on screen |
| `LensSidecarTests.ItIsThereOnlyWhileTheLensIsOn` | The debug sidecar is drawn with the Lens on, closed and with its button, and is absent with it off |
| `SidecarTests.WithTheLensOnTheShortcutListsWhatTheAppHasAsked` | In a browser: the shortcut opens it, on the board's batch and on what the socket carries |
| `SidecarTests.TheButtonInTheCornerOpensIt` | In a browser: the button opens it, comes back when it is closed, and goes with the Lens |
| `SidecarTests.ItIsStyledUnderTheContentPolicy` | The gateway's content policy lets its stylesheet in |
| `SidecarTests.WithTheLensOffThereIsNoShortcut` | With the Lens off its script is never fetched, and it goes when the Lens does |
| `WorkboardPageTests.WithTheLensOnTheTableSaysWhatIsBehindIt` | The workboard's region carries its ten features |
| `ClaimPageTests.WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt` | Each of a claim's seven regions and its features, as a snapshot |
| `DashboardPageTests.WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt` | Each of the dashboard's six regions and its features, as a snapshot |
| `StaffAppTests.TheLensIsOffUntilAskedForAndThenRemembered` | In a browser: off at first, on after a click, still on after a reload |
| `StaffAppTests.ALinkCanTurnTheLensOn` | `?lens=1` |
| `StaffAppTests.AChipSaysWhatItIsAndOpensItsDocsInANewTab` | In a browser: pointed at, a chip shows its sentence, and the link in it opens the documentation beside the app |
| `StaffAppTests.WhatAChipSaysIsReachedByTheKeyboard` | Tab reaches the chip, which shows its sentence, and then the link |
| `StaffAppTests.WhatAChipSaysIsInsideTheWindowWhereverTheChipIs` | No chip's sentence runs off the side of a desktop or a phone, or makes the page wider |
| `LensInspectorTests.APartOfThePageSaysWhatItAskedAndWhatTheServerRan` | The panel for one region: how its query travelled, its LINQ, and its SQL as a snapshot |
| `LensInspectorTests.APartFilledBySeveralQueriesShowsEachOfThem` | Four queries for one part, three with LINQ and one that says why it has none |
| `LensInspectorTests.AQueryThatFoldsToOneValueSaysWhyThereIsNoSqlToShow` | The server's refusal is shown in its own words |
| `LensInspectorTests.EverythingAskedIsListedNewestFirstWithThePartsItWasFor` | The list of requests, and the parts each was for |
| `LensInspectorTests.WithTheLensOffThereIsNoPanelAndNothingToOpenOne` | Off is still absent |
| `LensInspectorTests.WhatAPartIsForIsNotSent` | The request is the one sent with no Lens at all |
| `LensDelayTests.ChoosingADelayHasThisTabsCommandsAskForItUntilTheLensIsOff` | The choice is kept for the tab, is said beside Asked, and is asked for only while the Lens is on |
| `LensDelayTests.ATabThatChoseADelayStillHasItAfterAReload` | Read back from session storage |
| `LensDelayTests.OnlyACommandAsksToBeHeld` | No query carries the header |
| `LensDelayTests.AServerThatHoldsNothingIsNotOfferedTheChoice` | The panel leaves it out |
| `DelayedCommandTests.ACommandHandledInItsRequestIsHeldBeforeItRuns` | Left while it is held, a command never ran |
| `DelayedCommandTests.ACarriedCommandIsAcceptedAtOnceAndHeldByTheWorker` | Each of the three is listed in another window while it waits |
| `DelayedCommandTests.SomebodyNotSignedInIsRefusedAtOnce` | A `401` is not held |
| `DelayedCommandTests.AServerNotToldToHoldCommandsHoldsNone` | Off, the header means nothing |
| `DelayedCommandTests.OnlyAServerThatHoldsCommandsSaysSo` | What the panel goes by |
| `DelayedCommandTests.WhatIsAskedForIsWholeSecondsAndNoMoreThanHalfAMinute` | How the header is read |
| `WorkerTests.ACommandAskedToWaitWaitsInTheWorkerAndIsPendingOnEveryNode` | The wait crosses SQL Server's queue to the worker's process |
| `CommandJourneyTests.TheLensHoldsThisTabsCommandsAndNoOthers` | In a browser: one tab is slow and the tab beside it is not |
| `ExplainTests.TheSqlIsTheCallersOwn` | Two callers, one query, different SQL |
| `ExplainTests.AQueryTheCallerWouldBeRefusedIsNotExplained` | A query refused as a query is refused as a question about one |
| `ExplainTests.NobodySignedInIsToldNothing` | The endpoint needs a caller |
| `ExplainTests.AServerNotToldToExplainHasNoSuchAddress` | Off, the endpoint is a 404 |
| `StaffAppTests.APartOfThePageSaysWhatItAskedAndWhatTheServerRan` | In a browser, through the gateway |
| `StaffAppTests.EverythingTheAppAskedIsListedWithThePartsItWasFor` | In a browser: the list, and closing the panel |
| `StaffAppTests.TheLensPanelTakesTheFocusAndHandsItBack` | In a browser: opened from the keyboard the panel has the focus, and Escape gives it back to the button |
