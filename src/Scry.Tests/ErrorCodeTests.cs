/// <summary>
/// What a non-success response says about itself, and what the client does with it. The code is the
/// part a client branches on — the message is for a person — so every answer the endpoints give has
/// one, and the two that have a specific remedy keep exceptions of their own.
/// </summary>
public class ErrorCodeTests
{
    [Test]
    [Arguments(ScryErrorCode.WireFormat)]
    [Arguments(ScryErrorCode.Validation)]
    [Arguments(ScryErrorCode.UnsupportedMedia)]
    [Arguments(ScryErrorCode.ExecutionFailed)]
    [Arguments(ScryErrorCode.InvalidCursor)]
    [Arguments(ScryErrorCode.UnlistedQuery)]
    public async Task ACodeWithNoRemedyOfItsOwnKeepsTheRequestException(ScryErrorCode code)
    {
        var client = StubbedClient(_ => Failure(HttpStatusCode.BadRequest, "nope", code));

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => Count(client)))!;
        await Assert.That(exception.Code).IsEqualTo(code);
    }

    // The two the client acts on rather than reports: one prompts a reload, the other is final.
    [Test]
    public async Task TheStaleClientCodeIsItsOwnException() =>
        await Assert.ThrowsExactlyAsync<ScryStaleClientException>(
            () => Count(StubbedClient(_ => Failure(HttpStatusCode.BadRequest, "drifted", ScryErrorCode.StaleClient))));

    [Test]
    public async Task TheForbiddenCodeIsItsOwnException() =>
        await Assert.ThrowsExactlyAsync<ScryPermissionException>(
            () => Count(StubbedClient(_ => Failure(HttpStatusCode.Forbidden, "denied", ScryErrorCode.Forbidden))));

    // A 403 from something in the way is not a policy denial: the endpoint says so with a code, and
    // nothing else gets to claim one. Without a code there is only the status to report.
    [Test]
    public async Task AForbiddenStatusWithoutTheCodeIsNotADenial()
    {
        var client = StubbedClient(
            _ => new(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("""{"error":"blocked by the gateway"}""")
            });

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => Count(client)))!;
        using (Assert.Multiple())
        {
            await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Unknown);
            await Assert.That(exception.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        }
    }

    [Test]
    public async Task ABodyThatIsNotAnErrorCarriesNoCode()
    {
        var client = StubbedClient(
            _ => new(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("<html>502 from a proxy</html>")
            });

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => Count(client)))!;
        using (Assert.Multiple())
        {
            await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Unknown);
            await Assert.That(exception.Body).Contains("502 from a proxy");
        }
    }

    /// <summary>
    /// The guard on the two being different axes. A client generated before a member was marked
    /// <c>[Sensitive]</c> is exactly the client that asks for it in a URL, so the refusal it gets is
    /// attributed to the stamp <em>and</em> carries <c>requiresBody</c> — and re-sending in a body is
    /// still the answer. Folding the flag into the code would make this one a stale-client failure
    /// with no retry, which is the query failing where it used to succeed.
    /// </summary>
    [Test]
    public async Task ARequiresBodyRefusalIsRetriedEvenWhenItIsAlsoAttributedToDrift()
    {
        List<HttpMethod> methods = [];
        var client = StubbedClient(
            request =>
            {
                methods.Add(request.Method);
                if (request.Method == HttpMethod.Get)
                {
                    return Failure(HttpStatusCode.BadRequest, "send it in a body", ScryErrorCode.StaleClient, requiresBody: true);
                }

                return Scalar(3);
            });

        await Assert.That(await Count(client)).IsEqualTo(3);
        await Assert.That(methods).IsEquivalentTo([HttpMethod.Get, HttpMethod.Post], CollectionOrdering.Matching);
    }

    /// <summary>
    /// A code from a server newer than this client is read as no code at all, and nothing else of
    /// the error is lost: the client cannot act on a code it does not have, and the status and the
    /// message still say what happened.
    /// </summary>
    [Test]
    public async Task ACodeThisClientDoesNotKnowReadsAsUnknown()
    {
        var client = StubbedClient(
            _ => new(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("""{"error":"something new","code":"RateLimited"}""")
            });

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(() => Count(client)))!;
        using (Assert.Multiple())
        {
            await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Unknown);
            await Assert.That(exception.Body).Contains("something new");
            await Assert.That(exception.Message).Contains("something new");
        }
    }

    // In a batch the code is in the envelope, beside every other entry's answer. One entry's code
    // this client does not know must not cost the entries it does.
    [Test]
    public async Task ABatchEntryWithACodeThisClientDoesNotKnowLeavesTheOthersRead()
    {
        var response = ScryJson.DeserializeBatchResponse(
            """{"version":1,"results":[{"response":{"version":1,"kind":"Scalar","payload":3}},{"error":"something new","status":"BadRequest","code":"RateLimited"}]}""");

        using (Assert.Multiple())
        {
            await Assert.That(response.Results.Count).IsEqualTo(2);
            await Assert.That(response.Results[1].Code).IsEqualTo(ScryErrorCode.Unknown);
            await Assert.That(response.Results[1].Error).IsEqualTo("something new");
        }
    }

    // A cursor the server will not resume from says so, however it came to be refused, alone or as
    // one entry of a batch: the remedy is the first page again, which no other rejection shares.
    [Test]
    public async Task ARefusedCursorHasACodeOfItsOwn()
    {
        await using var context = TestContext.CreateSeeded();
        var client = BatchingClientFor(context);
        var paged = client.Source<Employee>("Employee").OrderBy(_ => _.Id);

        // Sent alone the in-process transport hands the server's own exception back, which the endpoint
        // classifies.
        var alone = (await Assert.ThrowsExactlyAsync<ScryValidationException>(() => paged.ToPageAsync(2, "not-a-cursor")))!;

        var batch = client.Batch();
        var entry = paged.InBatch(batch).ToPageAsync(2, "not-a-cursor");
        await batch.SendAsync();
        var batched = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await entry))!;

        using (Assert.Multiple())
        {
            await Assert.That(ErrorCodes.Classify(alone)).IsEqualTo(ScryErrorCode.InvalidCursor);
            await Assert.That(batched.Code).IsEqualTo(ScryErrorCode.InvalidCursor);
            await Assert.That(batched.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        }
    }

    // The batch reports an entry exactly as the same query sent alone would, codes included.
    [Test]
    public async Task ARejectedBatchEntryCarriesTheCodeItWouldHaveAlone()
    {
        await using var context = TestContext.CreateSeeded();
        var client = BatchingClientFor(context);
        var batch = client.Batch();

        var rejected = client.Source<Employee>("Missing")
            .InBatch(batch)
            .CountAsync();

        await batch.SendAsync();

        var exception = (await Assert.ThrowsExactlyAsync<ScryRequestException>(async () => await rejected))!;
        await Assert.That(exception.Code).IsEqualTo(ScryErrorCode.Validation);
    }

    static ScryClient BatchingClientFor(TestContext context) =>
        new(
            (request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)),
            batchTransport: (request, _) => Task.FromResult(SharedProcessor.Instance.ExecuteBatch(request, context)));

    static Task<int> Count(ScryClient client) =>
        client.Source<Employee>("Employee", ["Name"]).CountAsync();

    static HttpResponseMessage Failure(
        HttpStatusCode status,
        string message,
        ScryErrorCode code,
        bool requiresBody = false) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(
                    new ScryError(message)
                    {
                        Code = code,
                        RequiresBody = requiresBody
                    },
                    ScryJson.Options))
        };

    static HttpResponseMessage Scalar(int value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                ScryJson.Serialize(
                    QueryResponse.Create(ResultKind.Scalar, JsonSerializer.SerializeToElement(value))))
        };

    static ScryClient StubbedClient(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var http = new HttpClient(new StubHandler(respond))
        {
            BaseAddress = new("http://localhost")
        };

        return ScryClient.ForHttp(http, "/api/query");
    }

    sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) :
        HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel) =>
            Task.FromResult(respond(request));
    }
}
