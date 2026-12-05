/// <summary>
/// A <c>[Masked]</c> member is shown only where its policy allows, for the caller asking, and reads as
/// null everywhere else — a navigation as no row, a collection as no elements — wherever the query reads
/// it. So a filter, an ordering, a group or an aggregate over it says nothing a returned value would not.
/// </summary>
public class MaskTests
{
    // The model a generated client holds for Engagement: a masked value type widened to its nullable.
    public class EngagementModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public string Agency { get; init; } = null!;
        public decimal? Rate { get; init; }
        public string BankAccount { get; init; } = null!;
        public int? DepartmentId { get; init; }
        public DepartmentModel? Department { get; init; }
        public IReadOnlyList<TimesheetModel> Timesheets { get; init; } = null!;
        public IReadOnlyList<string> Allowances { get; init; } = null!;
        public int? Grade { get; init; }
    }

    public class DepartmentModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
    }

    public class TimesheetModel
    {
        public int Id { get; init; }
        public int EngagementId { get; init; }
        public decimal Hours { get; init; }
    }

    static string[] members = ["Id", "Name", "Agency", "Rate", "BankAccount", "DepartmentId", "Grade"];

    [Test]
    public async Task ACallerWithNoGrantReadsNothingMasked()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Engagements(context)
            .OrderBy(_ => _.Name)
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => _.Name)).IsEquivalentTo(["Ada", "Grace", "Linus"], CollectionOrdering.Matching);
            await Assert.That(rows.Select(_ => _.Rate)).All(_ => _ is null);
            await Assert.That(rows.Select(_ => (object?) _.BankAccount)).All(_ => _ is null);
            await Assert.That(rows.Select(_ => _.Grade)).All(_ => _ is null);

            // What is not masked reads as it is.
            await Assert.That(rows.Select(_ => _.DepartmentId is null)).IsEquivalentTo([false, false, true], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ACallerReadsTheRowsItsPolicyShows()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Engagements(context, Desk("Acme"))
            .OrderBy(_ => _.Name)
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => _.Rate)).IsEquivalentTo(new decimal?[] {120.50m, null, 80}, CollectionOrdering.Matching);
            await Assert.That(rows.Select(_ => (string?) _.BankAccount)).IsEquivalentTo(new string?[] {"111", null, null}, CollectionOrdering.Matching);
        }
    }

    // One processor, two callers one after the other: neither reads the other's grant.
    [Test]
    public async Task EachCallerReadsTheirOwn()
    {
        await using var context = TestContext.CreateSeeded();

        var acme = await Rates(context, Desk("Acme"));
        var bolt = await Rates(context, Desk("Bolt"));

        using (Assert.Multiple())
        {
            await Assert.That(acme).IsEquivalentTo(new decimal?[] {120.50m, null, 80}, CollectionOrdering.Matching);
            await Assert.That(bolt).IsEquivalentTo(new decimal?[] {null, 95, null}, CollectionOrdering.Matching);
        }
    }

    static async Task<List<decimal?>> Rates(TestContext context, IServiceProvider services)
    {
        var rows = await Engagements(context, services)
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Rate})
            .ToListAsync();
        return rows.Select(_ => _.Rate).ToList();
    }

    // Grace's rate is 95 and hidden from this caller, so a filter over 90 cannot find her: the filter
    // reads the masked value, not the column.
    [Test]
    public async Task AWhereReadsTheMaskedValue()
    {
        await using var context = TestContext.CreateSeeded();

        var names = await Engagements(context, Desk("Acme"))
            .Where(_ => _.Rate > 90)
            .Select(_ => new {_.Name})
            .ToListAsync();

        await Assert.That(names.Select(_ => _.Name)).IsEquivalentTo(["Ada"]);
    }

    // Ordered by a value the caller cannot see, a hidden row sorts as the null it reads as, rather than
    // where its rate would put it.
    [Test]
    public async Task AnOrderByReadsTheMaskedValue()
    {
        await using var context = TestContext.CreateSeeded();

        var names = await Engagements(context, Desk("Acme"))
            .OrderByDescending(_ => _.Rate)
            .ThenBy(_ => _.Name)
            .Select(_ => new {_.Name})
            .ToListAsync();

        await Assert.That(names.Select(_ => _.Name)).IsEquivalentTo(["Ada", "Linus", "Grace"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AGroupReadsTheMaskedValue()
    {
        await using var context = TestContext.CreateSeeded();

        var groups = await Engagements(context, Desk("Bolt"))
            .GroupBy(_ => _.Rate)
            .Select(_ => new {_.Key, Count = _.Count()})
            .ToListAsync();

        await Assert.That(groups.OrderBy(_ => _.Key).Select(_ => (_.Key, _.Count))).IsEquivalentTo([((decimal?) null, 2), (95m, 1)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnAggregateReadsTheMaskedValue()
    {
        await using var context = TestContext.CreateSeeded();

        var total = await Engagements(context, Desk("Acme")).SumAsync(_ => _.Rate);
        var accounts = await Engagements(context, Desk("Acme")).CountAsync(_ => _.BankAccount != null);
        var hidden = await Engagements(context).CountAsync(_ => _.Rate != null);

        using (Assert.Multiple())
        {
            await Assert.That(total).IsEqualTo(200.50m);
            await Assert.That(accounts).IsEqualTo(1);
            await Assert.That(hidden).IsEqualTo(0);
        }
    }

    // A rule about the caller alone is settled while the query compiles; what the query computes from
    // the hidden value is still computed in the database, from the null it reads as, rather than
    // evaluated on the server over a null.
    [Test]
    public async Task ARuleAboutTheCallerAloneStillComputes()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Engagements(context)
            .OrderBy(_ => _.Name)
            .Select(_ => new {Rounded = (decimal?) Math.Round(_.Rate!.Value), Upper = (string?) _.BankAccount.ToUpper()})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => _.Rounded)).All(_ => _ is null);
            await Assert.That(rows.Select(_ => _.Upper)).All(_ => _ is null);
        }
    }

    // A navigation is hidden with everything read through it: flat, in a nested object, and in a filter.
    [Test]
    public async Task ANavigationIsHiddenWithEverythingReadThroughIt()
    {
        await using var context = TestContext.CreateSeeded();
        var services = Desk("Acme");

        var flat = await Engagements(context, services)
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, Department = _.Department!.Name})
            .ToListAsync();
        var nested = await Engagements(context, services)
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, Department = new {Id = (int?) _.Department!.Id, Name = (string?) _.Department.Name}})
            .ToListAsync();
        var filtered = await Engagements(context, services)
            .Where(_ => _.Department!.Name == "Sales")
            .Select(_ => new {_.Name})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(flat.Select(_ => (string?) _.Department)).IsEquivalentTo(new string?[] {"Engineering", null, null}, CollectionOrdering.Matching);
            await Assert.That(nested.Select(_ => _.Department.Id is null)).IsEquivalentTo([false, true, true], CollectionOrdering.Matching);
            await Assert.That(nested.Select(_ => _.Department.Name)).IsEquivalentTo(new string?[] {"Engineering", null, null}, CollectionOrdering.Matching);
            await Assert.That(filtered).IsEmpty();
        }
    }

    // A collection is hidden as no elements: counted, folded, tested and returned.
    [Test]
    public async Task ACollectionIsHiddenAsNoElements()
    {
        await using var context = TestContext.CreateSeeded();
        var services = Desk("Acme");

        var rows = await Engagements(context, services)
            .OrderBy(_ => _.Name)
            .Select(_ => new
            {
                _.Name,
                Count = _.Timesheets.Count,
                Hours = _.Timesheets.Sum(_ => _.Hours),
                Billed = _.Timesheets.Select(_ => _.Hours).ToList()
            })
            .ToListAsync();
        var billing = await Engagements(context, services)
            .Where(_ => _.Timesheets.Any())
            .Select(_ => new {_.Name})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => (_.Name, _.Count, _.Hours))).IsEquivalentTo([("Ada", 2, 15.5m), ("Grace", 0, 0m), ("Linus", 0, 0m)], CollectionOrdering.Matching);
            await Assert.That(rows.Select(_ => _.Billed.Count)).IsEquivalentTo([2, 0, 0], CollectionOrdering.Matching);
            await Assert.That(billing.Select(_ => _.Name)).IsEquivalentTo(["Ada"]);
        }
    }

    [Test]
    public async Task ACollectionOfValuesIsHiddenAsNoElements()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Engagements(context, Desk("Bolt"))
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, Allowances = _.Allowances.ToList()})
            .ToListAsync();
        var phones = await Engagements(context, Desk("Acme"))
            .CountAsync(_ => _.Allowances.Contains("Phone"));

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => string.Join(',', _.Allowances))).IsEquivalentTo(["", "Phone", ""], CollectionOrdering.Matching);
            await Assert.That(phones).IsEqualTo(0);
        }
    }

    // The host's policy replaces the attribute's, for the member it names alone.
    [Test]
    public async Task TheHostsPolicyReplacesTheAttributes()
    {
        await using var context = TestContext.CreateSeeded();
        var client = new ScryClient((request, _) => Task.FromResult(openGrades.Execute(request, context, EmptyServiceProvider.Instance)));

        var rows = await client
            .Source<EngagementModel>("Engagement", members)
            .OrderBy(_ => _.Name)
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => _.Grade)).IsEquivalentTo(new int?[] {3, 2, 1}, CollectionOrdering.Matching);
            await Assert.That(rows.Select(_ => _.Rate)).All(_ => _ is null);
        }
    }

    static ScryProcessor openGrades = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            // begin-snippet: addMaskPolicy
            options.AddMaskPolicy<Engagement, OpenGradePolicy>(_ => _.Grade);
            // end-snippet
        });

    // Masking is the model's to declare, since it is what a client is generated with room for the null
    // for: a host may choose the policy of a marked member, and may not mark one.
    [Test]
    public async Task AHostCannotMaskAMemberTheModelDoesNotMark()
    {
        var exception = Assert.ThrowsExactly<Exception>(
            () => ScryProcessor.Create<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.AddMaskPolicy<Engagement, OpenGradePolicy>(_ => _.Name);
                }));

        await Assert.That(exception.Message).Contains("'Engagement.Name', which the model does not mark [Masked]");
    }

    // The condition is the policy's, in the statement, with the agency it compares with bound as a
    // parameter: one statement for every caller, and never a caller's grant spelled into the SQL.
    [Test]
    public async Task TheConditionIsInTheStatementWithItsLiteralsBound()
    {
        await using var context = TestContext.CreateSeeded();
        var request = Translator()
            .Source<EngagementModel>("Engagement", members)
            .Select(_ => new {_.Rate})
            .ToScryRequest();

        var sql = SharedProcessor.Instance.ToQueryString(request, context, Desk("Acme"));

        using (Assert.Multiple())
        {
            await Assert.That(sql).Contains("CASE");
            await Assert.That(sql).Contains("DECLARE");
            await Assert.That(sql).Contains("[Agency] = @");
            await Assert.That(sql).DoesNotContain("[Agency] = N'Acme'");
        }
    }

    // A masked member reads as null wherever it is hidden, whatever its column says, so a page ordered
    // by one is no total order to seek past, and is paged by offset.
    [Test]
    public async Task APageOrderedByAMaskedMemberCarriesNoCursor()
    {
        await using var context = TestContext.CreateSeeded();

        var page = await Engagements(context, Desk("Acme"))
            .OrderBy(_ => _.Rate)
            .Select(_ => new {_.Name})
            .ToPageAsync(2);

        using (Assert.Multiple())
        {
            await Assert.That(page.HasMore).IsTrue();
            await Assert.That(page.Cursor).IsNull();
        }
    }

    // The disclosure record names a row reached through a masked navigation only where it was shown:
    // Ada's department was sent to this caller, Grace's was not, and Linus has none.
    [Test]
    public async Task TheRecordNamesARowReachedThroughAMaskOnlyWhereItWasShown()
    {
        var (processor, store) = Disclosures.Audited();
        var request = Disclosures.From<EngagementModel>("Engagement")
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, _.Rate, Department = _.Department!.Name})
            .ToScryRequest();

        await Disclosures.Buffered(processor, request, Desk("Acme"));

        await Verify(await Disclosures.Shape(store));
    }

    // Described as the nullable it reads as, which is what a client is generated with.
    [Test]
    public async Task AMaskedValueIsDescribedAsItsNullable()
    {
        var engagement = SharedProcessor.Instance.Describe().Types.Single(_ => _.Model == "EngagementQueryModel");
        var displays = engagement.Members.ToDictionary(_ => _.Name, _ => _.TypeDisplay);

        using (Assert.Multiple())
        {
            await Assert.That(displays["Rate"]).IsEqualTo("decimal?");
            await Assert.That(displays["Grade"]).IsEqualTo("int?");
            await Assert.That(displays["BankAccount"]).IsEqualTo("string");
            await Assert.That(displays["Department"]).IsEqualTo("DepartmentQueryModel?");
            await Assert.That(displays["Id"]).IsEqualTo("int");
        }
    }

    // What a query reads of a masked member depends on who asked, with nothing in a URL to say which,
    // so answering one conditionally needs a cache scope.
    [Test]
    public async Task ASourceReadingAMaskedMemberDependsOnTheCaller()
    {
        var engagement = SharedProcessor.Instance.CallerDependentSources.Single(_ => _.Source == "Engagement");

        await Assert.That(engagement.Why).Contains("masked member");
    }

    static IServiceProvider Desk(string agency) =>
        new ServiceCollection()
            .AddSingleton(new PayDesk {Agency = agency})
            .BuildServiceProvider();

    static IQueryable<EngagementModel> Engagements(TestContext context, IServiceProvider? services = null) =>
        new ScryClient((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context, services ?? EmptyServiceProvider.Instance)))
            .Source<EngagementModel>("Engagement", members);

    static ScryClient Translator() =>
        new((_, _) => throw new("These tests inspect the translated request; they do not send it."));
}
