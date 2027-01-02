using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

/// <summary>
/// A read given up on part way ends where it is on PostgreSQL too, whose client hands out the rows it
/// already holds before it looks at whether it has been told to stop, and a row limit asks it for no more
/// than one row past. SQL Server's are tested in Scry.Tests, for each way a read is given up on and every
/// shape of list.
/// </summary>
/// <remarks>
/// Needs a server: see <see cref="PostgresMailbox"/>. It keeps its rows in the schema
/// <see cref="PagingAcrossDatabasesTests"/> has, so one waits for the other.
/// </remarks>
[NotInParallel(nameof(PagingAcrossDatabasesTests))]
public class AbandonedReadTests
{
    const int all = 400_000;

    static QueryRequest names = QueryRequest.Create(
        "Reading",
        [new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))]);

    static QueryRequest count = QueryRequest.Create("Reading", [new CountOp()]);

    [Test]
    public async Task PostgreSqlIsToldToSendNoMore()
    {
        await using var context = await Filled();
        var processor = ScryProcessor.Create<ReadingContext>(_ => { });
        try
        {
            var before = await Scanned(context);
            await foreach (var _ in processor.Stream(names, context).Rows)
            {
                break;
            }

            // How far the server got before it was stopped, which is past what it had sent by then
            await Assert.That(await Scanned(context) - before).IsLessThan(all / 4);

            // The connection is left fit for the next query, and nothing stops that one. Nor does it where
            // the answer was here already, and the server had ended the query by when it was told to.
            await Assert.That(Count()).IsEqualTo(all);
            for (var i = 0; i < 50; i++)
            {
                var few = names with
                {
                    Pipeline =
                    [
                        new WhereOp(new BinaryNode(BinaryOp.LessThanOrEqual, new MemberNode(["Id"]), new ConstNode($"{i % 5 + 1}", ClrTypeTag.Int32))),
                        .. names.Pipeline
                    ]
                };
                await foreach (var _ in processor.Stream(few, context).Rows)
                {
                    break;
                }

                await Assert.That(Count()).IsEqualTo(all);
            }
        }
        finally
        {
            await Drop(context);
        }

        int Count() =>
            processor.Execute(count, context).Payload.GetInt32();
    }

    [Test]
    public async Task PostgreSqlIsAskedForOneRowPastALimit()
    {
        await using var context = await Filled();
        var processor = ScryProcessor.Create<ReadingContext>(
            options =>
            {
                options.MaxListRows = 3;
                options.MaxStreamRows = 3;
            });
        try
        {
            var before = await Scanned(context);
            var listed = Assert.ThrowsExactly<ScryValidationException>(() => processor.Execute(names, context));
            var handed = 0;
            var streamed = await Assert.ThrowsExactlyAsync<ScryValidationException>(
                async () =>
                {
                    await foreach (var _ in processor.Stream(names, context).Rows)
                    {
                        handed++;
                    }
                });
            var scanned = await Scanned(context) - before;

            using (Assert.Multiple())
            {
                await Assert.That(listed.Message).Contains("more than the maximum of 3 rows in one list");
                await Assert.That(streamed!.Message).Contains("more than the maximum of 3 streamed rows");
                await Assert.That(handed).IsEqualTo(3);

                // Four for each
                await Assert.That(scanned).IsEqualTo(8);
            }
        }
        finally
        {
            await Drop(context);
        }
    }

    static async Task<ReadingContext> Filled()
    {
        var connection = await PostgresMailbox.Connection();
        var context = new ReadingContext(
            new DbContextOptionsBuilder<ReadingContext>()
                .UseNpgsql(connection)
                .Options);
        await context.Database.OpenConnectionAsync();
        await ((RelationalDatabaseCreator) context.GetService<IDatabaseCreator>()).CreateTablesAsync();
        await Run(context, $"INSERT INTO \"{ReadingContext.Schema}\".\"Readings\" (\"Id\", \"Name\") SELECT i, repeat('x', 200) FROM generate_series(1, {all}) i;");
        return context;
    }

    static Task Drop(ReadingContext context) =>
        Run(context, $"DROP SCHEMA IF EXISTS \"{ReadingContext.Schema}\" CASCADE;");

    static async Task Run(ReadingContext context, string statement)
    {
        await using var command = new NpgsqlCommand(statement, (NpgsqlConnection) context.Database.GetDbConnection());
        await command.ExecuteNonQueryAsync();
    }

    // How many rows have been read by going through the table, which is how each of these is
    static async Task<long> Scanned(ReadingContext context)
    {
        // A session keeps its counts to itself for a while, unless it is asked not to
        await Run(context, "SELECT pg_stat_force_next_flush();");
        await using var command = new NpgsqlCommand(
            $"SELECT seq_tup_read FROM pg_stat_user_tables WHERE schemaname = '{ReadingContext.Schema}';",
            (NpgsqlConnection) context.Database.GetDbConnection());
        return (long) (await command.ExecuteScalarAsync())!;
    }
}
