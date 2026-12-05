/// <summary>
/// A row policy and a POCO source that take what they need from the request's services, which is how
/// a host scopes rows to a caller or a tenant, and feeds rows that have no table.
/// </summary>
public class PolicyServiceTests
{
    record NameRow(string Name);

    [Test]
    public async Task APolicyReadsTheCallerFromServices()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AddPolicy<Employee, CallerDepartmentPolicy>();
        });
        await using var services = new ServiceCollection()
            .AddSingleton(
                new CallerDepartment
                {
                    Name = "Sales"
                })
            .BuildServiceProvider();
        var client = new ScryClient((request, _) => Task.FromResult(processor.Execute(request, context, services)));

        var rows = await client.Source<Employee>("Employee")
            .OrderBy(_ => _.Name)
            .Select(_ => new NameRow(_.Name))
            .ToListAsync();

        // Only the Sales employees: the policy read the department from the services it was handed.
        await Assert.That(rows.Select(_ => _.Name)).IsEquivalentTo(["Bob", "Carol"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task APocoSourceReadsItsRowsFromServices()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = ScryProcessor.Create<TestContext>(options =>
        {
            // begin-snippet: pocoSourceFromServices
            options.AddPocoSource<Holiday>(services =>
                services.GetRequiredService<HolidayCalendar>().Current());
            // end-snippet
        });
        await using var services = new ServiceCollection()
            .AddSingleton(
                new HolidayCalendar
                {
                    Holidays =
                    [
                        new()
                        {
                            Name = "Midsummer"
                        }
                    ]
                })
            .BuildServiceProvider();
        var client = new ScryClient((request, _) => Task.FromResult(processor.Execute(request, context, services)));

        var rows = await client.Source<Holiday>("Holiday")
            .Select(_ => new NameRow(_.Name))
            .ToListAsync();

        // The calendar's one holiday rather than the seed: the factory read the services it was handed.
        await Assert.That(rows.Select(_ => _.Name)).IsEquivalentTo(["Midsummer"], CollectionOrdering.Matching);
    }
}

// begin-snippet: policyFromServices
// The department the caller works in. A host fills it in from the authenticated principal.
public sealed class CallerDepartment
{
    public required string Name { get; init; }
}

public sealed class CallerDepartmentPolicy :
    IReturnablePolicy<Employee>
{
    public IQueryable<Employee> Filter(IQueryable<Employee> source, ScryPolicyContext context)
    {
        var department = context.Services.GetRequiredService<CallerDepartment>().Name;
        return source.Where(_ => _.Department!.Name == department);
    }
}
// end-snippet

// Where a host reads its holidays from: a feed, a file, another service.
public sealed class HolidayCalendar
{
    public required List<Holiday> Holidays { get; init; }

    public IEnumerable<Holiday> Current() =>
        Holidays;
}
