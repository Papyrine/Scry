/// <summary>
/// The fast response writer's whole contract is byte identity: what the HTTP endpoint streams from
/// projected rows must equal serializing the <see cref="QueryResponse"/> the general path produces —
/// for every result kind, on the plan-cache miss and on the hit, and for strings that stress every
/// escaping path. A mismatch here is a wire break, not a style difference. The sample model has no
/// binary member, so this corpus never diverts; the multipart counterpart of this identity is
/// <c>BinaryTransferTests.FastAndGeneralPathsEmitIdenticalPayloads</c>.
/// </summary>
[NotInParallel(nameof(FastWriterGoldenTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class FastWriterGoldenTests
{
    static WebApplication app = null!;
    static HttpClient http = null!;
    static SqlDatabase<SampleContext> database = null!;

    // Every JSON escaping and encoding path in one list: quotes, backslashes, control characters,
    // multi-codepoint emoji, right-to-left marks, HTML-sensitive text, and a SQL-looking string.
    static string[] naughty =
    [
        """quote " and \ backslash""",
        "line\nbreak\ttab\rreturn",
        "\u0001control\u001Fchars",
        "emoji 👨‍👩‍👧‍👦 and 𝔘𝔫𝔦𝔠𝔬𝔡𝔢",
        "rtl ‏mark and <script>&amp;</script>",
        "'; DROP TABLE Employees;--"
    ];

    [Before(Class)]
    public static async Task StartServer()
    {
        database = await SampleData.Instance.Build();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<SampleContext>(_ => _.UseSqlServer(database.ConnectionString));
        builder.Services.AddScry<SampleContext>(options =>
        {
            options.AddPocoSource(_ => naughty.Select((text, index) => new Sample.Model.Holiday
            {
                Name = text,
                Date = new(2026, 1, index + 1)
            }));
            // Department.Handbook is an [Attachment], and startup refuses a source whose attachment
            // nothing authorizes. No test here fetches it, so an allow-all satisfies the check.
            options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
            options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
            // One batch carries the whole corpus.
            options.MaxBatchSize = 50;
        });

        app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();

        http = app.GetTestClient();
    }

    [After(Class)]
    public static async Task StopServer()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        http.Dispose();
        await database.DisposeAsync();
    }

    public static IEnumerable<(string, string)> Corpus()
    {
        yield return (
            "nested projection with nulls",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"where","predicate":{"$type":"member","path":"Active"}},
              {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name",
                "Status",
                "Created",
                "ManagerId",
                {"name":"Manager","value":{"$type":"node","node":{"$type":"member","path":["Manager","Name"]}}},
                {"name":"Department","value":{"$type":"node","node":{"$type":"member","path":["Department","Name"]}}}]}}]}
            """);
        yield return (
            "naughty strings through a poco source",
            """
            {"version":1,"root":"Holiday","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Date"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name",
                "Date"]}}]}
            """);
        yield return (
            "default projection",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Id"},"descending":false}]}
            """);
        yield return (
            "scalar terminal",
            """
            {"version":1,"root":"Employee","pipeline":[{"$type":"count"}]}
            """);
        // A count is an int and an aggregate is whatever the provider returns for it, which covers both
        // halves of the value writer: a decimal is one of its fast cases, and a date-without-time is
        // handed to the serializer.
        yield return (
            "aggregate scalar terminal",
            """
            {"version":1,"root":"Order","pipeline":[
              {"$type":"aggregate","function":"Sum","selector":{"$type":"member","path":"Amount"}}]}
            """);
        yield return (
            "aggregate scalar over a date",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"aggregate","function":"Max","selector":{"$type":"member","path":"Created"}}]}
            """);
        yield return (
            "all terminal",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"all","predicate":{"$type":"member","path":"Active"}}]}
            """);
        yield return (
            "single row terminal",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
              {"$type":"first","orDefault":false,"predicate":null}]}
            """);
        yield return (
            "null single terminal",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"where","predicate":{"$type":"binary","op":"Equal",
                "left":{"$type":"member","path":"Name"},
                "right":{"$type":"const","value":"Nobody","tag":"String"}}},
              {"$type":"first","orDefault":true,"predicate":null}]}
            """);
        yield return (
            "page envelope",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name"]}},
              {"$type":"page","size":2}]}
            """);
        // The page above has a further page and so mints a cursor. This one asks for more rows than
        // exist, so there is nothing to resume from and the cursor is omitted rather than written as
        // null — the writer's other branch, and a different set of bytes.
        yield return (
            "page envelope with no further page",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name"]}},
              {"$type":"page","size":100}]}
            """);
        // This poco has no key to part its rows with, so a page of it carries no cursor even when a
        // further page exists — the same omission arrived at down a different path.
        yield return (
            "page envelope over a poco source",
            """
            {"version":1,"root":"Holiday","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Date"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name",
                "Date"]}},
              {"$type":"page","size":2}]}
            """);
        yield return (
            "grouped aggregates",
            """
            {"version":1,"root":"Order","pipeline":[
              {"$type":"groupBy","keys":[{"$type":"member","path":"Region"}]},
              {"$type":"select","projection":{"members":[
                "Region",
                {"name":"Total","value":{"$type":"node","node":{"$type":"aggregate","function":"Sum","selector":{"$type":"member","path":"Amount"}}}},
                {"name":"Count","value":{"$type":"node","node":{"$type":"aggregate","function":"Count"}}}]}}]}
            """);
        yield return (
            "distinct projection",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"select","projection":{"members":[
                {"name":"Department","value":{"$type":"node","node":{"$type":"member","path":["Department","Name"]}}}]}},
              {"$type":"distinct"}]}
            """);
        // An object is a depth the writer opens and closes for itself, and an element of a list is a row
        // inside the row, with objects of its own.
        yield return (
            "objects inside an object, some of nobody",
            """
            {"version":1,"root":"Employee","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name",
                {"name":"Manager","value":{"$type":"nested","path":"Manager","projection":{"members":[
                  {"name":"Department","value":{"$type":"nested","path":"Department","projection":{"members":["Name"]}}},
                  "Name",
                  {"name":"Manager","value":{"$type":"nested","path":"Manager","projection":{"members":["Name"]}}}]}}}]}}]}
            """);
        yield return ("a list of objects", Employees("""["Name","Status"]"""));
        yield return ("a list of objects holding objects", Employees(nestedElement));
        yield return (
            "a page of lists of objects holding objects",
            Employees(nestedElement, """,{"$type":"page","size":1}"""));
        yield return (
            "a single row with a list of objects holding objects",
            Employees(nestedElement, """,{"$type":"first","orDefault":false,"predicate":null}"""));
    }

    // Each department with its employees in it, an element of them made of the members given.
    static string Employees(string members, string terminal = "") =>
        $$$$"""
        {"version":1,"root":"Department","pipeline":[
          {"$type":"orderBy","key":{"$type":"member","path":"Name"},"descending":false},
          {"$type":"select","projection":{"members":[
            "Name",
            {"name":"Employees","value":{"$type":"collection","path":"Employees","projection":{"members":{{{{members}}}}}}}]}}{{{{terminal}}}}]}
        """;

    const string nestedElement =
        """
        ["Name",{"name":"Manager","value":{"$type":"nested","path":"Manager","projection":{"members":[
          "Name",{"name":"Department","value":{"$type":"nested","path":"Department","projection":{"members":["Name"]}}}]}}},"Status"]
        """;

    [Test]
    [MethodDataSource(nameof(Corpus))]
    public async Task FastBytesMatchTheGeneralPath(string name, string request)
    {
        var expected = Direct(request);

        // Twice: the first send builds and caches the plan, the second replays it — the writer must
        // be byte-identical on both.
        await Assert.That(await Post(request)).IsEqualTo(expected).Because($"{name} (miss)");
        await Assert.That(await Post(request)).IsEqualTo(expected).Because($"{name} (hit)");
    }

    public static IEnumerable<string> Streamed()
    {
        yield return """
            {"version":1,"root":"Holiday","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Date"},"descending":false},
              {"$type":"select","projection":{"members":[
                "Name",
                "Date"]}}]}
            """;
        yield return Employees(nestedElement);
    }

    [Test]
    [MethodDataSource(nameof(Streamed))]
    public async Task StreamBytesMatchTheGeneralPath(string request)
    {
        var expected = await DirectStream(request);

        using var content = new StringContent(request, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync("/api/query/stream", content);
        var body = await response.Content.ReadAsStringAsync();

        await Assert.That(body).IsEqualTo(expected);
    }

    /// <summary>
    /// A batch envelope is written the same way a single response is, so the same identity has to hold
    /// for it. Every corpus request in one batch — which puts the two entry shapes the row writer does
    /// not produce, a terminal's response and a page, beside the lists — plus a rejected entry and one
    /// whose rejection is attributed to a drifted stamp, so the <c>error</c>, <c>status</c> and
    /// <c>staleClient</c> members are written too.
    /// </summary>
    [Test]
    public async Task BatchBytesMatchTheGeneralPath()
    {
        var queries = Corpus()
            .Select(_ => _.Item2)
            .ToList();
        queries.Add("""{"version":1,"root":"Nonexistent","pipeline":[]}""");
        queries.Add("""{"version":1,"root":"Nonexistent","pipeline":[],"stamp":"not-this-server"}""");

        var batch = $$"""{"version":1,"queries":[{{string.Join(',', queries)}}]}""";
        var expected = DirectBatch(batch);

        await Assert.That(await Post(batch, "/api/query/batch")).IsEqualTo(expected).Because("miss");
        await Assert.That(await Post(batch, "/api/query/batch")).IsEqualTo(expected).Because("hit");
    }

    static async Task<string> Post(string request, string path = "/api/query")
    {
        using var content = new StringContent(request, Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(path, content);
        var body = await response.Content.ReadAsStringAsync();
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(body);
        return body;
    }

    // The general path: the same request through ScryProcessor.Execute — dictionaries, JsonElement,
    // full reflection serialization — rendered exactly as the endpoint would render it.
    static string Direct(string request)
    {
        var parsed = ScryJson.DeserializeRequest(request);
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleContext>();
        return ScryJson.Serialize(processor.Execute(parsed, db, scope.ServiceProvider));
    }

    // The general path for a batch: dictionaries and a JsonElement per entry, then one reflection pass
    // over the envelope that serializes every one of them a second time.
    static string DirectBatch(string request)
    {
        var parsed = ScryJson.DeserializeBatchRequest(request);
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleContext>();
        return ScryJson.Serialize(processor.ExecuteBatch(parsed, db, scope.ServiceProvider));
    }

    static async Task<string> DirectStream(string request)
    {
        var parsed = ScryJson.DeserializeRequest(request);
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleContext>();

        var (begin, rows) = processor.Stream(parsed, db, scope.ServiceProvider);
        var text = new StringBuilder();
        text.Append(ScryJson.Serialize(begin)).Append('\n');
        await foreach (var row in rows)
        {
            text.Append(JsonSerializer.Serialize(row, ScryJson.Options)).Append('\n');
        }

        text.Append(ScryJson.Serialize(new ScryStreamMarker { Kind = ScryStream.End })).Append('\n');
        return text.ToString();
    }
}
