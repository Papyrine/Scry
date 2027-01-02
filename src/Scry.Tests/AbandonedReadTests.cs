using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// A read given up on part way ends where it is. Closing a reader alone does not do that: SQL Server's
/// client reads what is left of the answer first, so whoever gave up waits for the whole of it. What is
/// counted here is what the database sent.
/// </summary>
public class AbandonedReadTests
{
    [Test]
    public async Task TheDatabaseIsToldToSendNoMore()
    {
        await using var database = await TestContext.CreateIsolated(nameof(AbandonedReadTests));
        await using (var fill = new SqlConnection(database.ConnectionString))
        {
            await fill.OpenAsync();
            await using var insert = new SqlCommand(
                """
                insert into Orders (Region, Amount, Quantity, Sku, Placed, Grade, Code, Audited, Revision, Tags, Scores, Priorities, Notes)
                select replicate('x', 100), 10, 10, 10, '2026-01-01', 'A', '8', 'true', 10, '[]', '[]', '[]', '[]'
                from (select top (40000) 1 as n from sys.all_columns a cross join sys.all_columns b) n;
                """,
                fill);
            await insert.ExecuteNonQueryAsync();
        }

        var request = QueryRequest.Create(
            "Order",
            [new SelectOp(new([new("Region", new NodeValue(new MemberNode(["Region"])))]))]);
        var plain = ScryProcessor.Create<TestContext>(_ => _.AddPocoSource<Holiday>(_ => Holiday.Seed()));
        var (audited, _) = Disclosures.Audited();
        const string tooLarge = "larger than this server allows (20000 bytes)";

        var (whole, _) = await Received(_ => Stream(plain, _));
        using (Assert.Multiple())
        {
            await Stopped("A stream at the size limit", tooLarge, _ => Stream(plain, _, 20_000));
            await Stopped("A recorded stream at the size limit", tooLarge, _ => Stream(audited, _, 20_000));
            await Stopped("A list at the size limit", tooLarge, _ => List(plain, _, Budget(20_000)!.Charging));
            await Stopped("A recorded list at the size limit", tooLarge, _ => List(audited, _, Budget(20_000)!.Charging));
            await Stopped("A live query's run", "larger than a live query may hold", _ => List(plain, _, _ => new BoundedBufferWriter(20_000)));
            await Stopped("A reader that stops", null, _ => Stream(plain, _, leaveAt: 100));
            await Stopped("A reader of objects that stops", null, Objects);
        }

        // An answer that is here already when it is given up on. Nothing is left to stop, and the next query
        // on the connection is not what stops.
        await using (var context = Open())
        {
            await context.Database.OpenConnectionAsync();
            for (var i = 0; i < 50; i++)
            {
                await foreach (var _ in plain.Stream(FirstRows(i % 5 + 1), context).Rows)
                {
                    break;
                }

                await Assert.That(Count(context)).IsEqualTo(40_000);
            }
        }

        async Task Stopped(string what, string? reason, Func<TestContext, Task> read)
        {
            var (received, refused) = await Received(read);
            await Assert.That(received).IsLessThan(whole / 4).Because($"{what} received {received} bytes, of {whole} there are");
            if (reason is null)
            {
                await Assert.That(refused).IsNull().Because(what);
            }
            else
            {
                await Assert.That(refused).Contains(reason).Because(what);
            }
        }

        // What came over the connection, and the refusal it ended with
        async Task<(long Received, string? Refused)> Received(Func<TestContext, Task> read)
        {
            await using var context = Open();
            await context.Database.OpenConnectionAsync();
            var connection = (SqlConnection) context.Database.GetDbConnection();
            connection.StatisticsEnabled = true;
            string? refused = null;
            try
            {
                await read(context);
            }
            catch (ScryValidationException exception)
            {
                refused = exception.Message;
            }

            var received = (long) connection.RetrieveStatistics()["BytesReceived"]!;

            // The connection is left fit for the next query, as a batch's next entry is
            await Assert.That(Count(context)).IsEqualTo(40_000);
            return (received, refused);
        }

        TestContext Open() =>
            new(
                new DbContextOptionsBuilder<TestContext>()
                    .UseSqlServer(database.ConnectionString)
                    .Options);

        int Count(TestContext context) =>
            plain.Execute(QueryRequest.Create("Order", [new CountOp()]), context).Payload.GetInt32();

        QueryRequest FirstRows(int most) =>
            request with
            {
                Pipeline =
                [
                    new WhereOp(new BinaryNode(BinaryOp.LessThanOrEqual, new MemberNode(["Id"]), new ConstNode(most.ToString(), ClrTypeTag.Int32))),
                    .. request.Pipeline
                ]
            };

        async Task Stream(ScryProcessor processor, TestContext context, int? limit = null, int? leaveAt = null)
        {
            var (_, _, rows) = await processor.StreamBufferedAsync(
                request,
                context,
                EmptyServiceProvider.Instance,
                new HeaderDictionary(),
                new HeaderDictionary(),
                budget: Budget(limit));
            var read = 0;
            await foreach (var _ in rows)
            {
                if (++read == leaveAt)
                {
                    break;
                }
            }
        }

        async Task Objects(TestContext context)
        {
            await foreach (var _ in plain.Stream(request, context).Rows)
            {
                break;
            }
        }

        async Task List(ScryProcessor processor, TestContext context, Func<IBufferWriter<byte>, IBufferWriter<byte>> limited)
        {
            using var output = new PooledBufferWriter();
            await processor.TryExecuteBufferedAsync(
                request,
                context,
                EmptyServiceProvider.Instance,
                new HeaderDictionary(),
                new HeaderDictionary(),
                limited(output));
        }
    }

    static ResponseBudget? Budget(int? limit) =>
        ResponseBudget.For(
            new(typeof(TestContext))
            {
                MaxResponseBytes = limit
            });
}
