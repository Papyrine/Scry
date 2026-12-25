# Queries

What each screen of the staff app asks the server, and what the asking costs.

Every query is a named method in `Brindle.Client/Queries`, an ordinary LINQ expression over the generated types. A page calls the method and so does the test of it, which makes the list of what Brindle asks one folder long. [Architecture](architecture.md#the-projects-and-what-may-reference-what) shows the workboard's, the first of them.

No query here says whose rows it wants, or which values its caller may read. The server decides both for each caller, and [Security](security.md) covers how.


## A claim

<img src="../Brindle.IntegrationTests/Browser/ScreenshotTests.Claim.verified.png" border="1" alt="A claim's page as a supervisor reads it: the claim and its figures across the top, then notes, documents, payments and repair work, with the customer, the policy and the other people involved down the side">

A claim's page is the claim, its policy, its customer, and up to seven lists: notes, documents, payments, repair work, and the three kinds of other people. Ten queries, and one request. Each is written as it would be alone, and [a batch](/docs/batching.md) carries them:

<!-- snippet: brindleClaimFile -->
<a id='snippet-brindleClaimFile'></a>
```cs
public static async Task<ClaimFile?> ReadClaimFile(this ScryClient client, ScryQuery query, int id, ClaimParts parts, Cancel cancel = default)
{
    var batch = client.Batch();

    // Each terminal hands back a task and sends nothing. The batch is the request, and every
    // task completes when it comes back.
    var claim = query.ClaimById(id).InBatch(batch).SingleOrDefaultAsync();
    var policy = query.PolicyOf(id).InBatch(batch).SingleOrDefaultAsync();
    var customer = query.CustomerOf(id).InBatch(batch).SingleOrDefaultAsync();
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

        return await rows.Take(most).InBatch(batch).ToListAsync();
    }
}
```
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L224-L272' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimFile' title='Start of snippet'>anchor</a></sup>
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
        // The whole page, in one request.
        file = await Client.ReadClaimFile(Query, Id, Parts);
    }
    catch (ScryRequestException exception)
    {
        error = exception.Message;
    }

    loaded = true;
}
```
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L85-L104' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimPage' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L126-L150' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleRootedQueries' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Client/Queries/ClaimFile.cs#L194-L202' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleOfType' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/showcase/Brindle.Web/Pages/ClaimPage.razor.cs#L69-L79' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleClaimParts' title='Start of snippet'>anchor</a></sup>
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
