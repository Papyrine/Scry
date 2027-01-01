/// <summary>
/// What a client does once a GET has been refused: answered 405, or refused by a hop in front of the
/// server for its length. The fallback is meant to happen once for the life of the client, and the
/// budget every response advertises must not re-open it.
/// </summary>
public class UrlFallbackTests
{
    // A gateway in front of a normally configured server blocks GET; the server's own responses still
    // advertise a budget. The budget once restored the URL form after every fallback, so every query
    // cost a GET, a 405, and a POST.
    [Test]
    public async Task A405IsRememberedPastTheAdvertisedBudget()
    {
        var methods = new List<HttpMethod>();
        var client = Stubbed(request =>
        {
            methods.Add(request.Method);
            var response = request.Method == HttpMethod.Get
                ? new(HttpStatusCode.MethodNotAllowed)
                : Scalar(3);
            response.Headers.TryAddWithoutValidation(WireFormat.UrlLimitHeader, "4096");
            return response;
        });

        await client.Source<NameOnly>("Employee", ["Name"]).CountAsync();
        await client.Source<NameOnly>("Employee", ["Name"]).CountAsync();

        await Assert.That(methods).IsEquivalentTo([HttpMethod.Get, HttpMethod.Post, HttpMethod.Post], CollectionOrdering.Matching);
    }

    // IIS's request filtering refuses a query string past 2048 characters with a 404 of its own, which
    // carries none of Scry's headers, while the server behind it advertises the default budget. The
    // refused query is re-asked as a body; one as long goes straight to a body after it, whatever the
    // server keeps advertising; and a short one is still asked as a URL, so it keeps its caching.
    [Test]
    public async Task AUrlRefusedInFrontOfTheServerIsReaskedAsABodyAndRemembered()
    {
        var methods = new List<HttpMethod>();
        var refused = 0;
        var client = Stubbed(_ =>
        {
            methods.Add(_.Method);
            var query = _.RequestUri!.Query;
            if (_.Method == HttpMethod.Get &&
                query.Length > 1000)
            {
                refused = query.Length - $"?{QueryUrl.Parameter}=".Length;
                return new(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("<html><body><h2>404 - File or directory not found.</h2></body></html>", Encoding.UTF8, "text/html")
                };
            }

            var response = Scalar(3);
            response.Headers.TryAddWithoutValidation(WireFormat.UrlLimitHeader, "4096");
            return response;
        });
        var name = Incompressible(2000);

        await client.Source<NameOnly>("Employee", ["Name"]).Where(_ => _.Name == name).CountAsync();
        await client.Source<NameOnly>("Employee", ["Name"]).Where(_ => _.Name == name).CountAsync();
        await client.Source<NameOnly>("Employee", ["Name"]).Where(_ => _.Name == "Alice").CountAsync();

        await Assert.That(methods).IsEquivalentTo([HttpMethod.Get, HttpMethod.Post, HttpMethod.Post, HttpMethod.Get], CollectionOrdering.Matching);
        await Assert.That(client.QueryUrlLimit).IsEqualTo(refused - 1);
    }

    // What the server itself refused carries its headers, and what authentication in front of it
    // refused would be refused the same way as a body; neither is asked again
    [Test]
    [Arguments(HttpStatusCode.NotFound, true)]
    [Arguments(HttpStatusCode.BadRequest, true)]
    [Arguments(HttpStatusCode.Unauthorized, false)]
    [Arguments(HttpStatusCode.Forbidden, false)]
    public async Task ARefusalABodyWouldNotGetPastIsNotReasked(HttpStatusCode status, bool fromScry)
    {
        var methods = new List<HttpMethod>();
        var client = Stubbed(_ =>
        {
            methods.Add(_.Method);
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(ScryJson.Serialize(new ScryError("Refused")), Encoding.UTF8, "application/json")
            };
            if (fromScry)
            {
                response.Headers.TryAddWithoutValidation(WireFormat.UrlLimitHeader, "4096");
            }

            return response;
        });

