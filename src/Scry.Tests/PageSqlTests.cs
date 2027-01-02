using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>
/// The statements a page is read with. An ordering over keys that are never null, read forward, was
/// written before a page could be read backward and before a key could be nullable, and neither may
/// move it: its snapshot is what an index built for that statement was built for.
/// </summary>
public class PageSqlTests
{
    [Test]
    public async Task ForwardOverKeysThatAreNeverNull()
    {
        var name = Key("Name");
        var active = Key("Active");

        await Verify(
            string.Join(
                "\n\n",
                [
                    .. await Forward("Employee", new OrderByOp(name, Descending: false)),
                    .. await Forward("Employee", new OrderByOp(name, Descending: true)),
                    .. await Forward("Employee", new OrderByOp(active, Descending: true), new ThenByOp(name, Descending: false)),
                    .. await Forward("Employee", new OrderByOp(Key("Status"), Descending: false), new ThenByOp(Key("DepartmentId"), Descending: true)),
                    .. await Forward("Ticket", new OrderByOp(Key("Token"), Descending: false)),
                    .. await Forward("Fleet", new SelectManyOp(["Machines"]), new OrderByOp(name, Descending: false))
                ]));
    }

    // The same orderings the other way: each key's direction turned around and nothing else added, so
    // an index that answers the page after answers the page before, read from its other end.
    [Test]
    public async Task BackOverKeysThatAreNeverNull()
    {
        var name = Key("Name");

        await Verify(
            string.Join(
                "\n\n",
                [
                    await Back("Employee", new OrderByOp(name, Descending: false)),
                    await Back("Employee", new OrderByOp(Key("Status"), Descending: false), new ThenByOp(Key("DepartmentId"), Descending: true)),
                    await Back("Fleet", new SelectManyOp(["Machines"]), new OrderByOp(name, Descending: false))
                ]));
    }

    // What a key that may be null adds, which is a test for null and never an expression in the ORDER
    // BY. SQL Server sorts null first and PostgreSQL last, so the two are asked for it on opposite
    // pages. Nothing is run: a statement is taken from the provider as it goes to send it.
    [Test]
    [Arguments("SqlServer")]
    [Arguments("PostgreSql")]
    public async Task OverKeysThatMayBeNull(string provider)
    {
        byte[] sealing = [.. Enumerable.Repeat((byte) 3, 32)];
        await using var model = PagingModel.Unopened(_ => _.CursorKey = sealing);
        var spy = new StatementSpy(answering: true);
        await using var context = model.Open(_ =>
        {
            if (provider == "PostgreSql")
            {
                _.UseNpgsql("Host=unused");
            }
            else
            {
                _.UseSqlServer("Server=unused");
            }

            _.AddInterceptors(spy, new ConnectionStub());
        });
        var nulls = NullPlacement.ForProvider(context.Database.ProviderName)!.Value;
        SeekKey[] keys = [new(Key("Rank"), Descending: false, nulls), new(Key("Label"), Descending: true, nulls), new(Key("Id"), Descending: false)];

        var statements = new List<string>();
        foreach (var back in new[] {false, true})
        {
            foreach (var (rank, label) in new (int?, string?)[] {(2, "b"), (null, "b"), (2, null), (null, null)})
            {
                var cursor = CursorCodec.Encode(
                    [CursorCodec.TagValue(rank), CursorCodec.TagValue(label), CursorCodec.TagValue(7)],
                    CursorCodec.OrderStamp("Entry", [], keys, back),
                    sealing,
                    repeatable: true);
                var request = QueryRequest.Create(
                    "Entry",
                    [.. PagingModel.Ordering("Rank,-Label"), new SelectOp(new([new("Id", new NodeValue(Key("Id")))])), new PageOp(Size: 5, cursor)]);
                model.Processor.Execute(request, context);
                statements.Add($"-- {(back ? "before" : "after")} rank {rank?.ToString() ?? "null"}, label {label ?? "null"}\n{spy.Statements[^1]}");
            }
        }

        await Verify(string.Join("\n\n", statements));
    }


    static MemberNode Key(string name) =>
        new([name]);

    // The first page, and the one its cursor leads to.
    static async Task<IReadOnlyList<string>> Forward(string root, params QueryOp[] pipeline)
    {
        var spy = new StatementSpy();
        await using var context = Spied(spy);
        var first = Page(context, root, pipeline, cursor: null);
        Page(context, root, pipeline, first.GetProperty("cursor").GetString());
        return spy.Statements;
    }

    // The statement the second page's way back is read with.
    static async Task<string> Back(string root, params QueryOp[] pipeline)
    {
        var spy = new StatementSpy();
        await using var context = Spied(spy);
        var first = Page(context, root, pipeline, cursor: null);
        var second = Page(context, root, pipeline, first.GetProperty("cursor").GetString());
        Page(context, root, pipeline, second.GetProperty("previous").GetString());
        return spy.Statements[^1];
    }

    static JsonElement Page(TestContext context, string root, QueryOp[] pipeline, string? cursor) =>
        SharedProcessor.Instance
            .Execute(QueryRequest.Create(root, [.. pipeline, new SelectOp(new([new("Id", new NodeValue(Key("Id")))])), new PageOp(Size: 1, cursor)]), context)
            .Payload;

    static TestContext Spied(StatementSpy spy)
    {
        using var seeded = TestContext.CreateSeeded();
        return new(
            new DbContextOptionsBuilder<TestContext>()
                .UseSqlServer(seeded.Database.GetConnectionString())
                .AddInterceptors(spy)
                .Options);
    }

    // Keeps each statement, and where it is answering gives it no rows in place of sending it.
    sealed class StatementSpy(bool answering = false) :
        DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Statements.Add(command.CommandText);
            if (answering)
            {
                return InterceptionResult<DbDataReader>.SuppressWithResult(new System.Data.DataTable().CreateDataReader());
            }

            return result;
        }
    }

    // A connection to a server there is none of, never opened.
    sealed class ConnectionStub :
        DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
            InterceptionResult.Suppress();

        public override InterceptionResult ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
            InterceptionResult.Suppress();
    }
}
