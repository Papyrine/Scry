/// <summary>
/// What a client makes of the wire version a server advertises. A change to the format alone moves no
/// schema stamp, so this header is the one thing that says a newer client is waiting, and it has to say
/// so before the body the client may not be able to read.
/// </summary>
public class WireVersionHeaderTests
{
    const int newer = WireFormat.Version + 1;

    [Test]
    public async Task AServerThatSendsNoneIsTakenToBeOnVersionOne()
    {
        var (client, drifts) = Client(_ => Scalar());

        await Count(client);

        using (Assert.Multiple())
        {
            await Assert.That(client.ServerWireVersion).IsEqualTo(1);
            await Assert.That(client.SchemaStale).IsFalse();
            await Assert.That(drifts).IsEmpty();
        }
    }

    [Test]
    public async Task AServerOnThisVersionIsNotDrift()
    {
        var (client, drifts) = Client(_ => Advertising(Scalar(), $"{WireFormat.Version}"));

        await Count(client);

        using (Assert.Multiple())
        {
            await Assert.That(client.ServerWireVersion).IsEqualTo(WireFormat.Version);
            await Assert.That(client.SchemaStale).IsFalse();
            await Assert.That(drifts).IsEmpty();
        }
    }

    // The server still answers in the format this client reads, so nothing has failed yet.
    [Test]
    public async Task ANewerServerIsReportedOnceOnTheSameModel()
    {
        var (client, drifts) = Client(_ => Advertising(Scalar(), $"{newer}"));

        await Count(client);
        await Count(client);

        using (Assert.Multiple())
        {
            await Assert.That(client.SchemaStale).IsTrue();
            await Assert.That(client.ServerWireVersion).IsEqualTo(newer);
            await Assert.That(drifts).IsEquivalentTo([new SchemaDrift("model", "model") {ServerWireVersion = newer}], CollectionOrdering.Matching);
        }
    }

    // The case the header is for: the body is in a format this client does not read, and the prompt to
    // reload is there before the failure is.
    [Test]
    public async Task ANewerServerIsReportedBeforeItsAnswerIsRefused()
    {
        var (client, drifts) = Client(_ => Advertising(Scalar(newer), $"{newer}"));

        var exception = (await Assert.ThrowsExactlyAsync<ScryWireException>(() => Count(client)))!;

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("The server is newer than the client");
            await Assert.That(client.SchemaStale).IsTrue();
            await Assert.That(drifts.Count).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ARefusalSaysItToo()
    {
        var (client, drifts) = Client(_ =>
            Advertising(
                new(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent(ScryJson.Serialize(new ScryError("Refused")), Encoding.UTF8, "application/json")
                },
                $"{newer}"));

        await Assert.ThrowsAsync<ScryRequestException>(() => Count(client));

        using (Assert.Multiple())
        {
            await Assert.That(client.SchemaStale).IsTrue();
            await Assert.That(drifts.Count).IsEqualTo(1);
        }
    }

    // A client made by hand has no stamp to compare, and is as far behind a newer format as any.
    [Test]
    public async Task AClientWithNoStampIsToldToo()
    {
        var (client, drifts) = Client(_ => Advertising(Scalar(), $"{newer}"));
        client.SchemaStamp = null;

        await Count(client);

        using (Assert.Multiple())
        {
            await Assert.That(client.SchemaStale).IsTrue();
            await Assert.That(drifts.Single().ClientStamp).IsEmpty();
        }
    }

    // Nothing a server is likely to send, but something between them might: what was known stands.
    [Test]
    [Arguments("")]
    [Arguments("two")]
    [Arguments("0")]
    [Arguments("-3")]
    [Arguments("99999999999999999999")]
    public async Task AVersionThatIsNotOneSaysNothing(string value)
    {
        var (client, drifts) = Client(_ => Advertising(Scalar(), value));

        await Count(client);

        using (Assert.Multiple())
        {
            await Assert.That(client.ServerWireVersion).IsEqualTo(1);
            await Assert.That(client.SchemaStale).IsFalse();
            await Assert.That(drifts).IsEmpty();
        }
    }

    static (ScryClient Client, List<SchemaDrift> Drifts) Client(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var http = new HttpClient(new StubHandler(respond))
        {
            BaseAddress = new("http://localhost")
        };
        var client = ScryClient.ForHttp(http, "/api/query");
        client.SchemaStamp = "model";
        var drifts = new List<SchemaDrift>();
        client.SchemaStaleDetected += drifts.Add;
        return (client, drifts);
    }

    static Task<int> Count(ScryClient client) =>
        client.Source<NameOnly>("Employee", ["Name"]).CountAsync();

    static HttpResponseMessage Scalar(int version = WireFormat.Version) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                ScryJson.Serialize(new QueryResponse(version, ResultKind.Scalar, JsonSerializer.SerializeToElement(3))),
                Encoding.UTF8,
                "application/json")
        };

    static HttpResponseMessage Advertising(HttpResponseMessage response, string version)
    {
        response.Headers.TryAddWithoutValidation(WireFormat.VersionHeader, version);
        response.Headers.TryAddWithoutValidation(WireFormat.SchemaStampHeader, "model");
        response.Headers.TryAddWithoutValidation(WireFormat.UrlLimitHeader, "4096");
        return response;
    }

    sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) :
        HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel) =>
            Task.FromResult(respond(request));
    }

    public class NameOnly
    {
        public string Name { get; set; } = "";
    }
}
