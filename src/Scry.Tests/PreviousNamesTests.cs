/// <summary>
/// Covers [PreviousNames]: the names a client generated before a rename keeps sending, which the
/// server still resolves. The test model renames a source (Ticket, was 'Issue'), a member
/// (Employee.Name, was 'FullName'), and an enum value (Status.Contractor, was 'Freelancer').
/// </summary>
public class PreviousNamesTests
{
    [Test]
    public async Task PreviousSourceNameResolves()
    {
        var request = QueryRequest.Create("Issue", [new OrderByOp(new MemberNode(["Name"]), false)]);

        await using var context = TestContext.CreateSeeded();
        var json = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));

        await Assert.That(json).Contains("Login bug");
        // The source resolves to the same ScrySource, so its row policy still applies.
        await Assert.That(json).DoesNotContain("Old typo");
    }

    [Test]
    public async Task PreviousMemberNameResolvesInFilter()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(
                        BinaryOp.Equal,
                        new MemberNode(["FullName"]),
                        new ConstNode("Alice", ClrTypeTag.String))),
                new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))
            ]);

        await using var context = TestContext.CreateSeeded();
        var json = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));

        await Assert.That(json).Contains("Alice");
        await Assert.That(json).DoesNotContain("Carol");
    }

    // A projection keys the response off the name the client asked for, so an old client gets the
    // shape it was generated for even though the member has been renamed server-side.
    [Test]
    public async Task PreviousMemberNameResolvesInProjection()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new OrderByOp(new MemberNode(["FullName"]), false),
                new SelectOp(new([new("FullName", new NodeValue(new MemberNode(["FullName"])))]))
            ]);

        await using var context = TestContext.CreateSeeded();
        var json = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));

        await Assert.That(json).Contains("\"fullName\"");
        await Assert.That(json).Contains("Alice");
    }

    [Test]
    public async Task PreviousEnumValueResolves()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(
                        BinaryOp.Equal,
                        new MemberNode(["Status"]),
                        new ConstNode("Freelancer", ClrTypeTag.Enum))),
                new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))
            ]);

        await using var context = TestContext.CreateSeeded();
        var json = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));

        // Carol is the only Contractor.
        await Assert.That(json).Contains("Carol");
        await Assert.That(json).DoesNotContain("Alice");
    }

    // The payload always carries the current name — never the previous one, and never both, since a
    // value has a single string slot. The response direction is instead handled out of band: a drifted
    // client receives QueryResponse.EnumAliases and its reader translates (see EnumAliasTests). Pinned
    // so response-side dual-naming cannot creep into the payload itself.
    [Test]
    public async Task RenamedEnumValueIsReturnedUnderItsCurrentName()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(
                        BinaryOp.Equal,
                        new MemberNode(["Status"]),
                        new ConstNode("Freelancer", ClrTypeTag.Enum))),
                new SelectOp(new([new("Status", new NodeValue(new MemberNode(["Status"])))]))
            ]);

        await using var context = TestContext.CreateSeeded();
        var json = ScryJson.Serialize(SharedProcessor.Instance.Execute(request, context));

        // Filtered by the previous name, returned under the current one.
        await Assert.That(json).Contains("Contractor");
        await Assert.That(json).DoesNotContain("Freelancer");
    }

    // An enum value the server has never heard of is a rejected query, not a server fault — the
    // shape a stale client hits when a value was renamed without a [PreviousNames] entry.
    [Test]
    public async Task UnknownEnumValueIsRejected()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(
                        BinaryOp.Equal,
                        new MemberNode(["Status"]),
                        new ConstNode("Departed", ClrTypeTag.Enum)))
            ]);

        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<ScryValidationException>(
            () => SharedProcessor.Instance.Execute(request, context));

        await Assert.That(exception.Message).Contains("'Departed' is not a value of enum 'Status'");
    }

    // Previous names are a server-side compatibility affordance, not part of the surface. Leaking
    // them into introspection would put them in generated clients and in the schema stamp, which
    // would defeat drift detection — the rename would stop registering as a change.
    [Test]
    public async Task PreviousNamesAreExcludedFromIntrospection()
    {
        var introspection = SharedProcessor.Instance.Describe();

        await Assert.That(introspection.Sources.Select(_ => _.Name)).DoesNotContain("Issue");
        await Assert.That(introspection.Sources.Select(_ => _.Name)).DoesNotContain("SalesRegion");

        var employee = introspection.Types.Single(_ => _.Model == "EmployeeQueryModel");
        await Assert.That(employee.Members.Select(_ => _.Name)).DoesNotContain("FullName");

        var status = introspection.Enums.Single(_ => _.Name == "Status");
        await Assert.That(status.Values).DoesNotContain("Freelancer");
    }

    // A previous name that is not registered stays an ordinary rejection, so the allow-list is not
    // widened by anything other than the declared names.
    [Test]
    public async Task UnregisteredPreviousNameIsStillRejected()
    {
        var request = QueryRequest.Create(
            "Employee",
            [
                new WhereOp(
                    new BinaryNode(
                        BinaryOp.Equal,
                        new MemberNode(["Surname"]),
                        new ConstNode("Alice", ClrTypeTag.String)))
            ]);

        await using var context = TestContext.CreateSeeded();

        var exception = Assert.ThrowsExactly<ScryValidationException>(
            () => SharedProcessor.Instance.Execute(request, context));

        await Assert.That(exception.Message).Contains("'Surname' is not allow-listed");
    }

    // A command renamed in the model is still taken under the name a deployed client sends: the same
    // class, policy and handler, since the old name is another way to say the new one.
    [Test]
    public async Task ARenamedCommandIsStillTakenUnderItsPreviousName()
    {
        await using var host = await CommandHost.Start("PreviousCommandName");
        int early;
        await using (var reading = host.Database.NewDbContext())
        {
            early = reading.Shifts.Where(_ => _.Name == "Early").Select(_ => _.Id).Single();
        }

        var receipts = await host.Send("ShutShift", new
        {
            id = early
        });

        using (Assert.Multiple())
        {
            await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Seen.Select(_ => _.Command)).Contains("CloseShift");
        }
    }

    // What a caller may do is asked by name too, and the answer cannot tell an old client from a new
    // one: a renamed command is listed under each name it answers to, decided once.
    [Test]
    public async Task ARenamedCommandIsListedUnderEveryNameItAnswersTo()
    {
        await using var host = await CommandHost.Start("PreviousCommandNameListed");
        await using var scope = host.Services.CreateAsyncScope();
        await using var context = host.Database.NewDbContext();

        var capabilities = host.Processor.Capabilities(context, scope.ServiceProvider, new HeaderDictionary());
        var names = capabilities.Commands.Concat((capabilities.Refused ?? []).Select(_ => _.Command)).ToList();

        using (Assert.Multiple())
        {
            await Assert.That(names).Contains("CloseShift");
            await Assert.That(names).Contains("ShutShift");
            await Assert.That(capabilities.Commands.Contains("CloseShift")).IsEqualTo(capabilities.Commands.Contains("ShutShift"));
        }
    }

    // A capability is renamed the same way, and a targeted one's two row members keep their old names
    // as aliases of the members themselves. Nothing of it is described: the surface a client is
    // generated from has the current names alone.
    [Test]
    public async Task ARenamedCapabilityStillAnswersToItsPreviousName()
    {
        var (assembly, _) = CompiledModel.Compile(
            """
            public sealed class Context : DbContext;

            [Queryable]
            public class Board
            {
                public int Id { get; set; }
            }

            [Capability(typeof(Board), Policy = typeof(Anyone))]
            [PreviousNames("Stick")]
            public class Pin;

            public sealed class Anyone : ICapabilityPolicy<Pin>
            {
                public string? Refuse(ScryPolicyContext context) => null;
            }
            """);

        var schema = Schema.Build(new(assembly.GetType("Context")!));
        var resolved = schema.TryGetCapability("Stick", out var capability);
        var board = schema.Types.Single(_ => _.ClrType.Name == "Board");
        var described = ScryJson.Serialize(schema.Describe(new(assembly.GetType("Context")!)));

        using (Assert.Multiple())
        {
            await Assert.That(resolved).IsTrue();
            await Assert.That(capability?.Name).IsEqualTo("Pin");
            await Assert.That(board.TryGetMember("CanStick", out var can) && can.Name == "CanPin").IsTrue();
            await Assert.That(board.TryGetMember("WhyNotStick", out var why) && why.Name == "WhyNotPin").IsTrue();
            await Assert.That(described).DoesNotContain("Stick");
        }
    }

    // A source's previous names are its own. A derived type opted in under it has a wire name of its
    // own and claims none of them — read inheritably, it would claim each one the base does, and the
    // server would refuse the model as naming one previous name twice — so the old name still resolves
    // to the base and nothing else. Compiled, since this assembly's renamed source has no subclass.
    [Test]
    public async Task APreviousNameOnABaseIsNotInheritedByADerivedSource()
    {
        var (assembly, _) = CompiledModel.Compile(
            """
            public sealed class Context : DbContext;

            [Queryable]
            [PreviousNames("Fixture")]
            public class Asset
            {
                public int Id { get; set; }
            }

            [Queryable]
            public class Vehicle : Asset
            {
                public int Wheels { get; set; }
            }
            """);

        var schema = Schema.Build(new(assembly.GetType("Context")!));
        var resolved = schema.TryGetSource("Fixture", out var source);

        using (Assert.Multiple())
        {
            await Assert.That(resolved).IsTrue();
            await Assert.That(source?.ClrType.Name).IsEqualTo("Asset");
            await Assert.That(schema.TryGetSource("Vehicle", out _)).IsTrue();
        }
    }
}