        await Assert.ThrowsAsync<Exception>(() => client.Source<NameOnly>("Employee", ["Name"]).CountAsync());

        await Assert.That(methods).IsEquivalentTo([HttpMethod.Get], CollectionOrdering.Matching);
        await Assert.That(client.QueryUrlLimit).IsEqualTo(QueryUrl.MaxLength);
    }

    // A batch is asked as a query is, by the same rules: as a URL where it fits, as a body where a hop
    // refused the URL, and as a body from then on. What is learned from one is learned for both.
    [Test]
    public async Task ABatchRefusedForItsUrlIsReaskedAsABodyAndRemembered()
    {
        var asked = new List<string>();
        var client = Stubbed(_ =>
        {
            asked.Add($"{_.Method} {_.RequestUri!.AbsolutePath}");
            if (_.Method == HttpMethod.Get)
            {
                return new(HttpStatusCode.MethodNotAllowed);
            }

            if (_.RequestUri.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal))
            {
                return Batch(3);
            }

            return Scalar(3);
        });

        var batch = client.Batch();
        var count = client.Source<NameOnly>("Employee", ["Name"]).InBatch(batch).CountAsync();
        await batch.SendAsync();
        await client.Source<NameOnly>("Employee", ["Name"]).CountAsync();

        await Assert.That(await count).IsEqualTo(3);
        await Assert.That(asked).IsEquivalentTo(["GET /api/query/batch", "POST /api/query/batch", "POST /api/query"], CollectionOrdering.Matching);
    }

    // One address for a batch however often it is asked, or no cache would ever know it again. It is
    // the address of these queries in this order, and of nothing else.
    [Test]
    public async Task ABatchAskedAgainIsTheSameUrl()
    {
        var asked = new List<string>();
        var client = Stubbed(_ =>
        {
            asked.Add(_.RequestUri!.PathAndQuery);
            return Batch(3, 3);
        });

        await Ask("Alice");
        await Ask("Alice");
        await Ask("Bob");

        await Assert.That(asked[1]).IsEqualTo(asked[0]);
        await Assert.That(asked[2]).IsNotEqualTo(asked[0]);

        async Task Ask(string name)
        {
            var batch = client.Batch();
            var all = client.Source<NameOnly>("Employee", ["Name"]).InBatch(batch).CountAsync();
            var named = client.Source<NameOnly>("Employee", ["Name"]).Where(_ => _.Name == name).InBatch(batch).CountAsync();
            await batch.SendAsync();
            await Task.WhenAll(all, named);
        }
    }

    // Letters in no order, since a URL is as long as what its request deflates to and a name that
    // repeats itself deflates to nothing.
    static string Incompressible(int length)
    {
        var random = new Random(1);
        return string.Create(length, random, static (letters, source) =>
        {
            foreach (ref var letter in letters)
            {
                letter = (char) ('a' + source.Next(26));
            }
        });
    }

    public class NameOnly
    {
        public string Name { get; set; } = "";
    }

    static ScryClient Stubbed(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var http = new HttpClient(new StubHandler(respond))
        {
            BaseAddress = new("http://localhost")
        };

        return ScryClient.ForHttp(http, "/api/query");
    }

    static HttpResponseMessage Scalar(int value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                ScryJson.Serialize(
                    QueryResponse.Create(ResultKind.Scalar, JsonSerializer.SerializeToElement(value))))
        };

    static HttpResponseMessage Batch(params int[] values)
    {
        var results = values
            .Select(_ => new QueryBatchResult
            {
                Response = QueryResponse.Create(ResultKind.Scalar, JsonSerializer.SerializeToElement(_))
            })
            .ToList();
        return new(HttpStatusCode.OK)
        {
            Content = new StringContent(ScryJson.Serialize(QueryBatchResponse.Create(results)))
        };
    }

    sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) :
        HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel) =>
            Task.FromResult(respond(request));
    }
}
