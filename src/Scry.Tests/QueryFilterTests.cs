/// <summary>
/// A query reads past the model's query filters only where it asks with <c>IgnoreQueryFilters()</c>, the
/// host allows it, and the host's policy allows the caller: the whole query then reads past the filters
/// the host named, or past every filter where it named none, and still through every row policy.
/// </summary>
public class QueryFilterTests
{
    public class NoticeModel
    {
        public int Id { get; init; }
        public string Title { get; init; } = null!;
        public bool Deleted { get; init; }
        public int? BoardId { get; init; }
        public BoardModel? Board { get; init; }
    }

    public class BoardModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public bool Archived { get; init; }
        public bool Private { get; init; }
        public IReadOnlyList<NoticeModel> Notices { get; init; } = null!;
    }

    static string[] noticeMembers = ["Id", "Title", "Deleted", "BoardId"];
    static string[] boardMembers = ["Id", "Name", "Archived", "Private"];

    // begin-snippet: allowIgnoringQueryFilters
    static ScryProcessor liftingAll = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowIgnoringQueryFilters();
        });
    // end-snippet

    // begin-snippet: allowIgnoringNamedQueryFilters
    static ScryProcessor liftingArchive = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowIgnoringQueryFilters<ArchivistPolicy>("Archive");
        });
    // end-snippet

    static ScryProcessor archivists = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowIgnoringQueryFilters<ArchivistPolicy>();
        });

    static ScryProcessor liftingPastAPolicy = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowIgnoringQueryFilters();
            options.AddPolicy<Notice, NoFireDrills>();
        });

    [Test]
    public async Task AQueryReadsWhatTheFiltersLeave()
    {
        await using var context = TestContext.CreateSeeded();

        using (Assert.Multiple())
        {
            await Assert.That(await Titles(Notices(liftingAll, context))).IsEquivalentTo(["Old rota", "Pay rise", "Welcome"], CollectionOrdering.Matching);
            await Assert.That(await Names(Boards(liftingAll, context))).IsEquivalentTo(["Lobby"], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task IgnoringTheFiltersReadsWhatTheyHide()
    {
        await using var context = TestContext.CreateSeeded();

        // begin-snippet: ignoreQueryFiltersUsage
        var notices = await Notices(liftingAll, context)
            .IgnoreQueryFilters()
            .Where(_ => _.Deleted)
            .Select(_ => new {_.Title})
            .ToListAsync();
        // end-snippet

        using (Assert.Multiple())
        {
            await Assert.That(notices.Select(_ => _.Title)).IsEquivalentTo(["Fire drill"]);
            await Assert.That(await Titles(Notices(liftingAll, context).IgnoreQueryFilters())).IsEquivalentTo(["Fire drill", "Old rota", "Pay rise", "Welcome"], CollectionOrdering.Matching);
            await Assert.That(await Names(Boards(liftingAll, context).IgnoreQueryFilters())).IsEquivalentTo(["Attic", "Lobby", "Staff"], CollectionOrdering.Matching);
        }
    }

    // As EF applies it: to every source the query reads, so a navigation reaches a row its own filter
    // hides, and a collection counts its hidden elements.
    [Test]
    public async Task TheWholeQueryReadsPastTheFilters()
    {
        await using var context = TestContext.CreateSeeded();

        var filtered = await Notices(liftingAll, context)
            .OrderBy(_ => _.Title)
            .Select(_ => new {_.Title, Board = _.Board!.Name})
            .ToListAsync();
        var lifted = await Notices(liftingAll, context)
            .OrderBy(_ => _.Title)
            .Select(_ => new {_.Title, Board = _.Board!.Name})
            .IgnoreQueryFilters()
            .ToListAsync();
        var counts = await Boards(liftingAll, context)
            .IgnoreQueryFilters()
            .OrderBy(_ => _.Name)
            .Select(_ => new {_.Name, _.Notices.Count})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(filtered.Select(_ => $"{_.Title}: {_.Board}")).IsEquivalentTo(["Old rota: ", "Pay rise: ", "Welcome: Lobby"], CollectionOrdering.Matching);
            await Assert.That(lifted.Select(_ => $"{_.Title}: {_.Board}")).IsEquivalentTo(["Fire drill: Lobby", "Old rota: Attic", "Pay rise: Staff", "Welcome: Lobby"], CollectionOrdering.Matching);
            await Assert.That(counts.Select(_ => $"{_.Name}: {_.Count}")).IsEquivalentTo(["Attic: 1", "Lobby: 2", "Staff: 1"], CollectionOrdering.Matching);
        }
    }

    // A host naming filters lifts those alone: the privacy filter beside the archive one stays, and so
    // does every unnamed filter, which only naming none lifts.
    [Test]
    public async Task OnlyTheNamedFiltersAreLifted()
    {
        await using var context = TestContext.CreateSeeded();
        var archivist = Grant(true);

        var notices = await Notices(liftingArchive, context, archivist)
            .IgnoreQueryFilters()
            .OrderBy(_ => _.Title)
            .Select(_ => new {_.Title, Board = _.Board!.Name})
            .ToListAsync();

        using (Assert.Multiple())
        {
            await Assert.That(await Names(Boards(liftingArchive, context, archivist).IgnoreQueryFilters())).IsEquivalentTo(["Attic", "Lobby"], CollectionOrdering.Matching);
            await Assert.That(notices.Select(_ => $"{_.Title}: {_.Board}")).IsEquivalentTo(["Old rota: Attic", "Pay rise: ", "Welcome: Lobby"], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task AServerLiftingNothingRefusesTheQuery()
    {
        await using var context = TestContext.CreateSeeded();

        var refused = await Assert.ThrowsExactlyAsync<ScryValidationException>(
            () => Titles(Notices(SharedProcessor.Instance, context).IgnoreQueryFilters()));

        await Assert.That(refused!.Message).Contains("lifts no query filters");
    }

    // Refused rather than answered without the hidden rows, which a caller could not tell from there
    // being none. The policy is asked only of a query lifting the filters.
    [Test]
    public async Task ACallerThePolicyRefusesIsRefused()
    {
        await using var context = TestContext.CreateSeeded();

        var refused = await Assert.ThrowsExactlyAsync<ScryPermissionException>(
            () => Titles(Notices(archivists, context, Grant(false)).IgnoreQueryFilters()));
        var unknown = await Assert.ThrowsExactlyAsync<ScryPermissionException>(
            () => Titles(Notices(archivists, context).IgnoreQueryFilters()));

        using (Assert.Multiple())
        {
            await Assert.That(refused!.Message).Contains("may not lift the query filters");
            await Assert.That(unknown).IsNotNull();
            await Assert.That(await Titles(Notices(archivists, context, Grant(true)).IgnoreQueryFilters())).Count().IsEqualTo(4);
            await Assert.That(await Titles(Notices(archivists, context, Grant(false)))).Count().IsEqualTo(3);
        }
    }

    // A row policy is not a query filter: lifting the filters leaves it where it was.
    [Test]
    public async Task RowPoliciesStillApply()
    {
        await using var context = TestContext.CreateSeeded();

        var titles = await Titles(Notices(liftingPastAPolicy, context).IgnoreQueryFilters());

        await Assert.That(titles).IsEquivalentTo(["Old rota", "Pay rise", "Welcome"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheStatementCarriesNoFilter()
    {
        await using var context = TestContext.CreateSeeded();
        var filtered = Translator()
            .Source<NoticeModel>("Notice", noticeMembers)
            .Select(_ => new {_.Title})
            .ToScryRequest();
        var lifted = Translator()
            .Source<NoticeModel>("Notice", noticeMembers)
            .IgnoreQueryFilters()
            .Select(_ => new {_.Title})
            .ToScryRequest();

        using (Assert.Multiple())
        {
            await Assert.That(liftingAll.ToQueryString(filtered, context, EmptyServiceProvider.Instance)).Contains("[Deleted]");
            await Assert.That(liftingAll.ToQueryString(lifted, context, EmptyServiceProvider.Instance)).DoesNotContain("[Deleted]");
        }
    }

    // Said of the whole query wherever it is written, so it travels once, first: one query, one request.
    [Test]
    public async Task TheOperatorIsSentFirstAndOnce()
    {
        var request = Translator()
            .Source<NoticeModel>("Notice", noticeMembers)
            .Where(_ => _.Deleted)
            .IgnoreQueryFilters()
            .OrderBy(_ => _.Title)
            .IgnoreQueryFilters()
            .ToScryRequest();

        await Assert.That(request.Pipeline.Select(_ => _.GetType().Name)).IsEquivalentTo(["IgnoreQueryFiltersOp", "WhereOp", "OrderByOp", "SelectOp"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ASideCannotLiftTheFilters()
    {
        var client = Translator();
        var notices = client.Source<NoticeModel>("Notice", noticeMembers);
        var boards = client.Source<BoardModel>("Board", boardMembers);

        var joined = Assert.ThrowsExactly<NotSupportedException>(
            () => boards
                .Join(
                    notices.IgnoreQueryFilters(),
                    _ => _.Id,
                    _ => _.BoardId,
                    (board, notice) => new {board.Name, notice.Title})
                .ToScryRequest());
        var member = Assert.ThrowsExactly<NotSupportedException>(
            () => boards
                .Where(_ => notices.IgnoreQueryFilters().Select(_ => _.Id).Contains(_.Id))
                .ToScryRequest());

        using (Assert.Multiple())
        {
            await Assert.That(joined.Message).Contains("not supported on the inner side of a join");
            await Assert.That(member.Message).Contains("not supported on the source of a membership test");
        }
    }

    // What a client of another language could send: the server holds the operator to its one place.
    [Test]
    public async Task TheServerHoldsTheOperatorToItsPlace()
    {
        await using var context = TestContext.CreateSeeded();
        var where = new WhereOp(new MemberNode(["Deleted"]));
        var late = new QueryRequest(WireFormat.Version, "Notice", [where, new IgnoreQueryFiltersOp()]);
        var side = new QueryRequest(
            WireFormat.Version,
            "Board",
            [
                new JoinOp(
                    "Notice",
                    JoinKind.Inner,
                    new MemberNode(["Id"]),
                    new MemberNode(["BoardId"]),
                    null,
                    [new("Title", JoinSide.Inner, ["Title"])])
                {
                    InnerOps = [new IgnoreQueryFiltersOp()]
                }
            ]);

        var lateRefusal = Assert.ThrowsExactly<ScryValidationException>(() => liftingAll.Execute(late, context));
        var sideRefusal = Assert.ThrowsExactly<ScryValidationException>(() => liftingAll.Execute(side, context));

        using (Assert.Multiple())
        {
            await Assert.That(lateRefusal.Message).Contains("first in the pipeline");
            await Assert.That(sideRefusal.Message).Contains("not allowed on a join's inner side");
        }
    }

    // A restore's row is one the filter hides: found past it, through the row's policies, as the
    // command asks.
    [Test]
    public async Task ARestoreFindsTheRowTheFilterHides()
    {
        await using var host = await CommandHost.Start("QueryFilterRestore");
        var id = await SeedDeletedNotice(host);

        var receipts = await host.Send("RestoreNotice", new {id});

        await using var reading = host.Database.NewDbContext();
        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(reading.Notices.Single(_ => _.Id == id).Deleted).IsFalse();
        }
    }

    // A command lifts what the host lets queries lift and nothing more: past the archive filter alone
    // the notice's own filter still hides it, so there is no row to restore.
    [Test]
    public async Task ARestoreLiftsOnlyWhatTheHostAllows()
    {
        await using var host = await CommandHost.Start("QueryFilterRestoreNamed", _ => _.AllowIgnoringQueryFilters("Archive"));
        var id = await SeedDeletedNotice(host);

        var missing = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("RestoreNotice", new {id}));

        await Assert.That(missing!.Message).IsEqualTo(ScryCommandNotFoundException.TargetMessage);
    }

    [Test]
    public async Task AHostServingARestoreHasToLiftSomething()
    {
        var exception = Assert.ThrowsExactly<Exception>(
            () => ScryProcessor.Create<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.MaxPendingCommands = 10;
                }));

        await Assert.That(exception.Message).Contains("'RestoreNotice' finds its row past the query filters, but this host lifts none");
    }

    // EF lifts a key no filter has without complaint, so a misspelt one would lift nothing.
    [Test]
    public async Task AFilterTheModelDoesNotDeclareIsRefused()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = ScryProcessor.Create<TestContext>(
            options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.AllowIgnoringQueryFilters("Archive", "Archives");
            });

        var exception = Assert.ThrowsExactly<Exception>(() => processor.EnsureQueryFiltersDeclared(context));

        await Assert.That(exception.Message).Contains("names the query filter 'Archives', which no entity type of TestContext declares");
    }

    [Test]
    public async Task ABlankFilterIsRefused()
    {
        var options = new ScryOptions(typeof(TestContext));

        var exception = Assert.ThrowsExactly<ArgumentException>(() => options.AllowIgnoringQueryFilters(" "));

        await Assert.That(exception.Message).Contains("Name none to lift every filter");
    }

    // A response a cache holds for a caller the policy allowed would be handed to the next identity
    // by a cache that never asks the server. Compiled, since this assembly's model has sources that
    // depend on the caller for reasons of their own, which are named first.
    [Test]
    public async Task APolicyDecidingWhoLiftsNeedsACacheScope()
    {
        var (assembly, _) = CompiledModel.Compile(
            """
            public sealed class FiltersContext : DbContext
            {
            }

            [Queryable] public class A { public int Id { get; set; } }
            """);
        var options = new ScryOptions(assembly.GetType("FiltersContext")!)
        {
            QueryFreshness = (_, _) => ValueTask.FromResult<string?>("v1")
        };
        options.AllowIgnoringQueryFilters<ArchivistPolicy>();
        var processor = new ScryProcessor(Schema.Build(options), options);

        var exception = Assert.ThrowsExactly<Exception>(() => ScryServiceExtensions.RefuseUnscopedCaching(options, processor));
        options.CacheScope = _ => "tenant";

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("Query filter policy 'ArchivistPolicy' decides per caller");
            await Assert.That(() => ScryServiceExtensions.RefuseUnscopedCaching(options, processor)).ThrowsNothing();
        }
    }

    static async Task<int> SeedDeletedNotice(CommandHost host)
    {
        await using var seeding = host.Database.NewDbContext();
        var notice = new Notice
        {
            Title = "Fire drill",
            Deleted = true
        };
        seeding.Notices.Add(notice);
        await seeding.SaveChangesAsync();
        return notice.Id;
    }

    // In one order, whatever order the database answered in.
    static async Task<List<string>> Titles(IQueryable<NoticeModel> notices) =>
        (await notices.Select(_ => new {_.Title}).ToListAsync())
        .Select(_ => _.Title)
        .Order(StringComparer.Ordinal)
        .ToList();

    static async Task<List<string>> Names(IQueryable<BoardModel> boards) =>
        (await boards.Select(_ => new {_.Name}).ToListAsync())
        .Select(_ => _.Name)
        .Order(StringComparer.Ordinal)
        .ToList();

    static IServiceProvider Grant(bool allowed) =>
        new ServiceCollection()
            .AddSingleton(new Archivist {Allowed = allowed})
            .BuildServiceProvider();

    static IQueryable<NoticeModel> Notices(ScryProcessor processor, TestContext context, IServiceProvider? services = null) =>
        Client(processor, context, services).Source<NoticeModel>("Notice", noticeMembers);

    static IQueryable<BoardModel> Boards(ScryProcessor processor, TestContext context, IServiceProvider? services = null) =>
        Client(processor, context, services).Source<BoardModel>("Board", boardMembers);

    static ScryClient Client(ScryProcessor processor, TestContext context, IServiceProvider? services) =>
        new((request, _) => Task.FromResult(processor.Execute(request, context, services ?? EmptyServiceProvider.Instance)));

    static ScryClient Translator() =>
        new((_, _) => throw new("These tests inspect the translated request; they do not send it."));
}

/// <summary>Hides the one notice the filter hides too, so a query lifting the filter still reads past neither.</summary>
public sealed class NoFireDrills :
    IReturnablePolicy<Notice>
{
    public IQueryable<Notice> Filter(IQueryable<Notice> source, ScryPolicyContext context) =>
        source.Where(_ => _.Title != "Fire drill");
}
