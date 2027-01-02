/// <summary>
/// What happens when a response outgrows the buffer it was being held in. A result that fits is still
/// answered exactly as it always was — whole, with a declared length, and with a failure part-way
/// through it still a 500 carrying a body. One that does not gives up the length and the error, but
/// never a byte and never the ability to tell a truncated answer from a complete one.
/// </summary>
/// <remarks>
/// Every source here is a <c>[QueryablePoco]</c>, so nothing touches a database: the rows are supplied
/// by the fixture, which is also the only way to have a read that fails part-way on demand.
/// </remarks>
[NotInParallel(nameof(ResponseSpillTests))]
[DependsOn<HttpRoundTripTests.StaleClient>(nameof(HttpRoundTripTests.StaleClient.AClientThatDoesNotKnowRetriesInABody), ProceedOnFailure = true)]
public class ResponseSpillTests
{
    // Wide rows, so a few hundred of them clear the default threshold, and distinctive ones, so a
    // truncated body is obvious rather than plausible.
    static IEnumerable<Sample.Model.Holiday> Wide(int count) =>
        Enumerable
            .Range(0, count)
            .Select(index => new Sample.Model.Holiday
            {
                Name = new('w', 200),
                Date = new DateOnly(2030, 1, 1).AddDays(index)
            });

    // The read that dies part-way through being written out: rows arrive, then the source throws.
    static IEnumerable<Sample.Model.Holiday> Exploding(int before)
    {
        foreach (var holiday in Wide(before))
        {
            yield return holiday;
        }

        throw new InvalidOperationException("the read failed part-way");
    }

    const string listRequest =
        """
        {"version":1,"root":"Holiday","pipeline":[
          {"$type":"select","projection":{"members":[
            "Name",
            "Date"]}}]}
        """;

    /// <summary>
    /// The identity the golden corpus pins, asked of a response that stopped being buffered part-way:
    /// draining mid-array must change nothing about the bytes. Twice, because the first send builds the
    /// plan and the second replays it.
    /// </summary>
    [Test]
    public async Task SpilledBytesMatchTheGeneralPath()
    {
        await using var app = await Start(64 * 1024, () => Wide(600));
        using var http = app.GetTestClient();
        var expected = Direct(app, listRequest);

        await Assert.That(expected.Length).IsGreaterThan(64 * 1024).Because("the corpus must actually spill");
        await Assert.That(await Post(http, listRequest)).IsEqualTo(expected).Because("miss");
        await Assert.That(await Post(http, listRequest)).IsEqualTo(expected).Because("hit");
    }

    /// <summary>
    /// The same identity for a batch, which drains between entries but never inside one. Nothing in
    /// this model carries <c>[BinaryTransfer]</c>, which is the only condition under which a batch may
    /// drain at all — its parts would be numbered globally and its envelope arrives last.
    /// </summary>
    [Test]
    public async Task SpilledBatchBytesMatchTheGeneralPath()
    {
        await using var app = await Start(64 * 1024, () => Wide(400));
        using var http = app.GetTestClient();
        var batch = $$"""{"version":1,"queries":[{{listRequest}},{{listRequest}}]}""";
        var expected = DirectBatch(app, batch);

        await Assert.That(expected.Length).IsGreaterThan(64 * 1024).Because("the batch must actually spill");
        await Assert.That(await Post(http, batch, "/api/query/batch")).IsEqualTo(expected).Because("miss");
        await Assert.That(await Post(http, batch, "/api/query/batch")).IsEqualTo(expected).Because("hit");
    }

    // Nothing went out early, so the pending bytes are the whole body and can say how many they are.
    [Test]
    public async Task AResponseThatFitsDeclaresItsLength()
    {
        await using var app = await Start(64 * 1024, () => Wide(3));
        using var http = app.GetTestClient();

        // Headers-first: buffering the content lets the client compute a length of its own, which would
        // report the same number whether or not the response ever declared one.
        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);
        var declared = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsByteArrayAsync();

