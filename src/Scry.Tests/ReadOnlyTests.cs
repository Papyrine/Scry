/// <summary>
/// A server whose read-only policy says it takes no commands right now: every command refused with the
/// policy's reason, before anything about the caller or the command is asked; every capability and
/// refusal saying so, in the capabilities read and on every row; and a command the model lets through
/// decided as at any other time.
/// </summary>
public class ReadOnlyTests
{
    const string frozen = "The rota is frozen while it is published.";

    [Test]
    public async Task ACommandIsRefusedWithTheReason()
    {
        var freeze = new RotaFreeze {Reason = frozen};
        await using var host = await CommandHost.Start(
            "ReadOnlyRefused",
            register: _ => _.AddSingleton(freeze),
            configure:
            // begin-snippet: useReadOnlyPolicy
            options => options.UseReadOnlyPolicy<RotaFreezePolicy>()
            // end-snippet
        );

        var exception = await Assert.ThrowsExactlyAsync<ScryReadOnlyException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-05"}));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).IsEqualTo(frozen);
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Denied);
            await Assert.That(host.Script.Seen).IsEmpty();
            await Assert.That(host.Processor.PendingCommands).IsEqualTo(0);
        }
    }

    // Before the command's own policy, which refuses this caller with a reason of its own, and before the
    // payload is read, which here would not bind: nothing is told but what every caller is told.
    [Test]
    public async Task ItIsDecidedBeforeTheCallerAndThePayload()
    {
        await using var host = await Frozen("ReadOnlyFirst", new() {Reason = frozen}, _ => _.AddSingleton(new CommandGate {Open = false}));

        var shut = await Assert.ThrowsExactlyAsync<ScryReadOnlyException>(() => host.Send("CloseShift", new {id = 1}));
        var unreadable = await Assert.ThrowsExactlyAsync<ScryReadOnlyException>(() => host.Send("CreateShift", new {colour = "red"}));

        using (Assert.Multiple())
        {
            await Assert.That(shut!.Message).IsEqualTo(frozen);
            await Assert.That(unreadable!.Message).IsEqualTo(frozen);
        }
    }

    // The command that thaws the rota is sent while it is frozen, decided by nothing but its own rules,
    // and once it has run every other command is taken again.
    [Test]
    public async Task ACommandTheModelLetsThroughIsSentAsAtAnyOtherTime()
    {
        var freeze = new RotaFreeze {Reason = frozen};
        await using var host = await Frozen("ReadOnlyThaw", freeze);

        var thawed = await host.Send("ThawRota", new { });
        var created = await host.Send("CreateShift", new {name = "Late", day = "2026-03-05"});

        using (Assert.Multiple())
        {
            await Assert.That(thawed[^1].Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(freeze.Reason).IsNull();
            await Assert.That(created[^1].Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    [Test]
    public async Task AServerThatIsNotReadOnlyTakesCommands()
    {
        await using var host = await Frozen("ReadOnlyOpen", new());

        var created = await host.Send("CreateShift", new {name = "Late", day = "2026-03-05"});

        await Assert.That(created[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // Every command the switch stops is refused with its reason, and the read says why for the server as
    // a whole; the command the model lets through, and a capability that sends nothing, are decided as
    // at any other time. The policy is asked once for the whole read.
    [Test]
    public async Task TheCapabilitiesSayWhy()
    {
        var freeze = new RotaFreeze {Reason = frozen};
        await using var host = await Frozen("ReadOnlyCapabilities", freeze);

        var capabilities = await Capabilities(host);

        using (Assert.Multiple())
        {
            await Assert.That(capabilities.ReadOnly).IsEqualTo(frozen);
            await Assert.That(capabilities.Commands).IsEquivalentTo(["Pin", "ThawRota", "ViewArchive"], CollectionOrdering.Matching);
            await Assert.That(capabilities.Refused!.Select(_ => (_.Command, _.Reason)))
                .IsEquivalentTo(
                    [
                        ("CloseShift", frozen),
                        ("CreateShift", frozen),
                        ("RenameShift", frozen),
                        ("RestoreNotice", frozen),
                        ("ScanContract", frozen),
                        ("SealContract", frozen),
                        ("ShutShift", frozen),
                        ("SubmitReport", frozen)
                    ],
                    CollectionOrdering.Matching);
            await Assert.That(freeze.Reads).IsEqualTo(1);
        }
    }

    [Test]
    public async Task AServerThatIsNotReadOnlySaysNothingOfIt()
    {
        await using var host = await Frozen("ReadOnlyCapabilitiesOpen", new());

        var capabilities = await Capabilities(host);

        using (Assert.Multiple())
        {
            await Assert.That(capabilities.ReadOnly).IsNull();
            await Assert.That(capabilities.Commands).Contains("CreateShift");
        }
    }

    // Every row reads the reason, whatever the command's own policy would have said of it, and the
    // policy is asked once for the whole query however many rows and members read it.
    [Test]
    public async Task EveryRowSaysWhy()
    {
        var freeze = new RotaFreeze {Reason = frozen};
        await using var host = await Frozen("ReadOnlyRows", freeze);
        await using (var seeding = host.Database.NewDbContext())
        {
            seeding.Shifts.Add(
                new()
                {
                    Name = "Late",
                    Day = new(2026, 3, 5)
                });
            await seeding.SaveChangesAsync();
        }

        var rows = await Query(host);

        using (Assert.Multiple())
        {
            await Assert.That(rows.Select(_ => (_.Name, _.CanCloseShift, _.WhyNotCloseShift, _.CanRenameShift)))
                .IsEquivalentTo([("Early", false, (string?) frozen, false), ("Late", false, frozen, false)], CollectionOrdering.Matching);
            await Assert.That(freeze.Reads).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ARowOfAServerThatIsNotReadOnlyReadsItsPolicy()
    {
        await using var host = await Frozen("ReadOnlyRowsOpen", new());

        var rows = await Query(host);

        await Assert.That(rows.Select(_ => (_.Name, _.CanCloseShift, _.WhyNotCloseShift, _.CanRenameShift)))
            .IsEquivalentTo([("Early", true, (string?) null, true)], CollectionOrdering.Matching);
    }

    [Test]
    public async Task APolicyThatCannotBeMadeRefusesToStart()
    {
        await using var host = await CommandHost.Start("ReadOnlyUnresolvable", _ => _.UseReadOnlyPolicy<UnregisteredPolicy>());

        var exception = Assert.ThrowsExactly<Exception>(() => host.Processor.EnsurePoliciesResolvable(host.Services));

        await Assert.That(exception.Message).StartsWith("Read-only policy 'UnregisteredPolicy' on 'every command' cannot be constructed");
    }

    sealed class UnregisteredPolicy(RotaFreeze freeze) :
        IReadOnlyPolicy
    {
        public string? ReadOnly(ScryPolicyContext context) =>
            freeze.Reason;
    }

    public class ShiftModel
    {
        public int Id { get; init; }
        public string Name { get; init; } = null!;
        public bool CanCloseShift { get; init; }
        public string? WhyNotCloseShift { get; init; }
        public bool CanRenameShift { get; init; }
    }

    static string[] shiftMembers = ["Id", "Name", "CanCloseShift", "WhyNotCloseShift", "CanRenameShift"];

    static async Task<List<ShiftModel>> Query(CommandHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var context = host.Database.NewDbContext();
        var client = new ScryClient((request, _) => Task.FromResult(host.Processor.Execute(request, context, scope.ServiceProvider)));
        return await client
            .Source<ShiftModel>("Shift", shiftMembers)
            .OrderBy(_ => _.Name)
            .ToListAsync();
    }

    static async Task<CommandCapabilities> Capabilities(CommandHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await using var context = host.Database.NewDbContext();
        return host.Processor.Capabilities(context, scope.ServiceProvider, new HeaderDictionary());
    }

    static Task<CommandHost> Frozen(string name, RotaFreeze freeze, Action<IServiceCollection>? register = null) =>
        CommandHost.Start(
            name,
            _ => _.UseReadOnlyPolicy<RotaFreezePolicy>(),
            _ =>
            {
                _.AddSingleton(freeze);
                register?.Invoke(_);
            });
}
