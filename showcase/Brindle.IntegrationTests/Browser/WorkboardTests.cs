/// <summary>
/// The workboard in a real browser: a list that reads only the rows in view, and asks for the next
/// page when it is scrolled to. A browser is the one place that can be tested, since nothing else
/// has a screen for rows to be off.
/// </summary>
[Category("Browser")]
public class WorkboardTests :
    BrowserTests
{
    const string roof = "Roof tiles lifted in overnight gale";

    // begin-snippet: brindleBoardScroll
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
    // end-snippet

    // begin-snippet: brindleBoardTall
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
    // end-snippet

    [Test]
    public async Task TypingInTheSearchNarrowsTheBoardAndClearingItBringsTheBoardBack()
    {
        var page = await SignedIn("priya");
        var rows = page.Locator("[data-testid='workboard'] .row");
        var search = page.Locator("[data-testid='board-search']");
        await Assertions.Expect(rows).ToHaveCountAsync(5);

        await search.FillAsync("gale");

        await Assertions.Expect(rows).ToHaveCountAsync(1);
        await Assertions.Expect(rows).ToContainTextAsync(roof);
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("1 open");

        await search.FillAsync("");

        await Assertions.Expect(rows).ToHaveCountAsync(5);
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("5 open");
    }

    [Test]
    public async Task ASearchForAClaimInAnotherRegionFindsNothing()
    {
        // The burglary is in the South, and Priya's desk is the North. Her search is over the claims
        // she may read, so to her there is no such claim.
        var page = await SignedIn("priya");

        await page.Locator("[data-testid='stage-all']").ClickAsync();
        await page.Locator("[data-testid='board-search']").FillAsync("Celia");

        await Assertions.Expect(page.Locator("[data-testid='board-empty']")).ToHaveTextAsync("No claim matches.");
    }

    [Test]
    public async Task ComingBackFromAClaimFindsTheBoardAsItWasLeft()
    {
        var page = await SignedIn("priya");
        await page.Locator("[data-testid='board-search']").FillAsync("gale");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row")).ToHaveCountAsync(1);

        await OpenClaim(page, roof);
        await page.Locator(".back").ClickAsync();

        await Assertions.Expect(page.Locator("[data-testid='board-search']")).ToHaveValueAsync("gale");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row")).ToHaveCountAsync(1);
    }

    // begin-snippet: brindleArchiveJourney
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
    // end-snippet

    [Test]
    public async Task AnAdjusterIsNotOfferedTheArchive()
    {
        var page = await SignedIn("priya");

        await Assertions.Expect(page.Locator("[data-testid='stage-all']")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("[data-testid='stage-archived']")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task OnlyStaffAreOfferedTheOverdueClaims()
    {
        // Late is the desk's word for its own work. A customer is told where their claim has got
        // to, and is not asked to sort it by how far behind Brindle is.
        var page = await SignedIn("marcus");
        await page.Locator("[data-testid='board-late']").CheckAsync();
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("1 open");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row .due-late")).ToHaveCountAsync(1);

        await SwitchTo(page, "Harriet Lowe");
        await Loaded(page);

        await Assertions.Expect(page.Locator("[data-testid='board-late']")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("2 open");
    }

    // begin-snippet: brindleBrowserNotModified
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
    // end-snippet

    // begin-snippet: brindleBrowserComesBack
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
    // end-snippet

    [Test]
    public async Task ASupervisorNarrowsTheBoardToARegion()
    {
        var page = await SignedIn("marcus");

        await page.Locator("[data-testid='board-region']").SelectOptionAsync(new SelectOptionValue {Label = "North"});

        await Assertions.Expect(page.Locator("[data-testid='board-count']")).ToHaveTextAsync("5 open");
        await Assertions.Expect(page.Locator("[data-testid='workboard'] .row")).ToHaveCountAsync(5);
    }

    // What the page asks of the API from here on, as the network sees it.
    static ConcurrentQueue<string> Requests(IPage page)
    {
        var asked = new ConcurrentQueue<string>();
        page.Request += (_, request) =>
        {
            var path = new Uri(request.Url).AbsolutePath;
            if (path.StartsWith("/api/", StringComparison.Ordinal))
            {
                asked.Enqueue($"{request.Method} {path}");
            }
        };
        return asked;
    }
}
