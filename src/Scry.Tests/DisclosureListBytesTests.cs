using DbContext = Microsoft.EntityFrameworkCore.DbContext;
using DepotModel = NestingModel.DepotModel;

/// <summary>
/// A binary value inside a list of a row is recorded as one of the row's own is: by its digest and its
/// length, and never as its bytes, however the list came to hold it and however the answer was asked for.
/// </summary>
public class DisclosureListBytesTests
{
    static NestingModel model = null!;

    [Before(Class)]
    public static async Task Start() =>
        model = await NestingModel.Start("DisclosureListBytes");

    [After(Class)]
    public static async Task Stop() =>
        await model.DisposeAsync();

    // The list's objects, and an object inside one of them.
    [Test]
    public async Task InTheObjectsOfAList()
    {
        await using var context = model.Open();

        await IsRecordedAs(
            context,
            North(context)
                .Select(_ => new
                {
                    _.Name,
                    Crates = _.Crates
                        .Select(c => new
                        {
                            c.Code,
                            c.Label,
                            Carrier = new {c.Carrier!.Seal}
                        })
                        .ToList()
                })
                .ToScryRequest(),
            $$$"""
            {"name":"North","crates":[{"code":"C1","label":{{{Digest(1, 2, 3)}}},"carrier":{"seal":{{{Digest(9, 8, 7)}}}}},{"code":"C2","label":{{{Digest(4, 5)}}},"carrier":{"seal":null}}]}
            """);
    }

    // A list of the values themselves, whether it is read off the elements of a collection of rows or is
    // a column of the row, in each way a model can declare one.
    [Test]
    public async Task InAListOfValues()
    {
        await using var context = model.Open();

        using (Assert.Multiple())
        {
            await IsRecordedAs(
                context,
                North(context).Select(_ => new {Labels = _.Crates.Select(c => c.Label).ToList()}).ToScryRequest(),
                $$$"""{"labels":[{{{Digest(1, 2, 3)}}},{{{Digest(4, 5)}}}]}""");
            await IsRecordedAs(
                context,
                North(context).Select(_ => new {Scans = _.Scans.Select(scan => scan).ToList()}).ToScryRequest(),
                $$$"""{"scans":[{{{Digest(11, 12)}}},{{{Digest(13)}}}]}""");
            await IsRecordedAs(
                context,
                North(context).Select(_ => new {Stamps = _.Stamps.Select(stamp => stamp).ToList()}).ToScryRequest(),
                $$$"""{"stamps":[{{{Digest(21, 22)}}},{{{Digest(23)}}}]}""");
            await IsRecordedAs(
                context,
                North(context).Select(_ => new {Prints = _.Prints.Select(print => print).ToList()}).ToScryRequest(),
                $$$"""{"prints":[{{{Digest(31, 32)}}},{{{Digest(33)}}}]}""");
        }
    }

    // A row whose record differs from what is sent is written twice, which a list with no binary value
    // in it should not cost.
    [Test]
    public async Task AListWithNoneIsWrittenOnce()
    {
        await using var context = model.Open();

        using (Assert.Multiple())
        {
            await Assert.That(HasBytes(context, _ => _.Select(depot => new {Crates = depot.Crates.Select(c => new {c.Code, Carrier = new {c.Carrier!.Name}}).ToList()}).ToScryRequest())).IsFalse();
            await Assert.That(HasBytes(context, _ => _.Select(depot => new {Codes = depot.Crates.Select(c => c.Code).ToList()}).ToScryRequest())).IsFalse();
            await Assert.That(HasBytes(context, _ => _.Select(depot => new {Crates = depot.Crates.Where(c => c.Label == new byte[] {1}).Select(c => new {c.Code}).ToList()}).ToScryRequest())).IsFalse();
            await Assert.That(HasBytes(context, _ => _.Select(depot => new {Crates = depot.Crates.Select(c => new {c.Code, c.Label}).ToList()}).ToScryRequest())).IsTrue();
            await Assert.That(HasBytes(context, _ => _.Select(depot => new {Crates = depot.Crates.Select(c => new {Carrier = new {c.Carrier!.Seal}}).ToList()}).ToScryRequest())).IsTrue();
        }
    }

    static IQueryable<DepotModel> Depots(DbContext context) =>
        model.Client(context).Source<DepotModel>("Depot");

    static IQueryable<DepotModel> North(DbContext context) =>
        Depots(context).Where(_ => _.Id == 1);

    static bool HasBytes(DbContext context, Func<IQueryable<DepotModel>, QueryRequest> ask)
    {
        var options = new ScryOptions(context.GetType());
        var schema = Schema.Build(options);
        var select = ask(Depots(context)).Pipeline.OfType<SelectOp>().Single();
        schema.TryGetSource("Depot", out var source);
        return new ExpressionBuilder(schema, options).BuildProjection(select.Projection, source!.ClrType).HasBytes;
    }

    static string Digest(params byte[] value)
    {
        byte[] tagged = [(byte) ScryDisclosureContentKind.Bytes, .. value];
        return $$"""{"$bytes":"{{ScryDisclosureAddress.From(SHA256.HashData(tagged))}}","length":{{value.Length}}}""";
    }

    /// <summary>
    /// Asks for an answer of one row each way an answer is written: whole, as an object, and as the lines
    /// of a stream. Each has to record the row as <paramref name="expected"/>, and to answer as it does
    /// with the audit off.
    /// </summary>
    static async Task IsRecordedAs(DbContext context, QueryRequest request, string expected)
    {
        var store = new ScryMemoryDisclosureStore();
        var audited = NestingModel.Create(options => options.UseDisclosureAudit(
            store,
            disclosure =>
            {
                disclosure.Caller = _ => Disclosures.Caller;
                disclosure.Clock = new SteppingClock();
            }));

        await Assert.That(await Whole(audited, context, request)).IsEqualTo(await Whole(model.Processor, context, request));
        await Assert.That(Shaped(audited, context, request)).IsEqualTo(Shaped(model.Processor, context, request));
        await Assert.That(await Lines(audited, context, request)).IsEqualTo(await Lines(model.Processor, context, request));

        var events = await Disclosures.Events(store);
        await Assert.That(events.Count).IsEqualTo(3);
        foreach (var entry in events)
        {
            var answer = (await store.Reconstruct(entry.Event.Id))!;
            await Assert.That(Encoding.UTF8.GetString(answer.Units.Single().Content.Bytes.Span))
                .IsEqualTo(expected)
                .Because($"that is the record of a {entry.Event.Kind}");
        }
    }

    static async Task<string> Whole(ScryProcessor processor, DbContext context, QueryRequest request)
    {
        var output = new ArrayBufferWriter<byte>();
        await processor.TryExecuteBufferedAsync(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary(), output);
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }

    static string Shaped(ScryProcessor processor, DbContext context, QueryRequest request) =>
        JsonSerializer.Serialize(processor.Execute(request, context), ScryJson.Options);

    static async Task<string> Lines(ScryProcessor processor, DbContext context, QueryRequest request)
    {
        var (_, _, rows) = await processor.StreamBufferedAsync(request, context, EmptyServiceProvider.Instance, new HeaderDictionary(), new HeaderDictionary());
        var lines = new StringBuilder();
        await foreach (var row in rows)
        {
            lines.AppendLine(Encoding.UTF8.GetString(row.Span));
        }

        return lines.ToString();
    }
}
