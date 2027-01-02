/// <summary>
/// A batch asked as a URL: the same answer as the same batch in a body, under one tag a caller can ask
/// about it with, and under none wherever the whole of it might be answered differently next time.
/// </summary>
[NotInParallel(nameof(BatchUrlTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class BatchUrlTests
{
    record NameRow(string Name);

    static SqlDatabase<SampleContext> database = null!;

    [Before(Class)]
    public static async Task BuildDatabase() =>
        database = await SampleData.Instance.Build();

    [After(Class)]
    public static async Task DropDatabase() =>
        await database.DisposeAsync();

    static readonly QueryRequest departments = QueryRequest.Create("Department", [new CountOp()]);

    static readonly QueryRequest holidays = Names("Holiday");

    // Passwords sent, which no cache may keep.
    static readonly QueryRequest passwords = QueryRequest.Create(
        "Employee",
        [new SelectOp(new([new("Password", new NodeValue(new MemberNode(["Password"])))]))]);

    // A password compared, which no URL may carry.
    static readonly QueryRequest compared = ScryJson.DeserializeRequest(
        """
        {
          "version": 1,
          "root": "Employee",
          "pipeline": [
            {
              "$type": "where",
              "predicate": {
                "$type": "binary",
                "op": "Equal",
                "left": { "$type": "member", "path": "Password" },
                "right": { "$type": "const", "value": "hunter2", "tag": "String" }
              }
            },
            { "$type": "count" }
          ]
        }
        """);

    static readonly QueryRequest unknown = QueryRequest.Create("Secret", [new CountOp()]);

    // A page's queries are one request a cache can identify: they leave as a URL, and come back as they
    // would have in answer to a body.
    [Test]
    public async Task ABatchTravelsAsAUrl()
    {
        await using var server = await Server.Start();
        var client = ScryClient.ForHttp(server.Http, "/api/query");
        var query = new ScryQuery(client);
        var batch = client.Batch();

        var names = query.Department
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name))
            .InBatch(batch)
            .ToListAsync();
        var count = query.Employee
            .InBatch(batch)
            .CountAsync();

        await batch.SendAsync();

        using (Assert.Multiple())
        {
            await Assert.That(server.Asked).IsEquivalentTo(["GET /api/query/batch"], CollectionOrdering.Matching);
            await Assert.That((await names).Select(_ => _.Name)).IsEquivalentTo(["Engineering", "Sales"], CollectionOrdering.Matching);
            await Assert.That(await count).IsEqualTo(4);
        }
    }

    [Test]
    public async Task AUrlAndABodyAreAnsweredAlike()
    {
        await using var server = await Server.Start();

        using var byUrl = await server.Get([departments, holidays, unknown]);
        using var byBody = await server.Post([departments, holidays, unknown]);

        using (Assert.Multiple())
        {
            await Assert.That(byUrl.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(await byUrl.Content.ReadAsStringAsync()).IsEqualTo(await byBody.Content.ReadAsStringAsync());
            // A body is nobody's cache entry, so it is given neither.
            await Assert.That(byBody.Headers.CacheControl).IsNull();
            await Assert.That(byBody.Headers.ETag).IsNull();
        }
    }

    // One tag for all of it. While nothing has changed the whole batch is answered with a status and no
    // query is run; once anything has, all of it is answered again, under another tag.
    [Test]
    public async Task ABatchAskedAgainIsNotModified()
    {
        await using var server = await Server.Start();

        using var first = await server.Get([departments, holidays]);
        var ran = server.Ran;
        using var second = await server.Get([departments, holidays], first.Headers.ETag);

        using (Assert.Multiple())
        {
            await Assert.That(first.Headers.CacheControl!.ToString()).IsEqualTo("no-cache, private");
            await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(second.Headers.CacheControl!.ToString()).IsEqualTo("no-cache, private");
            await Assert.That(second.Headers.ETag).IsEqualTo(first.Headers.ETag);
            await Assert.That(await second.Content.ReadAsStringAsync()).IsEmpty();
            await Assert.That(server.Ran).IsEqualTo(ran);
        }

        server.Freshness = "2";
        using var third = await server.Get([departments, holidays], first.Headers.ETag);

        using (Assert.Multiple())
        {
            await Assert.That(third.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(third.Headers.ETag).IsNotEqualTo(first.Headers.ETag);
        }
    }

    // A page is asked for by a cursor another page gave, and that is the same cursor each time, so a
    // page after and a page before are each one URL and can each be told that they still stand.
    [Test]
    public async Task APageIsNotModifiedEitherWay()
    {
        await using var server = await Server.Start();

        var first = await Payload(server, cursor: null);
        var second = await Payload(server, Cursor(first, "cursor"));

        using var after = await server.Get([Page(Cursor(first, "cursor"))]);
        using var before = await server.Get([Page(Cursor(second, "previous"))]);
        using var afterAgain = await server.Get([Page(Cursor(await Payload(server, cursor: null), "cursor"))], after.Headers.ETag);
        using var beforeAgain = await server.Get([Page(Cursor(await Payload(server, Cursor(first, "cursor")), "previous"))], before.Headers.ETag);

        using (Assert.Multiple())
        {
            await Assert.That(before.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(before.Headers.ETag).IsNotEqualTo(after.Headers.ETag);
            await Assert.That(afterAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
            await Assert.That(beforeAgain.StatusCode).IsEqualTo(HttpStatusCode.NotModified);
        }

        static QueryRequest Page(string? cursor) =>
            QueryRequest.Create("Employee", [new OrderByOp(new MemberNode(["Name"]), Descending: false), new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))])), new PageOp(Size: 2, cursor)]);

        static async Task<JsonElement> Payload(Server server, string? cursor)
        {
            using var response = await server.Get([Page(cursor)]);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("results")[0].GetProperty("response").GetProperty("payload");
        }

        static string Cursor(JsonElement payload, string way) =>
            payload.GetProperty(way).GetString()!;
    }

    // The tag is of these queries in this order, and stands for no others: not one of them alone, and
    // not the same ones the other way about.
    [Test]
    public async Task ATagStandsForOneBatchOnly()
    {
        await using var server = await Server.Start();

        using var first = await server.Get([departments, holidays]);
        using var turned = await server.Get([holidays, departments], first.Headers.ETag);
        using var fewer = await server.Get([departments], first.Headers.ETag);

        using (Assert.Multiple())
        {
            await Assert.That(turned.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(fewer.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }
    }

    // An entry that was refused or failed is the one part of an answer that can come out differently
    // with no row changed, so a batch holding one is kept by nobody, wherever in it the entry stands.
    // The others are still answered.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    public async Task ABatchWithARefusedEntryIsKeptByNobody(int position)
    {
        await using var server = await Server.Start();
        List<QueryRequest> queries = [departments, holidays];
        queries.Insert(position, unknown);

        using var response = await server.Get([.. queries]);
        var results = await Results(response);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Headers.CacheControl!.ToString()).IsEqualTo("no-store");
            await Assert.That(response.Headers.ETag).IsNull();
            await Assert.That(results.Count(_ => _.Response is not null)).IsEqualTo(2);
            await Assert.That(results[position].Status).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    [Test]
    public async Task ABatchWithAFailedEntryIsKeptByNobody()
    {
        await using var server = await Server.Start(rows: Exploding);

        using var response = await server.Get([departments, holidays]);
        var results = await Results(response);

        using (Assert.Multiple())
        {
            await Assert.That(results[0].Response).IsNotNull();
            await Assert.That(results[1].Status).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That(response.Headers.CacheControl!.ToString()).IsEqualTo("no-store");
            await Assert.That(response.Headers.ETag).IsNull();
        }
    }

    // What one entry may not leave on a disk, the batch may not: they are one response.
    [Test]
    [Arguments(0)]
    [Arguments(1)]
    public async Task ABatchReturningASensitiveMemberIsKeptByNobody(int position)
    {
        await using var server = await Server.Start();
        List<QueryRequest> queries = [departments];
        queries.Insert(position, passwords);

        using var response = await server.Get([.. queries]);

        using (Assert.Multiple())
        {
            await Assert.That((await Results(response)).All(_ => _.Response is not null)).IsTrue();
            await Assert.That(response.Headers.CacheControl!.ToString()).IsEqualTo("no-store");
            await Assert.That(response.Headers.ETag).IsNull();
        }
    }

    // The entries shared a URL, so the one that should not have been in it refuses them all, before any
    // has run, and says what to do about it. In a body the same batch is answered.
    [Test]
    public async Task ABatchComparingASensitiveMemberIsRefusedInAUrl()
    {
        await using var server = await Server.Start();

        using var byUrl = await server.Get([departments, compared, holidays]);
        var error = ScryJson.TryDeserializeError(await byUrl.Content.ReadAsByteArrayAsync());
        var ran = server.Ran;
        using var byBody = await server.Post([departments, compared, holidays]);

        using (Assert.Multiple())
        {
            await Assert.That(byUrl.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(byUrl.Headers.CacheControl!.NoStore).IsTrue();
            await Assert.That(error!.RequiresBody).IsTrue();
            await Assert.That(error.Error).DoesNotContain("Password");
            await Assert.That(ran).IsEqualTo(0);
            await Assert.That((await Results(byBody)).All(_ => _.Response is not null)).IsTrue();
        }
    }

    // And the client knows it before it is told: no URL is ever made of that batch.
    [Test]
    public async Task ABatchComparingASensitiveMemberTravelsAsABody()
    {
        await using var server = await Server.Start();
        var client = ScryClient.ForHttp(server.Http, "/api/query");
        var query = new ScryQuery(client);
        var batch = client.Batch();

        var count = query.Department.InBatch(batch).CountAsync();
        var matching = query.Employee.Where(_ => _.Password == "hunter2").InBatch(batch).CountAsync();
        await batch.SendAsync();

        using (Assert.Multiple())
        {
            await Assert.That(server.Asked).IsEquivalentTo(["POST /api/query/batch"], CollectionOrdering.Matching);
            await Assert.That(await count).IsEqualTo(2);
            await Assert.That(await matching).IsEqualTo(0);
        }
    }

    // A refusal of the envelope is an answer to nothing, so it is never kept either.
    [Test]
    public async Task ABatchPastItsLimitIsRefusedAndNotKept()
    {
        await using var server = await Server.Start();

        using var response = await server.Get([.. Enumerable.Repeat(departments, 200)]);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(await response.Content.ReadAsStringAsync()).Contains("more than the maximum of");
            await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
            await Assert.That(response.Headers.ETag).IsNull();
        }
    }

    // The URL of one query asks the batch route for nothing, and the other way about.
    [Test]
    public async Task AQueryIsNotABatchNorABatchAQuery()
    {
        await using var server = await Server.Start();

        using var query = await server.Http.GetAsync($"/api/query/batch?{QueryUrl.Parameter}={QueryUrl.Encode(departments)}");
        using var batch = await server.Http.GetAsync($"/api/query?{QueryUrl.Parameter}={QueryUrl.Encode(QueryBatchRequest.Create([departments]))}");

        using (Assert.Multiple())
        {
            await Assert.That(query.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(batch.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    static QueryRequest Names(string root) =>
        QueryRequest.Create(
            root,
            [new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))]);

    static IEnumerable<Sample.Model.Holiday> Exploding()
    {
        yield return new()
        {
            Name = "New Year's Day",
            Date = new(2030, 1, 1)
        };

        throw new InvalidOperationException("the read failed part-way");
    }

    static async Task<IReadOnlyList<QueryBatchResult>> Results(HttpResponseMessage response) =>
        ScryJson.DeserializeBatchResponse(await response.Content.ReadAsStringAsync()).Results;

    sealed class Server(WebApplication app) :
        IAsyncDisposable
    {
        HttpClient? http;

        public HttpClient Http => http ??= app.GetTestClient();

        // How each request travelled, which the rows alone could not say.
        public List<string> Asked { get; } = [];

        // How many queries were run: one policy is asked for each.
        public int Ran { get; private set; }

        public string Freshness { get; set; } = "1";

        public static async Task<Server> Start(Func<IEnumerable<Sample.Model.Holiday>>? rows = null)
        {
            Server? server = null;
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddDbContext<SampleContext>(_ => _.UseSqlServer(database.ConnectionString));
            builder.Services.AddScry<SampleContext>(options =>
            {
                options.AddPocoSource(_ =>
                {
                    server!.Ran++;
                    return rows?.Invoke() ?? Sample.Model.Holiday.Seed();
                });
                options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
                options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
                options.QueryFreshness = (_, _) => new(server!.Freshness);
                options.CacheScope = _ => "tenant";
            });

            var app = builder.Build();
            server = new(app);
            app.Use((context, next) =>
            {
                server.Asked.Add($"{context.Request.Method} {context.Request.Path}");
                return next();
            });
            app.MapScry("/api/query");
            await app.StartAsync();
            return server;
        }

        public async Task<HttpResponseMessage> Get(QueryRequest[] queries, System.Net.Http.Headers.EntityTagHeaderValue? tag = null)
        {
            var encoded = QueryUrl.Encode(QueryBatchRequest.Create(queries));
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/query/batch?{QueryUrl.Parameter}={encoded}");
            if (tag is not null)
            {
                request.Headers.IfNoneMatch.Add(tag);
            }

            return await Http.SendAsync(request);
        }

        public async Task<HttpResponseMessage> Post(QueryRequest[] queries)
        {
            using var content = new StringContent(ScryJson.Serialize(QueryBatchRequest.Create(queries)), Encoding.UTF8, "application/json");
            return await Http.PostAsync("/api/query/batch", content);
        }

        public async ValueTask DisposeAsync()
        {
            http?.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
