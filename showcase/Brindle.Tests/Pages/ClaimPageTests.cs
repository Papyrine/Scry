/// <summary>
/// The claim's page, rendered against the real API. One component and one request, whoever opens
/// it: every difference between these snapshots is something the server did not send.
/// </summary>
public class ClaimPageTests
{
    [Test]
    [Arguments("priya")]
    [Arguments("marcus")]
    [Arguments("felix")]
    public async Task TheKitchenFireAsEachDesk(string login)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context, Stories.Kitchen(app));

        await Verify(page).UseParameters(login);
    }

    [Test]
    [Arguments("harriet")]
    [Arguments("tomas")]
    public async Task TheRoofAsItsCustomerAndItsRoofer(string login)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn(login);

        var page = await Open(context, Stories.Roof(app));

        await Verify(page).UseParameters(login);
    }

    // begin-snippet: brindlePageBudget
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
    // end-snippet

    [Test]
    public async Task AMaskedValueSaysItWasNotSentAndIsNotInThePage()
    {
        // An adjuster's page has a place for the fraud score, and nothing to put in it. Edwin's
        // kitchen scores 12, and the supervisor's page says so.
        var app = await SharedApp.Instance;
        var kitchen = Stories.Kitchen(app);
        await using var adjuster = await PageHost.SignedIn("priya");
        await using var supervisor = await PageHost.SignedIn("marcus");

        var hidden = (await Open(adjuster, kitchen)).Find("[data-testid='fraud-score']");
        var shown = (await Open(supervisor, kitchen)).Find("[data-testid='fraud-score']");

        await Assert.That(hidden.TextContent).Contains("Not shown");
        await Assert.That(hidden.TextContent).DoesNotContain("12");
        await Assert.That(shown.QuerySelector(".score")!.TextContent).IsEqualTo("12");
    }

    [Test]
    public async Task AnArchivedClaimOpensForACallerWithTheArchiveAndSaysWhatItIs()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context, Stories.Archived(app));

        await Assert.That(page.Find("[data-testid='archived']").TextContent).IsEqualTo("Archived");

        // Still the one batch, and asked past the filter because this caller may.
        await Assert.That(context.Services.GetRequiredService<Traffic>().Requests.Count(_ => _.Batch.Count > 0)).IsEqualTo(1);
    }

    [Test]
    public async Task AnArchivedClaimIsNotThereForACallerWithoutTheArchive()
    {
        // Sam keeps the desk running and reads every region's claims. The archive is not his, so
        // his page asks as any query does, and the filter answers.
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("sam");

        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, Stories.Archived(app)));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='no-claim']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Assert.That(page.FindAll("[role='alert']").Count).IsEqualTo(1);
    }

    [Test]
    public async Task AClaimTheCallerMayNotReadIsNotThere()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("priya");

        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, Stories.Burglary(app)));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='no-claim']").Count == 1,
            TimeSpan.FromSeconds(20));

        await Assert.That(page.FindAll("[data-testid='claim']")).IsEmpty();
    }

    // begin-snippet: brindleDocumentPage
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
    // end-snippet

    [Test]
    public async Task TurningTheLensOnKeepsThePhotoBeingLookedAtAndWhatIsTyped()
    {
        // With the Lens on, each part of the page is drawn inside a region of its own. So turning it
        // on makes every panel afresh, and what a person was in the middle of has to outlast one.
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context, Stories.Kitchen(app));
        await page.Find("[data-testid='documents'] .file:has(img) [data-testid='file-open']").ClickAsync(new());
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='photo']").Count == 1, TimeSpan.FromSeconds(20));
        await page.Find("[data-testid='note-text']").ChangeAsync(new() {Value = "Half a note"});

        await page.InvokeAsync(() => context.Services.GetRequiredService<LensState>().Toggle());

        await Assert.That(page.FindAll("[data-lens-region]")).IsNotEmpty();
        await Assert.That(page.FindAll("[data-testid='photo']").Count).IsEqualTo(1);
        await Assert.That(page.Find("[data-testid='note-text']").GetAttribute("value")).IsEqualTo("Half a note");
    }

    [Test]
    public async Task AFileThatIsNotAPhotoIsHandedToTheBrowserToSave()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context, Stories.Kitchen(app));

        await page.Find("[data-testid='documents'] .file:not(:has(img)) [data-testid='file-open']").ClickAsync(new());
        await page.WaitForStateAsync(
            () => context.JSInterop.Invocations.Any(_ => _.Identifier == "brindle.save"),
            TimeSpan.FromSeconds(20));

        // Saved under its own name, as what its row says it is.
        var saved = context.JSInterop.Invocations.Single(_ => _.Identifier == "brindle.save");
        await Assert.That(saved.Arguments[0]).IsEqualTo("assessor-report-2.pdf");
        await Assert.That(saved.Arguments[1]).IsEqualTo("application/pdf");
        await Assert.That(page.FindAll("[data-testid='photo']")).IsEmpty();
    }

    [Test]
    [Arguments("damage-1.png", "image/png")]
    [Arguments("assessor-report-2.pdf", "application/pdf")]
    public async Task AFilesNameSavesItWhateverItIs(string name, string type)
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");
        var page = await Open(context, Stories.Kitchen(app));

        await page.FindAll("[data-testid='file-save']").Single(_ => _.TextContent == name).ClickAsync(new());
        await page.WaitForStateAsync(
            () => context.JSInterop.Invocations.Any(_ => _.Identifier == "brindle.save"),
            TimeSpan.FromSeconds(20));

        var saved = context.JSInterop.Invocations.Single(_ => _.Identifier == "brindle.save");
        await Assert.That(saved.Arguments[0]).IsEqualTo(name);
        await Assert.That(saved.Arguments[1]).IsEqualTo(type);

        // A photo is saved too, and not opened in the page.
        await Assert.That(page.FindAll("[data-testid='photo']")).IsEmpty();
    }

    [Test]
    public async Task AFileTheCallerIsNoLongerHandedSaysSoAndThePageStays()
    {
        // The list was read while the firm was on the job. By the time somebody opens a photo the
        // job is done, and the server, asked afresh, hands over nothing.
        await using var app = await BrindleApp.Start("DocumentsPage");
        var roof = Stories.Roof(app);
        await using var context = await PageHost.SignedIn("tomas", app: app);
        var page = await Open(context, roof);

        await using (var database = app.NewContext())
        {
            database.RepairJobs.Single(_ => _.ClaimId == roof).Status = Brindle.Model.JobStatus.Completed;
            await database.SaveChangesAsync();
        }

        await page.Find("[data-testid='file-open']").ClickAsync(new());
        await page.WaitForStateAsync(() => page.FindAll("[data-testid='file-error']").Count == 1, TimeSpan.FromSeconds(20));

        await Assert.That(page.Find("[data-testid='file-error']").TextContent).IsEqualTo("damage-1.png is not available to you.");
        await Assert.That(page.FindAll("[data-testid='documents'] .file").Count).IsEqualTo(3);
    }

    [Test]
    public async Task WithTheLensOnEveryPartOfThePageSaysWhatIsBehindIt()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus", lens: true);

        var page = await Open(context, Stories.Kitchen(app));

        var regions = page
            .FindAll("[data-lens-region]")
            .ToDictionary(
                _ => _.GetAttribute("data-lens-region") ?? "",
                _ => string.Join(
                    ", ",
                    _.QuerySelectorAll("[data-lens-feature]").Select(feature => feature.GetAttribute("data-lens-feature"))));

        await Verify(regions);
    }

    [Test]
    public async Task WithTheLensOffThePageCarriesNoTraceOfIt()
    {
        var app = await SharedApp.Instance;
        await using var context = await PageHost.SignedIn("marcus");

        var page = await Open(context, Stories.Kitchen(app));

        await Assert.That(page.Markup).DoesNotContain("lens");
    }

    static async Task<IRenderedComponent<ClaimPage>> Open(BunitContext context, int id)
    {
        var page = context.Render<ClaimPage>(_ => _.Add(claim => claim.Id, id));
        await page.WaitForStateAsync(
            () => page.FindAll("[data-testid='claim']").Count == 1,
            TimeSpan.FromSeconds(20));
        return page;
    }
}
