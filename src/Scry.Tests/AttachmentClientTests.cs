/// <summary>
/// The client half of the claim check: what the translator sends, what it refuses, and the handles a
/// materialized row comes back carrying. Fetching through one is HTTP-only and is covered by the
/// integration tests; what is asserted here is that the handle knows what to fetch.
/// </summary>
public class AttachmentClientTests
{
    /// <summary>
    /// Stands in for the generated model, which this assembly has no generator run to produce. Written
    /// exactly as the generator would emit it — the attachment is absent from the [ScryModel] member
    /// list, and the key it is fetched by is named there instead.
    /// </summary>
    [ScryModel("Contract", "Id", "Name", Keys = ["Id"], Attachments = ["Document"])]
    // ReSharper disable once ClassNeverInstantiated.Local
    class ContractModel
    {
        public int Id { get; init; }
        // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Local
        public string Name { get; init; } = "";
        // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Local
        public ScryAttachment Document { get; init; } = null!;
    }

    // Two rows that lead to one, for an attachment inside an object inside another. Nothing serves them:
    // what is sent and what is made of the answer is all the client's.
    [ScryModel("Amendment", "Id", Keys = ["Id"])]
    // ReSharper disable once ClassNeverInstantiated.Local
    class AmendmentModel
    {
        public int Id { get; init; }
        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public ContractModel? Contract { get; init; }
    }

    [ScryModel("Clause", "Id", Keys = ["Id"])]
    // ReSharper disable once ClassNeverInstantiated.Local
    class ClauseModel
    {
        public int Id { get; init; }
        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public AmendmentModel? Amendment { get; init; }
    }

    // ReSharper disable NotAccessedPositionalProperty.Local
    record ContractRow(int Id, ScryAttachment Document);

    record NamedRow(string Name);
    // ReSharper restore NotAccessedPositionalProperty.Local

    [Test]
    public Task ProjectionOmitsTheAttachment()
    {
        using var context = TestContext.CreateSeeded();

        // The attachment leaves the wire projection entirely: the server is asked for the key, and the
        // handle is built from it on the way back.
        var request = ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .Select(_ => new ContractRow(_.Id, _.Document))
            .ToScryRequest();

        return Verify(request);
    }

