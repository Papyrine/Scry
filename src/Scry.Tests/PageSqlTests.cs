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

    sealed class StatementSpy :
        DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Statements.Add(command.CommandText);
            return result;
        }
    }
}