        using (Assert.Multiple())
        {
            await Assert.That(declared).IsEqualTo(body.Length);
            await Assert.That(response.Headers.TransferEncodingChunked).IsNotEqualTo(true);
        }
    }

    // A length can only describe a whole body, and the first drain is the moment this stops having one.
    [Test]
    public async Task ASpilledResponseDeclaresNoLength()
    {
        await using var app = await Start(64 * 1024, () => Wide(600));
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);
        var declared = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsStringAsync();

        using (Assert.Multiple())
        {
            await Assert.That(declared).IsNull();
            // Given up the length, not a byte of the answer.
            await Assert.That(body).EndsWith("}");
            await Assert.That(body.Length).IsGreaterThan(64 * 1024);
        }
    }

    /// <summary>
    /// Past the threshold the status is long since sent, so a failure has no way to become a 500 — the
    /// answer is truncated instead. What must hold is that a truncated one is never mistakable for a
    /// complete one: the closing stamp is written only after the last row, so its absence is the tell,
    /// and the host may equally tear the connection down before the body is even readable.
    /// </summary>
    [Test]
    public async Task AFailurePastTheWatermarkTruncatesTheResponse()
    {
        await using var app = await Start(1024, () => Exploding(200));
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);

        string? body = null;
        try
        {
            body = await response.Content.ReadAsStringAsync();
        }
        catch (Exception)
        {
            // The other way a truncation presents: the body ended before the host said it would.
        }

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(body is null || !body.Contains("\"stamp\"")).IsTrue().Because($"a truncated response must not look complete, but was: {body}");
        }
    }

    /// <summary>
    /// The other side of the same coin, and the one that pins that the threshold did not quietly turn
    /// every failure into a truncation: a result that never reached it is still answered as an error
    /// with a body, exactly as every result was before spilling existed.
    /// </summary>
    [Test]
    public async Task AFailureBeforeTheWatermarkIsStillAnError()
    {
        await using var app = await Start(64 * 1024, () => Exploding(2));
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest);
        var body = await response.Content.ReadAsStringAsync();

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
            await Assert.That(body).Contains("Query execution failed.");
        }
    }

    // Zero holds every response whole, which is what every response was before there was a threshold.
    [Test]
    public async Task HoldsEveryResponseWholeWhenTheThresholdIsZero()
    {
        await using var app = await Start(0, () => Wide(600));
        using var http = app.GetTestClient();

        // Headers-first, as AResponseThatFitsDeclaresItsLength reads them: a buffered body would be
        // given a length by the client whether or not the server declared one.
        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);
        var declared = response.Content.Headers.ContentLength;
        var body = await response.Content.ReadAsByteArrayAsync();

        using (Assert.Multiple())
        {
            await Assert.That(body.Length).IsGreaterThan(64 * 1024).Because("the default threshold would have spilled it");
            await Assert.That(declared).IsEqualTo(body.Length);
            await Assert.That(response.Headers.TransferEncodingChunked).IsNotEqualTo(true);
        }
    }

    // Nothing has gone out, so a response past MaxResponseBytes is still a status with a body saying why.
    [Test]
    public async Task AResponsePastTheLimitBeforeTheWatermarkIsRefused()
    {
        await using var app = await Start(64 * 1024, () => Wide(3), maxResponseBytes: 300);
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest);
        var body = await response.Content.ReadAsStringAsync();

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(body).Contains("larger than this server allows (300 bytes)");
        }
    }

    /// <summary>
    /// Past the threshold the limit can only truncate, as any failure there does — and it is counted
    /// over what was sent, not what is held, or a response that drains would never reach it.
    /// </summary>
    [Test]
    public async Task AResponsePastTheLimitAfterTheWatermarkIsTruncated()
    {
        await using var app = await Start(1024, () => Wide(600), maxResponseBytes: 32 * 1024);
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);

        string? body = null;
        try
        {
            body = await response.Content.ReadAsStringAsync();
        }
        catch (Exception)
        {
            // The other way a truncation presents: the body ended before the host said it would.
        }

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(body is null || !body.Contains("\"stamp\"")).IsTrue().Because($"a truncated response must not look complete, but was: {body?.Length} chars");
            await Assert.That(body is null || body.Length <= 32 * 1024).IsTrue().Because("nothing past the limit may be sent");
        }
    }

    // A list at its limit is the answer it would be with none, whether or not it is held whole.
    [Test]
    [Arguments(3)]
    [Arguments(600)]
    public async Task AListAtItsRowLimitIsAnsweredWhole(int rows)
    {
        await using var app = await Start(64 * 1024, () => Wide(rows), maxListRows: rows);
        await using var unlimited = await Start(64 * 1024, () => Wide(rows));
        using var http = app.GetTestClient();

        await Assert.That(await Post(http, listRequest)).IsEqualTo(Direct(unlimited, listRequest));
    }

    // One row over, and nothing has gone out, so it is a status with a body saying why.
    [Test]
    public async Task AListPastItsRowLimitBeforeTheWatermarkIsRefused()
    {
        await using var app = await Start(64 * 1024, () => Wide(4), maxListRows: 3);
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest);
        var error = ScryJson.TryDeserializeError(await response.Content.ReadAsStringAsync());

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
            await Assert.That(error?.Code).IsEqualTo(ScryErrorCode.Validation);
            await Assert.That(error?.Error).IsEqualTo(tooManyRows);
            await Assert.That(response.Headers.ETag).IsNull();
        }
    }

    /// <summary>
    /// Past the threshold the limit can only truncate, as any failure there does. One row over is the
    /// closest a truncated list comes to being the whole of one: every row it may hold has been read, and
    /// all that is missing is the end.
    /// </summary>
    [Test]
    public async Task AListPastItsRowLimitAfterTheWatermarkIsTruncated()
    {
        await using var app = await Start(1024, () => Wide(601), maxListRows: 600);
        using var http = app.GetTestClient();

        using var response = await Send(http, listRequest, HttpCompletionOption.ResponseHeadersRead);

        // Read as it arrives, since how it ends is that the rest of it does not
        var received = new MemoryStream();
        var broken = false;
        try
        {
            await (await response.Content.ReadAsStreamAsync()).CopyToAsync(received);
        }
        catch (Exception)
        {
            broken = true;
        }

        var body = Encoding.UTF8.GetString(received.ToArray());
        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(broken).IsTrue().Because("the connection has to say the response did not end");
            await Assert.That(body).StartsWith("{\"version\":1,\"kind\":\"List\",\"payload\":[");
            await Assert.That(body).DoesNotContain("]").Because("the list is never closed");
            await Assert.That(body).DoesNotContain(new DateOnly(2030, 1, 1).AddDays(600).ToString("yyyy-MM-dd")).Because("the row past the limit is not sent");
        }
    }

    /// <summary>
    /// The client's side of the same answer, over a socket: what it is handed is a failure and never the
    /// rows that had arrived.
    /// </summary>
    [Test]
    public async Task ATruncatedListIsNeverHandedToAClientAsAWholeOne()
    {
        await using var app = await Start(1024, () => Wide(601), maxListRows: 600, overSocket: true);
        using var http = new HttpClient();
        http.BaseAddress = new(app.Urls.Single());
        var query = new ScryQuery(ScryClient.ForHttp(http, "/api/query"));

        List<HolidayQueryModel>? rows = null;
        var exception = await Assert.ThrowsAsync<Exception>(async () => rows = await query.Holiday.ToListAsync());

        using (Assert.Multiple())
        {
            await Assert.That(rows).IsNull();
            await Assert.That(exception).IsTypeOf<HttpIOException>();
        }
    }

    // Each entry has a limit of its own, and one that is past it is refused alone. An entry is held whole
    // whatever the batch around it is doing, so it is never a truncated one.
    [Test]
    [Arguments(64 * 1024)]
    [Arguments(64)]
    public async Task ABatchRefusesTheListPastItsRowLimitAndAnswersTheRest(int threshold)
    {
        await using var app = await Start(threshold, () => Wide(4), maxListRows: 3);
        using var http = app.GetTestClient();
        const string few =
            """
            {"version":1,"root":"Holiday","pipeline":[
              {"$type":"orderBy","key":{"$type":"member","path":"Date"},"descending":false},
              {"$type":"take","count":3},
              {"$type":"select","projection":{"members":["Date"]}}]}
            """;

        var body = await Post(http, $$"""{"version":1,"queries":[{{few}},{{listRequest}},{{few}}]}""", "/api/query/batch");

        var results = ScryJson.DeserializeBatchResponse(body).Results;
        using (Assert.Multiple())
        {
            await Assert.That(results.Select(_ => _.Response?.Payload.GetArrayLength())).IsEquivalentTo(new int?[] {3, null, 3}, CollectionOrdering.Matching);
            await Assert.That(results[1].Error).IsEqualTo(tooManyRows);
            await Assert.That(results[1].Code).IsEqualTo(ScryErrorCode.Validation);
        }
    }

    // A stream has a limit of its own, and holds nothing of what it sends.
    [Test]
    public async Task AStreamIsNotHeldToTheRowLimitOfAList()
    {
        await using var app = await Start(64 * 1024, () => Wide(10), maxListRows: 3);
        using var http = app.GetTestClient();

        var lines = (await Post(http, listRequest, "/api/query/stream")).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // The marker each end of it
        await Assert.That(lines.Length).IsEqualTo(12);
    }

    const string tooManyRows = "The query returned more than the maximum of 3 rows in one list. Ask for fewer rows, or page it.";

    static async Task<string> Post(HttpClient http, string request, string path = "/api/query")
    {
        using var response = await Send(http, request, path: path);
        var body = await response.Content.ReadAsStringAsync();
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK).Because(body);
        return body;
    }

    static Task<HttpResponseMessage> Send(
        HttpClient http,
        string request,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
        string path = "/api/query")
    {
        var message = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(request, Encoding.UTF8, "application/json")
        };
        return http.SendAsync(message, completion);
    }

    // The general path: the same request through ScryProcessor.Execute, which buffers whatever the
    // threshold says and so is the fixed point the written bytes are compared against.
    static string Direct(WebApplication app, string request)
    {
        var parsed = ScryJson.DeserializeRequest(request);
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleContext>();
        return ScryJson.Serialize(processor.Execute(parsed, db, scope.ServiceProvider));
    }

    // The general path for a batch: a JsonElement per entry, then one reflection pass over the envelope
    // that serializes every one of them a second time.
    static string DirectBatch(WebApplication app, string request)
    {
        var parsed = ScryJson.DeserializeBatchRequest(request);
        var processor = app.Services.GetRequiredService<ScryProcessor>();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SampleContext>();
        return ScryJson.Serialize(processor.ExecuteBatch(parsed, db, scope.ServiceProvider));
    }

    // A server per test, because the threshold is fixed at startup and so is the source that fails.
    // The connection string is never opened: every query here reads the poco source.
    static async Task<WebApplication> Start(
        int threshold,
        Func<IEnumerable<Sample.Model.Holiday>> rows,
        int? maxResponseBytes = null,
        int? maxListRows = null,
        bool overSocket = false)
    {
        var builder = WebApplication.CreateBuilder();
        if (overSocket)
        {
            builder.WebHost.UseUrls("http://127.0.0.1:0");
        }
        else
        {
            builder.WebHost.UseTestServer();
        }

        builder.Services.AddDbContext<SampleContext>(
            _ => _.UseSqlServer("Server=(localdb)\\ScryUnused;Database=ScryUnused"));
        builder.Services.AddScry<SampleContext>(options =>
        {
            options.ResponseSpillThreshold = threshold;
            options.MaxResponseBytes = maxResponseBytes;
            options.MaxListRows = maxListRows;
            options.AddPocoSource(_ => rows());
            // Department.Handbook is an [Attachment], and startup refuses a source whose attachment
            // nothing authorizes. No test here fetches it, so an allow-all satisfies the check.
            options.AddAttachmentPolicy<Sample.Model.Department, AllowAttachmentPolicy>();
            options.AddAttachmentPolicy<Sample.Model.Employee, AllowPhotoAttachmentPolicy>();
        });

        var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        return app;
    }
}
