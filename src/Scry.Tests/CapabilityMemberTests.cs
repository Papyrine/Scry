/// <summary>
/// A targeted command adds a <c>bool</c> to its target saying, row by row, whether the caller may send
/// it. To a client it is a member like any other — the default projection carries it, a query filters,
/// orders and groups by it — and the server computes it from the command's policy, in the database.
/// </summary>
public class CapabilityMemberTests
{
    // The model a generated client would hold for Contract: the capability is one more member.
    public class ContractModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public bool CanSealContract { get; init; }
    }

    public class ShiftModel
    {
        public int Id { get; init; }
        public bool CanRenameShift { get; init; }
    }

    static string[] contractMembers = ["Id", "Name", "CanSealContract"];

    [Test]
    public async Task TheDefaultProjectionCarriesIt()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Client(context)
            .Source<ContractModel>("Contract", contractMembers)
            .OrderBy(_ => _.Id)
            .ToListAsync();

        // The sealed contract is refused by the policy's row condition; the others pass it.
        await Assert.That(rows.Select(_ => (_.Id, _.CanSealContract))).IsEquivalentTo([(1, true), (2, true), (UnsealedContractsPolicy.SealedId, false)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AWhereReadsIt()
    {
        await using var context = TestContext.CreateSeeded();

        var ids = await Client(context)
            .Source<ContractModel>("Contract", contractMembers)
            .Where(_ => _.CanSealContract)
            .OrderBy(_ => _.Id)
            .Select(_ => new {_.Id})
            .ToListAsync();

        await Assert.That(ids.Select(_ => _.Id)).IsEquivalentTo([1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AnOrderByReadsIt()
    {
        await using var context = TestContext.CreateSeeded();

        var ids = await Client(context)
            .Source<ContractModel>("Contract", contractMembers)
            .OrderBy(_ => _.CanSealContract)
            .ThenBy(_ => _.Id)
            .Select(_ => new {_.Id})
            .ToListAsync();

        await Assert.That(ids.Select(_ => _.Id)).IsEquivalentTo([UnsealedContractsPolicy.SealedId, 1, 2], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AGroupByReadsIt()
    {
        await using var context = TestContext.CreateSeeded();

        var groups = await Client(context)
            .Source<ContractModel>("Contract", contractMembers)
            .GroupBy(_ => _.CanSealContract)
            .Select(_ => new {_.Key, Count = _.Count()})
            .ToListAsync();

        await Assert.That(groups.OrderBy(_ => _.Key).Select(_ => (_.Key, _.Count))).IsEquivalentTo([(false, 1), (true, 2)], CollectionOrdering.Matching);
    }

    // A caller the policy refuses outright may send the command against no row, so every row says so —
    // and the row condition is never asked.
    [Test]
    public async Task ACommandWideDenialReadsFalseEverywhere()
    {
        await using var context = TestContext.CreateSeeded();
        await using var services = new ServiceCollection()
            .AddSingleton(new CommandGate {Open = false})
            .BuildServiceProvider();

        var rows = await Client(context, services)
            .Source<ContractModel>("Contract", contractMembers)
            .Select(_ => new {_.CanSealContract})
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.CanSealContract)).IsEquivalentTo([false, false, false], CollectionOrdering.Matching);
    }

    // The row condition is the policy's, asked with this call's context: a caller whose desk holds one
    // contract may seal that one and no other, and a caller whose desk holds another reads the reverse —
    // on one processor, one after the other, so neither answer is the other caller's.
    [Test]
    public async Task EachCallerReadsTheirOwnRows()
    {
        await using var context = TestContext.CreateSeeded();
        await using var first = new ServiceCollection()
            .AddSingleton(new SealDesk {Contract = 1})
            .BuildServiceProvider();
        await using var second = new ServiceCollection()
            .AddSingleton(new SealDesk {Contract = 2})
            .BuildServiceProvider();

        var forFirst = await Capabilities(context, first);
        var forSecond = await Capabilities(context, second);

        using (Assert.Multiple())
        {
            await Assert.That(forFirst).IsEquivalentTo([(1, true), (2, false), (UnsealedContractsPolicy.SealedId, false)], CollectionOrdering.Matching);
            await Assert.That(forSecond).IsEquivalentTo([(1, false), (2, true), (UnsealedContractsPolicy.SealedId, false)], CollectionOrdering.Matching);
        }
    }

    static async Task<List<(int Id, bool CanSeal)>> Capabilities(TestContext context, IServiceProvider services)
    {
        var rows = await Client(context, services)
            .Source<ContractModel>("Contract", contractMembers)
            .OrderBy(_ => _.Id)
            .Select(_ => new {_.Id, _.CanSealContract})
            .ToListAsync();
        return rows.Select(_ => (_.Id, _.CanSealContract)).ToList();
    }

    [Test]
    public async Task ACommandWithNoPolicyReadsTrue()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Client(context)
            .Source<ShiftModel>("Shift", ["Id", "CanRenameShift"])
            .Select(_ => new {_.CanRenameShift})
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.CanRenameShift)).IsNotEmpty().And.All(_ => Equals(_, true));
    }

    // The row condition is the policy's expression read against the row, in the statement — and the
    // literal it compares with is bound as a parameter rather than written into the SQL.
    [Test]
    public async Task TheRowConditionIsInTheStatementWithItsLiteralsBound()
    {
        await using var context = TestContext.CreateSeeded();
        var request = Translator()
            .Source<ContractModel>("Contract", contractMembers)
            .Select(_ => new {_.CanSealContract})
            .ToScryRequest();

        var sql = commandsOn.ToQueryString(request, context, EmptyServices.Instance);

        using (Assert.Multiple())
        {
            await Assert.That(sql).Contains("CASE");
            await Assert.That(sql).Contains("DECLARE");
            await Assert.That(sql).DoesNotContain($"<> {UnsealedContractsPolicy.SealedId}");
        }
    }

    [Test]
    public async Task ItIsNotTraversable()
    {
        await using var context = TestContext.CreateSeeded();
        var request = QueryRequest.Create("Contract", [new WhereOp(new MemberNode(["CanSealContract", "Value"]))]);

        var exception = Assert.ThrowsExactly<ScryValidationException>(() => SharedProcessor.Instance.Execute(request, context));

        await Assert.That(exception.Message).Contains("Cannot traverse through non-navigation 'CanSealContract'");
    }

    // Described as the plain bool it reads as, and never as part of a key, a sensitive member, or bytes.
    [Test]
    public async Task ItIsDescribedAsAnOrdinaryBool()
    {
        var contract = SharedProcessor.Instance.Describe().Types.Single(_ => _.Model == "ContractQueryModel");
        var capability = contract.Members.Single(_ => _.Name == "CanSealContract");

        using (Assert.Multiple())
        {
            await Assert.That(capability.TypeDisplay).IsEqualTo("bool");
            await Assert.That(capability.IsCapability).IsTrue();
            await Assert.That(capability.Command).IsEqualTo("SealContract");
            await Assert.That(capability.IsSensitive).IsFalse();
            await Assert.That(contract.Keys ?? []).DoesNotContain("CanSealContract");
        }
    }

    // Declared by the target and inherited by what derives from it, as a member of the base would be.
    [Test]
    public async Task ADerivedTypeInheritsIt()
    {
        var types = SharedProcessor.Instance.Describe().Types;
        var signed = types.Single(_ => _.Model == "SignedContractQueryModel");

        using (Assert.Multiple())
        {
            await Assert.That(signed.Base).IsEqualTo("ContractQueryModel");
            await Assert.That(signed.Members.Select(_ => _.Name)).DoesNotContain("CanSealContract");
        }
    }

    // Each run of a live query is a call of its own, so the capability is decided again on every run:
    // a write that changes what the row condition reads changes what the screen shows.
    [Test]
    public async Task ALiveQueryAnswersAgainWhenACapabilityFlips()
    {
        await using var database = await TestContext.CreateIsolated("CapabilityFlips");
        await using (var seeding = database.NewDbContext())
        {
            seeding.Contracts.Add(
                new()
                {
                    Id = 1,
                    Name = "Lease"
                });
            await seeding.SaveChangesAsync();
        }

        var processor = ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.MaxPendingCommands = 10;
            options.AllowIgnoringQueryFilters();
            options.MaxSubscriptions = 10;
            options.SubscriptionThrottle = TimeSpan.Zero;
            options.SubscriptionPollInterval = null;
        });
        await using var reading = database.NewDbContext();
        var client = new ScryClient(
            (request, _) => Task.FromResult(processor.Execute(request, reading)),
            subscribeTransport: (request, cancel) => processor.Subscribe(request, reading, cancel));

        await using var answers = client
            .Source<ContractModel>("Contract", contractMembers)
            .Where(_ => _.Id == 1)
            .Select(_ => new {_.CanSealContract})
            .Live()
            // ReSharper disable once MethodSupportsCancellation
            .GetAsyncEnumerator();

        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(answers.Current.Select(_ => _.CanSealContract)).IsEquivalentTo([true], CollectionOrdering.Matching);

        // Written through a context carrying the interceptor, which is what reports the save to the
        // live query. Spelled out rather than imported: EF's query extensions share names with Scry's.
        var options = Microsoft.EntityFrameworkCore.SqlServerDbContextOptionsExtensions
            .UseSqlServer(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<TestContext>(), database.ConnectionString)
            .AddInterceptors(new ScryChangeInterceptor(processor.Changes))
            .Options;
        await using (var writing = new TestContext(options))
        {
            var contract = writing.Contracts.Single(_ => _.Id == 1);
            contract.Name = "";
            await writing.SaveChangesAsync();
        }

        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(answers.Current.Select(_ => _.CanSealContract)).IsEquivalentTo([false], CollectionOrdering.Matching);
    }

    public class ReasonedShiftModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public bool CanCloseShift { get; init; }
        public string? WhyNotCloseShift { get; init; }
        public string? WhyNotRenameShift { get; init; }
    }

    public class ReasonedContractModel
    {
        public int Id { get; init; }
        public bool CanSealContract { get; init; }
        public string? WhyNotSealContract { get; init; }
    }

    static string[] reasonedShiftMembers = ["Id", "Name", "CanCloseShift", "WhyNotCloseShift", "WhyNotRenameShift"];
    static string[] reasonedContractMembers = ["Id", "CanSealContract", "WhyNotSealContract"];

    // The model a client generated before CloseShift was renamed still holds.
    public class ShutShiftModel
    {
        public string Name { get; init; } = null!;
        public bool CanShutShift { get; init; }
        public string? WhyNotShutShift { get; init; }
    }

    // A renamed command's two members answer to the names they had, decided as the current ones are.
    [Test]
    public async Task ARenamedCommandsMembersAnswerToTheirPreviousNames()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Client(context)
            .Source<ShutShiftModel>("Shift", ["Name", "CanShutShift", "WhyNotShutShift"])
            .Where(_ => !_.CanShutShift)
            .OrderBy(_ => _.Name)
            .ToListAsync();

        (string, bool, string?)[] expected = [("Late", false, CloseShiftPolicy.PastMidnight)];

        await Assert.That(rows.Select(_ => (_.Name, _.CanShutShift, _.WhyNotShutShift)))
            .IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    // A row the policy refuses reads the reason it gives that row, and a row it allows reads null —
    // exactly where the capability reads true. A command with no policy refuses nothing.
    [Test]
    public async Task ARefusedRowReadsItsReason()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Client(context)
            .Source<ReasonedShiftModel>("Shift", reasonedShiftMembers)
            .OrderBy(_ => _.Name)
            .ToListAsync();

        (string, bool, string?, string?)[] expected = [("Early", true, null, null), ("Late", false, CloseShiftPolicy.PastMidnight, null)];

        await Assert.That(rows.Select(_ => (_.Name, _.CanCloseShift, _.WhyNotCloseShift, _.WhyNotRenameShift)))
            .IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACommandWideRefusalReadsItsReasonEverywhere()
    {
        await using var context = TestContext.CreateSeeded();
        await using var services = new ServiceCollection()
            .AddSingleton(new CommandGate {Open = false})
            .BuildServiceProvider();

        var rows = await Client(context, services)
            .Source<ReasonedShiftModel>("Shift", reasonedShiftMembers)
            .Select(_ => new {_.WhyNotCloseShift})
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.WhyNotCloseShift)).IsNotEmpty().And.All(_ => _ == CloseShiftPolicy.Shut);
    }

    // A plain policy gives no reason, so a row it refuses reads the server's default line.
    [Test]
    public async Task APlainPolicysRefusalReadsTheDefault()
    {
        await using var context = TestContext.CreateSeeded();

        var rows = await Client(context)
            .Source<ReasonedContractModel>("Contract", reasonedContractMembers)
            .OrderBy(_ => _.Id)
            .ToListAsync();

        (int, bool, string?)[] expected = [(1, true, null), (2, true, null), (UnsealedContractsPolicy.SealedId, false, "Not permitted.")];

        await Assert.That(rows.Select(_ => (_.Id, _.CanSealContract, _.WhyNotSealContract)))
            .IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheDefaultIsTheServersToSay()
    {
        await using var context = TestContext.CreateSeeded();
        var processor = ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.MaxPendingCommands = 10;
            options.AllowIgnoringQueryFilters();
            options.DefaultRefusal = "Ask the office.";
        });
        var client = new ScryClient((request, _) => Task.FromResult(processor.Execute(request, context, EmptyServices.Instance)));

        var rows = await client
            .Source<ReasonedContractModel>("Contract", reasonedContractMembers)
            .Where(_ => _.WhyNotSealContract != null)
            .Select(_ => new {_.WhyNotSealContract})
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.WhyNotSealContract))
            .IsEquivalentTo<IEnumerable<string?>, string?>(["Ask the office."], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AWhereReadsTheReason()
    {
        await using var context = TestContext.CreateSeeded();

        var names = await Client(context)
            .Source<ReasonedShiftModel>("Shift", reasonedShiftMembers)
            .Where(_ => _.WhyNotCloseShift == CloseShiftPolicy.PastMidnight)
            .Select(_ => new {_.Name})
            .ToListAsync();

        await Assert.That(names.Select(_ => _.Name)).IsEquivalentTo(["Late"], CollectionOrdering.Matching);
    }

    // The reasons are bound as parameters, as the row condition's literals are, never written into the SQL.
    [Test]
    public async Task TheReasonsAreBound()
    {
        await using var context = TestContext.CreateSeeded();
        var request = Translator()
            .Source<ReasonedShiftModel>("Shift", reasonedShiftMembers)
            .Select(_ => new {_.WhyNotCloseShift})
            .ToScryRequest();

        var sql = commandsOn.ToQueryString(request, context, EmptyServices.Instance);

        using (Assert.Multiple())
        {
            await Assert.That(sql).Contains("CASE");
            await Assert.That(sql).DoesNotContain("THEN N'");
        }
    }

    // With commands off nothing can be sent, and every row says so in the server's default line.
    [Test]
    public async Task WithCommandsOffEveryRowReadsTheDefault()
    {
        await using var context = TestContext.CreateSeeded();
        var client = new ScryClient((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context, EmptyServices.Instance)));

        var rows = await client
            .Source<ReasonedShiftModel>("Shift", reasonedShiftMembers)
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.WhyNotCloseShift)).IsNotEmpty().And.All(_ => _ == "Not permitted.");
    }

    [Test]
    public async Task TheReasonIsDescribedAsANullableString()
    {
        var shift = SharedProcessor.Instance.Describe().Types.Single(_ => _.Model == "ShiftQueryModel");
        var reason = shift.Members.Single(_ => _.Name == "WhyNotCloseShift");

        using (Assert.Multiple())
        {
            await Assert.That(reason.TypeDisplay).IsEqualTo("string?");
            await Assert.That(reason.IsCapability).IsTrue();
            await Assert.That(reason.Command).IsEqualTo("CloseShift");
            await Assert.That(reason.NeedsNullDefault).IsFalse();
        }
    }

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static ScryClient Client(TestContext context, IServiceProvider? services = null) =>
        new((request, _) => Task.FromResult(commandsOn.Execute(request, context, services ?? EmptyServices.Instance)));

    // Commands on: a server with them off accepts none, and every capability reads false.
    static ScryProcessor commandsOn = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.MaxPendingCommands = 10;
            options.AllowIgnoringQueryFilters();
        });

    [Test]
    public async Task WithCommandsOffNothingCanBeSent()
    {
        await using var context = TestContext.CreateSeeded();
        var client = new ScryClient((request, _) => Task.FromResult(SharedProcessor.Instance.Execute(request, context, EmptyServices.Instance)));

        var rows = await client
            .Source<ContractModel>("Contract", contractMembers)
            .ToListAsync();

        await Assert.That(rows.Select(_ => _.CanSealContract)).All(_ => Equals(_, false));
    }

    static ScryClient Translator() =>
        new((_, _) => throw new("These tests inspect the translated request; they do not send it."));

    sealed class EmptyServices :
        IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) =>
            null;
    }
}