    [Test]
    public async Task ProjectionCarriesTheHandle()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .Where(_ => _.Id == 1)
            .Select(_ => new ContractRow(_.Id, _.Document))
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows).Count().IsEqualTo(1);
            await Assert.That(rows[0].Document).IsNotNull();
            await Assert.That(rows[0].Document.Source).IsEqualTo("Contract");
            await Assert.That(rows[0].Document.Member).IsEqualTo("Document");
        }
    }

    // The handle lands in the object it was written in, however deep, and is fetched by the key beside it.
    [Test]
    public async Task AnObjectInsideAnObjectCarriesTheHandle()
    {
        QueryRequest? sent = null;
        var client = new ScryClient((request, _) =>
        {
            sent = request;
            return Task.FromResult(
                QueryResponse.Create(
                    ResultKind.List,
                    JsonSerializer.Deserialize<JsonElement>("""[{"id":1,"amendment":{"id":2,"contract":{"id":3}}}]""")));
        });

        var rows = await client.Source<ClauseModel>("Clause", ["Id"])
            .Select(_ => new
            {
                _.Id,
                Amendment = new
                {
                    _.Amendment!.Id,
                    Contract = new ContractRow(_.Amendment.Contract!.Id, _.Amendment.Contract.Document)
                }
            })
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(ScryJson.Serialize(sent!)).DoesNotContain("Document");
            await Assert.That(ScryJson.Serialize(sent!)).Contains(
                """
                {"name":"Contract","value":{"$type":"nested","path":"Contract","projection":{"members":["Id"]}}}
                """);
            await Assert.That(rows.Single().Amendment.Contract.Id).IsEqualTo(3);
            await Assert.That(rows.Single().Amendment.Contract.Document.Source).IsEqualTo("Contract");
            await Assert.That(rows.Single().Amendment.Contract.Document.Member).IsEqualTo("Document");
        }
    }

    // No Select at all: every member the model declares comes back, so the key is already there and
    // the handle hangs off the row itself.
    [Test]
    public async Task WholeModelCarriesTheHandle()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .OrderBy(_ => _.Id)
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows).Count().IsEqualTo(3);
            await Assert.That(rows.Select(_ => _.Name)).IsEquivalentTo(["Lease", "Draft", "Sealed"], CollectionOrdering.Matching);
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            await Assert.That(rows.All(_ => _.Document is not null)).IsTrue();
        }
    }

    // Streaming binds each row as it arrives — there is no materialized list to walk afterwards — so
    // the handle is attached on a path of its own.
    [Test]
    public async Task StreamedRowsCarryTheHandle()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = new List<ContractModel>();
        var query = StreamingClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .OrderBy(_ => _.Id);
        await foreach (var row in query.ToAsyncEnumerable())
        {
            rows.Add(row);
        }

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => _.Name)).IsEquivalentTo(["Lease", "Draft", "Sealed"], CollectionOrdering.Matching);
            await Assert.That(rows[0].Document.Member).IsEqualTo("Document");
        }
    }

    // A projected row has no setter to fill, so taking the handle rebuilds it through its
    // constructor. Streaming does that per row rather than over a list.
    [Test]
    public async Task StreamedProjectionCarriesTheHandle()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = new List<ContractRow>();
        var query = StreamingClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .Where(_ => _.Id == 1)
            .Select(_ => new ContractRow(_.Id, _.Document));
        await foreach (var row in query.ToAsyncEnumerable())
        {
            rows.Add(row);
        }

        using (Assert.Multiple())
        {
            await Assert.That(rows).Count().IsEqualTo(1);
            await Assert.That(rows[0].Id).IsEqualTo(1);
            await Assert.That(rows[0].Document.Source).IsEqualTo("Contract");
            await Assert.That(rows[0].Document.Member).IsEqualTo("Document");
        }
    }

    [Test]
    public async Task SingleRowCarriesTheHandle()
    {
        await using var context = TestContext.CreateSeeded();

        var row = await ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .FirstAsync(_ => _.Id == 2);

        await Assert.That(row!.Document).IsNotNull();
    }

    // A client whose transport cannot fetch says so when the handle is opened, rather than at
    // materialization: the row is still perfectly readable, and only this one operation is not.
    [Test]
    public async Task OpeningWithoutAnAttachmentTransportIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var row = await ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
            .FirstAsync(_ => _.Id == 1);

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => row!.Document.OpenAsync());
        await Assert.That(exception!.Message).Contains("does not fetch attachments");
    }

    [Test]
    public async Task ProjectingAnAttachmentWithoutItsKeyIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                .Select(_ => new {_.Name, _.Document})
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("_.Id");
    }

    [Test]
    public async Task FilteringOnAnAttachmentIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
                .Where(_ => _.Document != null)
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("is not a value");
    }

    [Test]
    public async Task OrderingByAnAttachmentIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                .OrderBy(_ => _.Document)
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("is not a value");
    }

    // Distinct rewrites what a row is, so a key projected beside an attachment no longer identifies
    // one row of the source.
    [Test]
    public async Task DistinctCarryingAnAttachmentIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                .Select(_ => new ContractRow(_.Id, _.Document))
                .Distinct()
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("cannot be carried through Distinct");
    }

    [Test]
    public async Task GroupingByAnAttachmentIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                .GroupBy(_ => _.Document)
                .Select(_ => new {Count = _.Count()})
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("is not a value");
    }

    // A projection reading nothing but the attachment has no members left to send once it is taken
    // out. Reported as the missing key it really is, rather than as an empty projection.
    [Test]
    public async Task ProjectingOnlyAnAttachmentIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<NotSupportedException>(
            () => ClientFor(context).Source<ContractModel>("Contract", ["Id", "Name"])
                .Select(_ => new {_.Document})
                .ToScryRequest());

        await Assert.That(exception.Message).Contains("Project the row's key beside the attachment");
    }

    // A query over a model with no attachment is untouched by any of this — the same request, and no
    // handles to bind.
    [Test]
    public async Task ModelWithoutAttachmentsIsUnaffected()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await ClientFor(context).Source<Employee>("Employee")
            .Where(_ => _.Name == "Alice")
            .Select(_ => new NamedRow(_.Name))
            .ToListAsync();

        await Assert.That(rows.Single().Name).IsEqualTo("Alice");
    }

    static ScryClient ClientFor(TestContext context) =>
        new((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)));

    // The same processor answered row by row instead of as one response, which is all
    // ToAsyncEnumerable needs of a transport.
    static ScryClient StreamingClientFor(TestContext context) =>
        new(
            (request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context)),
            (request, _) => Stream(request, context));

    static async IAsyncEnumerable<JsonElement> Stream(QueryRequest request, TestContext context)
    {
        var (_, rows) = SharedProcessor.Instance.Stream(request, context);
        await foreach (var row in rows)
        {
            // Each row is serialized exactly as a response payload's rows are, so what the client
            // reads here is the shape the HTTP stream would hand it.
            yield return JsonSerializer.SerializeToElement(row, ScryJson.Options);
        }
    }
}
