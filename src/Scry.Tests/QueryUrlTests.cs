/// <summary>
/// The URL form's encoding: what goes in comes back, what is not one fails closed, and a short URL
/// cannot be made to inflate into a long request.
/// </summary>
public class QueryUrlTests
{
    static QueryRequest Employees(string name) =>
        QueryRequest.Create(
            "Employee",
            [
                new WhereOp(new BinaryNode(BinaryOp.Equal, new MemberNode(["Name"]), new ConstNode(name, ClrTypeTag.String))),
                new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))
            ]);

    [Test]
    public async Task AQueryComesBackAsItWentIn()
    {
        var request = Employees("Ålice & Bob +/=");

        var decoded = QueryUrl.Decode(QueryUrl.Encode(request));

        await Assert.That(ScryJson.Serialize(decoded)).IsEqualTo(ScryJson.Serialize(request));
    }

    [Test]
    public async Task ABatchComesBackAsItWentIn()
    {
        var request = QueryBatchRequest.Create([Employees("Alice"), Employees("Bob")]);

        var decoded = QueryUrl.DecodeBatch(QueryUrl.Encode(request));

        await Assert.That(ScryJson.Serialize(decoded)).IsEqualTo(ScryJson.Serialize(request));
    }

    // The URL is what a cache looks an answer up by, so the same request has to be the same URL every
    // time it is asked. Nothing in it needs escaping, or what the server reads would not be what the
    // client wrote.
    [Test]
    public async Task OneRequestIsOneUrl()
    {
        var encoded = QueryUrl.Encode(Employees("Alice"));

        using (Assert.Multiple())
        {
            await Assert.That(QueryUrl.Encode(Employees("Alice"))).IsEqualTo(encoded);
            await Assert.That(QueryUrl.Encode(Employees("Bob"))).IsNotEqualTo(encoded);
            await Assert.That(Uri.EscapeDataString(encoded)).IsEqualTo(encoded);
        }
    }

    // What makes a page's worth of queries fit: they say the same names over and over. Ten of them are
    // far past the default budget as they are written, and well inside it as they are sent.
    [Test]
    public async Task ABatchOfAPageFitsWhereItsTextWouldNot()
    {
        var batch = QueryBatchRequest.Create([.. Enumerable.Range(0, 20).Select(_ => Employees($"Employee {_}"))]);

        var written = ScryJson.SerializeToUtf8(batch).Length;
        var encoded = QueryUrl.Encode(batch);

        using (Assert.Multiple())
        {
            await Assert.That(written).IsGreaterThan(QueryUrl.MaxLength);
            await Assert.That(encoded.Length).IsLessThan(written / 4);
            await Assert.That(QueryUrl.WithinLimit(encoded, QueryUrl.MaxLength)).IsTrue();
        }
    }

    // A few hundred characters of URL can be made to inflate to megabytes. The server stops at the
    // most a request in a URL may be, and says what to do instead.
    [Test]
    public async Task AUrlThatInflatesPastTheLimitIsRefused()
    {
        var encoded = QueryUrl.Encode(new byte[10 * 1024 * 1024]);
        await Assert.That(encoded.Length).IsLessThan(16 * 1024);

        var exception = Assert.ThrowsExactly<ScryWireException>(() => QueryUrl.Decode(encoded));

        await Assert.That(exception.Message).Contains("inflates past");
        await Assert.That(exception.Message).Contains("request body");
    }

    // The limit admits a request of exactly its length, and a client never asks one past it by URL.
    [Test]
    public async Task ARequestOfTheLongestLengthIsRead()
    {
        var request = ScryJson.SerializeToUtf8(Employees("Alice"));
        var padded = new byte[QueryUrl.MaxRequestLength];
        padded.AsSpan().Fill((byte) ' ');
        request.CopyTo(padded, 0);

        var decoded = QueryUrl.Decode(QueryUrl.Encode(padded));

        using (Assert.Multiple())
        {
            await Assert.That(ScryJson.SerializeToUtf8(decoded).Length).IsEqualTo(request.Length);
            await Assert.That(QueryUrl.CouldFit(QueryUrl.MaxRequestLength, QueryUrl.MaxLength)).IsTrue();
            await Assert.That(QueryUrl.CouldFit(QueryUrl.MaxRequestLength + 1, QueryUrl.MaxLength)).IsFalse();
            await Assert.That(QueryUrl.CouldFit(1, limit: 0)).IsFalse();
        }
    }

    // Every way a value can fail to be one is the same exception, so a caller answers it one way.
    [Test]
    [Arguments(null)]
    [Arguments("")]
    [Arguments("not-base64url!!")]
    [Arguments("eyJ2ZXJzaW9uIjoxfQ")]
    public async Task WhatIsNotAnEncodedRequestIsRefused(string? encoded)
    {
        Assert.ThrowsExactly<ScryWireException>(() => QueryUrl.Decode(encoded));
        Assert.ThrowsExactly<ScryWireException>(() => QueryUrl.DecodeBatch(encoded));
        await Task.CompletedTask;
    }

    // Cut short anywhere, the URL is never read as the part of the request that arrived. The last
    // characters can be lost without loss, since they hold only the mark that the deflated bytes have
    // ended; anything before them costs the request, and is refused.
    [Test]
    public async Task ATruncatedUrlIsNeverReadAsPartOfTheRequest()
    {
        var request = Employees("Alice");
        var encoded = QueryUrl.Encode(request);
        var refused = 0;

        foreach (var length in Enumerable.Range(1, encoded.Length - 1))
        {
            try
            {
                var decoded = QueryUrl.Decode(encoded[..length]);
                await Assert.That(ScryJson.Serialize(decoded)).IsEqualTo(ScryJson.Serialize(request));
            }
            catch (ScryWireException)
            {
                refused++;
            }
        }

        await Assert.That(refused).IsGreaterThanOrEqualTo(encoded.Length - 4);
    }

    // What the TypeScript client sends, made by another deflater from the same bytes this one would
    // write. Two clients may spell one request as two URLs, and both are read.
    [Test]
    public async Task AUrlAnotherDeflaterWroteIsRead()
    {
        var request = QueryUrl.DecodeBatch("VYzLCsIwFET_ZXCZjdtsXYmfIF3EdsBIXia3hRLy75IGQWHgwtwzp2JjLjYG6LPCe2W2LND3-tfnGAUalxgkm1mgkGyis4EHepI9ERqFjuOb44uzHPMKT_9gHtZgfCdv3KGwGbeyE19BiAuhxvmph6B7jTyhcV3QWpt6pvYB");

        await Assert.That(ScryJson.Serialize(request)).IsEqualTo(
            """{"version":1,"queries":[{"version":1,"root":"Contract","pipeline":[{"$type":"select","projection":{"members":[{"name":"Key","value":{"$type":"node","node":{"$type":"member","path":"Id"}}}]}}]}]}""");
    }

    // One form is not read as the other, whichever route it is sent to.
    [Test]
    public async Task AQueryIsNotABatch()
    {
        var query = QueryUrl.Encode(Employees("Alice"));
        var batch = QueryUrl.Encode(QueryBatchRequest.Create([Employees("Alice")]));

        Assert.ThrowsExactly<ScryWireException>(() => QueryUrl.DecodeBatch(query));
        Assert.ThrowsExactly<ScryWireException>(() => QueryUrl.Decode(batch));
        await Task.CompletedTask;
    }
}
