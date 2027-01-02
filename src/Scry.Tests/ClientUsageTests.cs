using System.Text.Json.Nodes;

/// <summary>
/// What a server keeps of the requests it answers: their names and their structure under the client
/// version that sent them, never a value, and never at the cost of the request.
/// </summary>
public class ClientUsageTests
{
    static DateTimeOffset firstDay = new(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);

    // Two requests that differ in their values and in which filters they had are one shape, and the
    // filters are kept beside it with the place each goes back to: the outer pipeline, a join's inner
    // side and a set operand. An && is its two halves, and an || is one filter.
    [Test]
    public async Task OneShapeHoldsEveryFilterItWasSentWith()
    {
        var client = new ScryClient((_, _) => throw new("Nothing is sent."));
        var store = new ScryMemoryUsageStore();
        store.AddClient(SharedProcessor.Instance.Describe(), "2027.1");

        void Add(IQueryable<Row> query) =>
            store.Add(query.ToScryRequest() with {Stamp = SharedProcessor.Instance.SchemaStamp});

        var orders = client.Source<Order>("Order");
        string[] regions = ["North", "West", "South"];

        IQueryable<Row> Joined(IQueryable<Order> outer, IQueryable<Order> inner) =>
            outer
                .Join(inner, _ => _.Region, _ => _.Region, (left, right) => new Row(left.Region, right.Amount))
                .Take(20);

        Add(Joined(orders.Where(_ => _.Amount > 100m && _.Region == "North"), orders));
        Add(Joined(orders.Where(_ => _.Region == "West" || _.Grade == 'A'), orders.Where(_ => regions.Contains(_.Code))));
        Add(Joined(orders.Where(_ => _.Region == "South"), orders));

        var kept = store.Read().Clients.Single();
        await Assert.That(kept.Shapes).Count().IsEqualTo(1);

        await Verify(
            kept.Shapes.Select(_ => new
            {
                _.Kind,
                _.Shape,
                _.Rows,
                _.InValues,
                _.Nodes,
                _.Seen.Count,
                Conditions = _.Conditions.Select(condition => $"{condition.Seen.Count}: {condition.Condition}")
            }));
    }

    // Each filter put back alone is a query that is recorded as that shape with that filter: so a
    // condition is never lost, moved or changed by being taken out.
    [Test]
    public async Task EveryFilterGoesBackWhereItWasTakenFrom()
    {
        var restored = 0;
        foreach (var entry in await Corpus())
        {
            var form = UsageForm.Of(entry.Request);
            var shape = ScryJson.DeserializeRequest(form.Shape);

            await Assert.That(UsageForm.Of(shape).Shape).IsEqualTo(form.Shape).Because(entry.Query);

            foreach (var condition in form.Conditions)
            {
                var alone = UsageForm.Of(UsageForm.Restore(shape, condition));
                restored++;
                using (Assert.Multiple())
                {
                    await Assert.That(alone.Shape).IsEqualTo(form.Shape).Because(entry.Query);
                    await Assert.That(alone.Conditions).IsEquivalentTo([condition]).Because(entry.Query);
                }
            }
        }

        await Assert.That(restored).IsGreaterThan(40);
    }

    // Every request of the corpus with a recognizable value written over each of its own, wherever in
    // the JSON one is, and then everything that is kept of them searched for it.
    [Test]
    public async Task NoValueIsKept()
    {
        using var directory = new TemporaryFolder();
        var processor = Processor();
        var store = new ScryMemoryUsageStore();
        store.AddClient(processor.Describe(), "2027.1");

        // And a later page, which no shape of the corpus is: its cursor is one only a server makes.
        var laterPage = Names(stamp: null) with
        {
            Pipeline = [.. Names(stamp: null).Pipeline, new PageOp(10, "sealed")]
        };

        HashSet<string> planted = [];
        foreach (var request in (await Corpus()).Select(_ => _.Request).Append(laterPage))
        {
            var json = JsonNode.Parse(ScryJson.Serialize(request))!;
            Plant(json, planted);
            store.Add(ScryJson.DeserializeRequest(json.ToJsonString()) with {Stamp = processor.SchemaStamp});
        }

        store.Add(
            CommandRequest.Create(
                "RenameShift",
                Guid.NewGuid(),
                JsonSerializer.SerializeToElement(new {id = skipped, name = "canary", nested = new {deep = "canary"}}),
                processor.SchemaStamp));
        store.Table.Add(
            processor.SchemaStamp,
            UsageForm.Of(
                AttachmentRequest.Create("Contract", "Document", [new("canary", ClrTypeTag.String)]),
                ["Id"]),
            default,
            new(int.MaxValue, int.MaxValue, int.MaxValue, null),
            int.MaxValue);

        store.Export(directory.File);
        var file = await File.ReadAllTextAsync(directory.File);
        var held = string.Join('\n', store.Read().Clients.Single().Shapes.SelectMany(_ => (IEnumerable<string>) [_.Shape, .. _.Conditions.Select(condition => condition.Condition)]));

        using (Assert.Multiple())
        {
            // Each place a value can stand had one to lose.
            await Assert.That(planted).IsEquivalentTo(["const", "cursor", "separator", "skip"]);
            await Assert.That(store.Read().Clients.Single().Incomplete).IsFalse();
            await Assert.That(file).Contains("RenameShift");
            await Assert.That(file).Contains("Document");

            foreach (var text in (string[]) [file, held])
            {
                await Assert.That(text).DoesNotContain("canary");
                await Assert.That(text).DoesNotContain(skipped.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    const int skipped = 987654321;

    // Everywhere a request carries a value: a constant, in a filter or in an In, the separator of a
    // joined string, a page's cursor, and how many rows are skipped. How many are asked for is kept, as
    // a number beside the shape.
    static void Plant(JsonNode? node, HashSet<string> planted)
    {
        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                {
                    Plant(item, planted);
                }

                break;

            case JsonObject item:
                var type = (string?) item["$type"];
                if (type == "const" && item["value"] is not null)
                {
                    item["value"] = "canary";
                    planted.Add(type);
                }

                if (type == "skip")
                {
                    item["count"] = skipped;
                    planted.Add(type);
                }

                foreach (var name in (string[]) ["separator", "cursor"])
                {
                    if (item[name] is not null)
                    {
                        item[name] = "canary";
                        planted.Add(name);
                    }
                }

                foreach (var (_, value) in item.ToList())
                {
                    Plant(value, planted);
                }

                break;
        }
    }

    /// <summary>
    /// Every text and number a query's wire request can hold, each said to be a value, which is taken
    /// out, or a name of the model's or the client's, which is kept.
    /// </summary>
    /// <remarks>
    /// The recorded form copies an operator with its values taken out, so an operator the wire gains does
    /// not compile there until it has been handled. One that gains a member does, and its value would be
    /// kept: that is what this is for. Add the member to one of the two lists, and take it out in
    /// <c>UsageForm</c> where it is a value.
    /// </remarks>
    [Test]
    public async Task EveryTextAndNumberOfTheWireIsAValueOrAName()
    {
        string[] values =
        [
            "AggregateNode.Separator",
            "ConstNode.Value",
            "PageOp.Cursor",
            "PageOp.Size",
            "SkipOp.Count",
            "TakeOp.Count"
        ];
        string[] names =
        [
            "CollectionValue.Path",
            // Which of a group's keys, by position.
            "GroupKeyNode.Index",
            "InSourceNode.Root",
            "JoinMember.Name",
            "JoinMember.Path",
            "JoinOp.Root",
            "MemberNode.Path",
            "NestedValue.Path",
            "OfTypeOp.Type",
            "ProjectionMember.Name",
            "SelectManyOp.Path",
            "SetOp.Root",
            "SubqueryNode.Path"
        ];

        var found = new[] {typeof(QueryOp), typeof(Node), typeof(ProjectionValue)}
            .SelectMany(hierarchy => hierarchy.Assembly.GetTypes().Where(_ => _.IsSubclassOf(hierarchy)))
            .Concat([typeof(Projection), typeof(ProjectionMember), typeof(JoinMember)])
            .SelectMany(type => type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(_ => HoldsTextOrNumber(_.PropertyType))
                .Select(_ => $"{type.Name}.{_.Name}"))
            .Order(StringComparer.Ordinal);

        await Assert.That(found).IsEquivalentTo(values.Concat(names).Order(StringComparer.Ordinal), CollectionOrdering.Matching);
    }

    // Anything but the closed sets of the wire (an operator, a function, a flag) and its other records.
    static bool HoldsTextOrNumber(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsGenericType &&
            type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            type = type.GetGenericArguments()[0];
        }

        return !type.IsEnum &&
               type != typeof(bool) &&
               type != typeof(Type) &&
               type.Assembly != typeof(QueryOp).Assembly;
    }

    // With nothing set there is no auditor to call, no store, and nothing running in the background, so
    // what answers a query is what answered it before.
    [Test]
    public async Task AServerWithThisOffRegistersNothing()
    {
        static List<string> Registered(Action<ScryOptions> configure) =>
        [
            .. Collection(configure)
                .Select(_ => _.ServiceType.Name)
                .Order(StringComparer.Ordinal)
        ];

        var off = Registered(_ =>
        {
        });
        var on = Registered(_ => _.UseClientUsage());
        foreach (var name in off)
        {
            on.Remove(name);
        }

        using (Assert.Multiple())
        {
            await Assert.That(off).DoesNotContain(nameof(IScryAuditor));
            await Assert.That(on).IsEquivalentTo(
                [nameof(IHostedService), nameof(IScryAuditor), nameof(IScryUsageStore), nameof(UsageRecorder)],
                CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task WhatTheServerAnswersIsKept()
    {
        var store = new ScryMemoryUsageStore();
        await using var host = Host(store);
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var processor = services.GetRequiredService<ScryProcessor>();
        await using var data = TestContext.CreateSeeded();

        processor.Execute(Names(processor.SchemaStamp), data, services);
        processor.Execute(Names(processor.SchemaStamp), data, services);
        processor.ExecuteBatch(QueryBatchRequest.Create([Names(processor.SchemaStamp)]), data, services);
        processor.FetchAttachment(
            AttachmentRequest.Create("Contract", "Document", [new("1", ClrTypeTag.Int32)], processor.SchemaStamp),
            data,
            services);

        var client = store.Read().Clients.Single();
        using (Assert.Multiple())
        {
            await Assert.That(client.Name).IsEqualTo("2027.1");
            await Assert.That(client.Stamp).IsEqualTo(processor.SchemaStamp);
            await Assert.That(client.Shapes.Single(_ => _.Kind == ScryUsageKind.Query).Seen)
                .IsEqualTo(new(new(2027, 1, 4), new(2027, 1, 4), 3));
            await Assert.That(client.Shapes.Single(_ => _.Kind == ScryUsageKind.Attachment).Shape)
                .IsEqualTo("""{"source":"Contract","member":"Document","keys":["Id"]}""");
        }
    }

    // A query this server refused, one nobody's client sent, and one that failed.
    [Test]
    public async Task WhatIsNoUseOfAClientIsNotKept()
    {
        var store = new ScryMemoryUsageStore();
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        recorder.Record(new(Names(stamp), ScryQueryOutcome.Rejected, default));
        recorder.Record(new(Names(stamp), ScryQueryOutcome.Failed, default));
        recorder.Record(new(Names(stamp), ScryQueryOutcome.Canceled, default));
        recorder.Record(new(Names(stamp: null), ScryQueryOutcome.Success, default));
        recorder.Record(new(Names("another"), ScryQueryOutcome.Success, default));
        await Assert.That(store.Read().Clients.Single().Shapes).IsEmpty();

        // A stream its reader stopped early is canceled too, with the rows it had been sent by then.
        recorder.Record(new(Names(stamp), ScryQueryOutcome.Canceled, default) {Streamed = true, Rows = 1});
        await Assert.That(store.Read().Clients.Single().Shapes).Count().IsEqualTo(1);
    }

    // Who is still out there, answered or not: a client whose every query is refused is the one that
    // most needs to be seen.
    [Test]
    [NotInParallel]
    public async Task RequestsAreCountedByTheClientThatSentThem()
    {
        List<Measured> measured = [];
        using var listener = Listen(measured);
        var store = new Buffered();
        store.Inner.AddClient(SharedProcessor.Instance.Describe() with {SchemaStamp = "before"}, "2026.4");
        store.Inner.AddClient(SharedProcessor.Instance.Describe() with {SchemaStamp = "unlabelled"});
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;
        await recorder.Write(Cancel.None);

        void Record(string? sender, ScryQueryOutcome outcome) =>
            recorder.Record(new(Names(sender), outcome, default));

        Record(stamp, ScryQueryOutcome.Success);
        Record(stamp, ScryQueryOutcome.Failed);
        Record("before", ScryQueryOutcome.Success);
        Record("before", ScryQueryOutcome.Rejected);
        Record("before", ScryQueryOutcome.Rejected);
        Record("unlabelled", ScryQueryOutcome.Success);
        Record("made up", ScryQueryOutcome.Rejected);
        // Sent by a script or an agent, and no client of any version.
        Record(null, ScryQueryOutcome.Success);

        recorder.Record(new(Names("before"), ScryQueryOutcome.Success, default) {Subscribed = true});
        recorder.Record(
            new(null, ScryQueryOutcome.Rejected, default)
            {
                Batch = QueryBatchRequest.Create([Names("before"), Names("before")])
            });

        // Heard of when it was answered and again when it had finished, and one command all the same.
        foreach (var status in (CommandStatus[]) [CommandStatus.Pending, CommandStatus.Completed])
        {
            recorder.Record(
                new(null, ScryQueryOutcome.Success, default)
                {
                    Command = CommandRequest.Create("Rename", Guid.NewGuid(), JsonSerializer.SerializeToElement(new {}), "before"),
                    CommandStatus = status
                });
        }

        await Assert.That(Requests(measured)).IsEquivalentTo(
            [
                "(unknown) rejected: 1",
                "2026.4 rejected: 3",
                "2026.4 success: 2",
                "2026.4 success, live: 1",
                "2027.1 failed: 1",
                "2027.1 success: 1",
                "unlabelled success: 1"
            ],
            CollectionOrdering.Matching);
    }

    // However many stamps a caller makes up, each is a number in a metric and nothing more.
    [Test]
    [NotInParallel]
    public async Task AnUnknownStampIsCountedAndNothingMore()
    {
        List<Measured> measured = [];
        using var listener = Listen(measured);
        var store = new ScryMemoryUsageStore();
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();

        for (var i = 0; i < 100; i++)
        {
            recorder.Record(new(Names($"made-up-{i}"), ScryQueryOutcome.Success, default));
        }

        using (Assert.Multiple())
        {
            await Assert.That(Requests(measured)).IsEquivalentTo(["(unknown) success: 100"]);
            await Assert.That(Failures(measured)).IsEmpty();
            await Assert.That(store.Read().Clients).Count().IsEqualTo(1);
            await Assert.That(store.Table.NameOf("made-up-1")).IsNull();
        }
    }

    // A live query runs as often as its data changes, and a pending command is audited twice.
    [Test]
    public async Task ALiveQuerysRunsAndAPendingCommandAreSeenAndNotCounted()
    {
        var store = new ScryMemoryUsageStore();
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        recorder.Record(new(Names(stamp), ScryQueryOutcome.Success, default) {Subscribed = true});
        recorder.Record(new(Names(stamp), ScryQueryOutcome.Success, default) {Subscribed = true});
        await Assert.That(store.Read().Clients.Single().Shapes.Single().Seen)
            .IsEqualTo(new(new(2027, 1, 4), new(2027, 1, 4), 0));

        // What a host audits of a command its bus carried: the send answered pending, and its outcome.
        await using var commands = await CommandHost.StartCarried("UsagePending", _ => _.CommandSyncWindow = TimeSpan.Zero);
        var sending = commands.Send("RenameShift", new {name = "Late", id = 1});
        while (commands.Worker.Carried.IsEmpty)
        {
            await Task.Delay(5);
        }

        commands.Finish();
        await sending;
        await Assert.That(commands.Audited.Select(_ => _.CommandStatus!.Value)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
        foreach (var entry in commands.Audited)
        {
            recorder.Record(entry with {Command = entry.Command! with {Stamp = stamp}});
        }

        var sent = store.Read().Clients.Single().Shapes.Single(_ => _.Kind == ScryUsageKind.Command);
        using (Assert.Multiple())
        {
            // By name, in an order of their own: a client writes its properties in any.
            await Assert.That(sent.Shape).IsEqualTo("""{"command":"RenameShift","properties":["id","name"]}""");
            await Assert.That(sent.Seen.Count).IsEqualTo(1);
        }
    }

    [Test]
    [Arguments(nameof(ScryClientUsageOptions.MaxShapes))]
    [Arguments(nameof(ScryClientUsageOptions.MaxConditions))]
    [Arguments(nameof(ScryClientUsageOptions.MaxEntryLength))]
    [Arguments(nameof(ScryClientUsageOptions.MaxClientLength))]
    public async Task ALimitThatIsReachedMarksTheClientIncomplete(string limit)
    {
        var store = new ScryMemoryUsageStore();
        await using var host = Host(
            store,
            usage =>
            {
                switch (limit)
                {
                    case nameof(ScryClientUsageOptions.MaxShapes):
                        usage.MaxShapes = 1;
                        break;
                    case nameof(ScryClientUsageOptions.MaxConditions):
                        usage.MaxConditions = 1;
                        break;
                    case nameof(ScryClientUsageOptions.MaxEntryLength):
                        usage.MaxEntryLength = 300;
                        break;
                    default:
                        usage.MaxClientLength = 400;
                        break;
                }
            });
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        void Record(QueryRequest request) =>
            recorder.Record(new(request, ScryQueryOutcome.Success, default));

        Record(Names(stamp));
        Record(Names(stamp));
        await Assert.That(store.Read().Clients.Single().Incomplete).IsFalse();

        Record(
            limit switch
            {
                nameof(ScryClientUsageOptions.MaxConditions) => Names(stamp, "Id"),
                nameof(ScryClientUsageOptions.MaxEntryLength) => Named(stamp, new('x', 300)),
                _ => Named(stamp, new('x', 200))
            });

        var client = store.Read().Clients.Single();
        using (Assert.Multiple())
        {
            await Assert.That(client.Incomplete).IsTrue();

            // What was there is still there, and still counted.
            await Assert.That(client.Shapes).Count().IsEqualTo(1);
            await Assert.That(client.Shapes.Single().Conditions).Count().IsEqualTo(1);
        }
    }

    // A condition too long to keep leaves its shape kept, and the client incomplete.
    [Test]
    public async Task AConditionTooLongToKeepIsLeftOutByItself()
    {
        var store = new ScryMemoryUsageStore();
        await using var host = Host(store, _ => _.MaxEntryLength = 300);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;
        Node predicate = new MemberNode(["Active"]);
        for (var i = 0; i < 20; i++)
        {
            predicate = new BinaryNode(BinaryOp.OrElse, predicate, new MemberNode(["Active"]));
        }

        recorder.Record(
            new(
                Names(stamp) with {Pipeline = [new WhereOp(predicate), .. Names(stamp).Pipeline]},
                ScryQueryOutcome.Success,
                default));

        var client = store.Read().Clients.Single();
        using (Assert.Multiple())
        {
            await Assert.That(client.Incomplete).IsTrue();
            await Assert.That(client.Shapes.Single().Conditions).Count().IsEqualTo(1);
        }
    }

    [Test]
    [NotInParallel]
    public async Task AStoreThatFailsFailsNoRequestAndLosesNothing()
    {
        List<Measured> measured = [];
        using var listener = Listen(measured);
        var store = new Buffered {Failing = true};
        await using var host = Host(store);
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var processor = services.GetRequiredService<ScryProcessor>();
        await using var data = TestContext.CreateSeeded();
        var recorder = services.GetRequiredService<UsageRecorder>();

        await recorder.Write(Cancel.None);
        var response = processor.Execute(Names(processor.SchemaStamp), data, services);
        await recorder.Write(Cancel.None);
        await Assert.That(response.Payload.GetArrayLength()).IsGreaterThan(0);
        await Assert.That(Failures(measured)).IsEquivalentTo(["describe", "describe"]);

        // Described, and then down for the write of what had gathered.
        store.Failing = false;
        store.FailingToMerge = true;
        await recorder.Write(Cancel.None);
        await Assert.That(Failures(measured)).IsEquivalentTo(["describe", "describe", "merge"]);

        store.FailingToMerge = false;
        processor.Execute(Names(processor.SchemaStamp), data, services);
        await recorder.Write(Cancel.None);
        await Assert.That(store.Inner.Read().Clients.Single().Shapes.Single().Seen.Count).IsEqualTo(2);
    }

    // What is audited is this library's own, but a recorder that threw would fail the request it was
    // told of, so nothing of it is taken on trust.
    [Test]
    [NotInParallel]
    public async Task WhatCannotBeRecordedFailsNoRequest()
    {
        List<Measured> measured = [];
        using var listener = Listen(measured);
        await using var host = Host(new ScryMemoryUsageStore());
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        recorder.Record(
            new(null, ScryQueryOutcome.Success, default)
            {
                Attachment = AttachmentRequest.Create("Gone", "Document", [], stamp)
            });

        await Assert.That(Failures(measured)).IsEquivalentTo(["record"]);
    }

    // Described as the host starts, before anything has been asked of it, and written once more as it
    // stops: what the last few minutes sent is otherwise lost at every deployment.
    [Test]
    public async Task TheStoreIsWrittenToAtStartAndAtStop()
    {
        var store = new Buffered();
        await using var host = Host(store);
        var writer = host.GetServices<IHostedService>().OfType<UsageWriter>().Single();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        await writer.StartAsync(Cancel.None);
        await store.Merged.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.That(store.Inner.Read().Clients.Single().Name).IsEqualTo("2027.1");

        host.GetRequiredService<UsageRecorder>().Record(new(Names(stamp), ScryQueryOutcome.Success, default));
        await Assert.That(store.Inner.Read().Clients.Single().Shapes).IsEmpty();

        await writer.StopAsync(Cancel.None);
        await Assert.That(store.Inner.Read().Clients.Single().Shapes).Count().IsEqualTo(1);
    }

    // A database that is paused while nothing is asked of it stays paused, however long the node runs.
    // What is too old is still forgotten each day.
    [Test]
    public async Task ANodeWithNothingToWriteLeavesTheStoreAlone()
    {
        var clock = new Clock();
        var store = new Buffered();
        await using var host = Host(store, _ => _.Clock = clock);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        await recorder.Write(Cancel.None);
        var atStart = store.Calls;
        await recorder.Write(Cancel.None);
        await recorder.Write(Cancel.None);
        var idle = store.Calls;

        recorder.Record(new(Names(stamp), ScryQueryOutcome.Success, default));
        await recorder.Write(Cancel.None);
        var asked = store.Calls;

        clock.Now += TimeSpan.FromDays(1);
        await recorder.Write(Cancel.None);
        await recorder.Write(Cancel.None);

        using (Assert.Multiple())
        {
            // Describing the model, and the day's forgetting.
            await Assert.That(atStart).IsEqualTo(2);
            await Assert.That(idle).IsEqualTo(atStart);
            await Assert.That(asked).IsEqualTo(idle + 1);
            await Assert.That(store.Calls).IsEqualTo(asked + 1);
        }
    }

    // What one write has taken and not yet stored is nowhere that a reader looks. So a reader that has
    // the node write first, as the endpoint does, waits for the write the node had begun by itself.
    [Test]
    public async Task AWriteWaitsForTheOneBeforeIt()
    {
        var store = new Buffered();
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;
        await recorder.Write(Cancel.None);

        recorder.Record(new(Names(stamp), ScryQueryOutcome.Success, default));
        store.Held = new();
        var first = recorder.Write(Cancel.None);
        var second = recorder.Write(Cancel.None);
        using (Assert.Multiple())
        {
            await Assert.That(second.IsCompleted).IsFalse();
            await Assert.That(store.Inner.Read().Clients.Single().Shapes).IsEmpty();
        }

        // One that is given up on while it waits is not a failure, and takes nothing with it.
        await recorder.Write(new(canceled: true));

        store.Held.SetResult();
        await second;
        await Assert.That(store.Inner.Read().Clients.Single().Shapes).Count().IsEqualTo(1);
        await first;
    }

    // A client of the release before reaches this node while that release is still being served, or a
    // client of the next one before this node is replaced. Each is known once the store has been asked.
    [Test]
    public async Task AStampAnotherServerDescribedIsKnown()
    {
        var store = new Buffered();
        await using var host = Host(store);
        var recorder = host.GetRequiredService<UsageRecorder>();
        await recorder.Write(Cancel.None);

        recorder.Record(new(Names("next"), ScryQueryOutcome.Success, default));
        store.Inner.AddClient(SharedProcessor.Instance.Describe() with {SchemaStamp = "next"}, "2027.2");
        await recorder.Write(Cancel.None);
        recorder.Record(new(Names("next"), ScryQueryOutcome.Success, default));
        await recorder.Write(Cancel.None);

        await Assert.That(store.Inner.Read().Clients.Single(_ => _.Name == "2027.2").Shapes.Single().Seen.Count).IsEqualTo(1);
    }

    [Test]
    public async Task WhatHasNotBeenSentForLongEnoughIsForgotten()
    {
        var clock = new Clock();
        var store = new ScryMemoryUsageStore();
        await using var host = Host(
            store,
            _ =>
            {
                _.Clock = clock;
                _.Retention = TimeSpan.FromDays(30);
            });
        var recorder = host.GetRequiredService<UsageRecorder>();
        var stamp = host.GetRequiredService<ScryProcessor>().SchemaStamp;

        void Record(QueryRequest request) =>
            recorder.Record(new(request, ScryQueryOutcome.Success, default));

        Record(Named(stamp, "Old"));
        Record(Names(stamp));
        clock.Now += TimeSpan.FromDays(20);
        Record(Names(stamp, "Id"));
        await recorder.Write(Cancel.None);
        await Assert.That(store.Read().Clients.Single().Shapes).Count().IsEqualTo(2);

        clock.Now += TimeSpan.FromDays(20);
        await recorder.Write(Cancel.None);

        var kept = store.Read().Clients.Single();
        using (Assert.Multiple())
        {
            await Assert.That(kept.Shapes.Single().Seen).IsEqualTo(new(new(2027, 1, 4), new(2027, 1, 24), 2));
            await Assert.That(kept.Shapes.Single().Conditions.Single().Condition).Contains("Id");
            // Forgotten for its age, which is not the same as left out.
            await Assert.That(kept.Incomplete).IsFalse();
        }
    }

    [Test]
    public async Task TheSameContentIsTheSameBytesWhateverOrderItCameIn()
    {
        using var directory = new TemporaryFolder();
        var processor = Processor();
        var requests = (await Corpus()).Select(_ => _.Request with {Stamp = processor.SchemaStamp}).ToList();

        async Task<byte[]> Written(IEnumerable<QueryRequest> sent, string name)
        {
            var store = new ScryMemoryUsageStore();
            store.AddClient(processor.Describe(), "2027.1");
            foreach (var request in sent)
            {
                store.Add(request);
            }

            var path = Path.Combine(directory.Path, name);
            store.Export(path);
            return await File.ReadAllBytesAsync(path);
        }

        var forwards = await Written(requests, "forwards.json");
        var backwards = await Written(requests.AsEnumerable().Reverse(), "backwards.json");
        await Assert.That(backwards.AsSpan().SequenceEqual(forwards)).IsTrue();

        // And what is read back is what was written, so loading a file and saving it changes nothing.
        var again = Path.Combine(directory.Path, "again.json");
        ScryClientUsage.Load(Path.Combine(directory.Path, "forwards.json")).Save(again);
        await Assert.That((await File.ReadAllBytesAsync(again)).AsSpan().SequenceEqual(forwards)).IsTrue();
    }

    // What a deployment kept has days and counts, and a file of it keeps them.
    [Test]
    public async Task DaysAndCountsAreSavedAndReadBack()
    {
        using var directory = new TemporaryFolder();
        var store = new ScryMemoryUsageStore();
        store.AddClient(SharedProcessor.Instance.Describe());
        var stamp = SharedProcessor.Instance.SchemaStamp;
        store.Add(Names(stamp), new(2027, 3, 1));
        store.Add(Names(stamp), new(2027, 1, 5));

        store.Read().Save(directory.File);

        var client = ScryClientUsage.Load(directory.File).Clients.Single();
        using (Assert.Multiple())
        {
            await Assert.That(client.Name).IsEqualTo(stamp);
            await Assert.That(client.Shapes.Single().Seen).IsEqualTo(new(new(2027, 1, 5), new(2027, 3, 1), 2));
            await Assert.That(client.Shapes.Single().Conditions.Single().Seen.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task AnExportTakesThePlaceOfItsOwnReleaseAlone()
    {
        using var directory = new TemporaryFolder();
        var today = SharedProcessor.Instance.Describe();

        void Run(string release, string stamp, string output)
        {
            var store = new ScryMemoryUsageStore();
            store.AddClient(today with {SchemaStamp = stamp}, release);
            store.Add(Named(stamp, output));
            store.Export(directory.File);
        }

        Run("2027.1", "one", "First");
        Run("2027.2", "two", "Second");

        // The same release again, its model changed and its tests asking for something else.
        Run("2027.2", "three", "Third");

        var clients = ScryClientUsage.Load(directory.File).Clients;
        using (Assert.Multiple())
        {
            await Assert.That(clients.Select(_ => $"{_.Release} {_.Stamp}")).IsEquivalentTo(["2027.1 one", "2027.2 three"], CollectionOrdering.Matching);
            await Assert.That(clients[0].Shapes.Single().Shape).Contains("First");
            await Assert.That(clients[1].Shapes.Single().Shape).Contains("Third");
        }

        // A file that would not change is not written, so nothing watching it is told it has.
        var before = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(directory.File, before);
        Run("2027.2", "three", "Third");
        await Assert.That(File.GetLastWriteTimeUtc(directory.File)).IsEqualTo(before);
    }

    // What the tests sent and what a deployment was sent, in a file each: one is replaced whenever the
    // tests change, and the other whenever somebody fetches it.
    [Test]
    public async Task SeveralFilesAreReadAsOne()
    {
        using var directory = new TemporaryFolder();
        var fromTests = directory.File;
        var fromProduction = Path.Combine(directory.Path, "production.json");
        var today = SharedProcessor.Instance.Describe();
        var processor = Processor();

        var tested = new ScryMemoryUsageStore();
        tested.AddClient(today with {SchemaStamp = "one"}, "2027.1");
        tested.Add(Named("one", "InBoth"));
        tested.Add(Named("one", "OnlyTested"));
        tested.Add(Names("one"));
        tested.Export(fromTests);

        // A release that changed nothing of the model has the stamp of the one before.
        tested = new();
        tested.AddClient(today with {SchemaStamp = "one"}, "2027.2");
        tested.Add(Named("one", "InBoth"));
        tested.Export(fromTests);

        var served = new ScryMemoryUsageStore();
        served.AddClient(today with {SchemaStamp = "zero"}, "2026.4");
        served.AddClient(today with {SchemaStamp = "one"}, "2027.1");
        served.Add(Named("zero", "LongAgo"), new(2026, 2, 1));
        served.Add(Named("one", "InBoth"), new(2026, 2, 1));
        served.Add(Named("one", "OnlyServed"), new(2027, 1, 4));
        served.Add(Names("one", "Id"), new(2027, 1, 4));
        served.Read().Save(fromProduction);

        // begin-snippet: clientUsageTwoFiles
        var usage = ScryClientUsage.Load(fromTests, fromProduction);

        var report = processor.CheckClients(usage, since: new(2026, 12, 1));
        // end-snippet

        string Said(ScryUsageShape shape)
        {
            var output = ((SelectOp) ScryJson.DeserializeRequest(shape.Shape).Pipeline[^1]).Projection.Members[0].Name;
            return $"{output} {shape.Seen.Last?.ToString("O") ?? "no day"}, {shape.Conditions.Count}";
        }

        using (Assert.Multiple())
        {
            await Assert.That(usage.Clients.Select(_ => $"{_.Name}: {string.Join("; ", _.Shapes.Select(Said).Order(StringComparer.Ordinal))}"))
                .IsEquivalentTo(
                    [
                        "2026.4: LongAgo 2026-02-01, 0",
                        // Without a day where a test sends it, so no window leaves it out.
                        "2027.1: InBoth no day, 0; Name no day, 2; OnlyServed 2027-01-04, 0; OnlyTested no day, 0",
                        "2027.2: InBoth no day, 0"
                    ],
                    CollectionOrdering.Matching);
            await Assert.That(report.Clients).IsEquivalentTo(["2027.1", "2027.2"]);
        }
    }

    // A run that recorded nothing, as one of a single test may, leaves the file with what it had.
    [Test]
    public async Task AnExportOfNothingWritesNothing()
    {
        using var directory = new TemporaryFolder();
        var store = new ScryMemoryUsageStore();
        store.AddClient(SharedProcessor.Instance.Describe(), "2027.1");

        store.Export(directory.File);

        await Assert.That(File.Exists(directory.File)).IsFalse();
    }

    [Test]
    [Arguments("not json")]
    [Arguments("{}")]
    [Arguments("""{"version":2,"clients":[]}""")]
    [Arguments("""{"version":1,"clients":[{"stamp":"one"}]}""")]
    public async Task AFileThatIsNotOneSaysSo(string content)
    {
        using var directory = new TemporaryFolder();
        await File.WriteAllTextAsync(directory.File, content);

        var exception = Assert.ThrowsExactly<InvalidDataException>(() => ScryClientUsage.Load(directory.File));

        await Assert.That(exception.Message).Contains(directory.File);
    }

    [Test]
    public async Task ASettingThatKeepsNothingIsRefused()
    {
        var options = new ScryOptions(typeof(TestContext));

        using (Assert.Multiple())
        {
            Assert.Throws<ArgumentException>(() => options.UseClientUsage(_ => _.MaxShapes = 0));
            Assert.Throws<ArgumentException>(() => options.UseClientUsage(_ => _.Retention = TimeSpan.Zero));
            Assert.Throws<ArgumentException>(() => options.UseClientUsage(_ => _.WriteInterval = TimeSpan.Zero));
            await Assert.That(options.ClientUsage).IsNull();
        }
    }

    static QueryRequest Names(string? stamp, string where = "Active") =>
        QueryRequest.Create(
            "Employee",
            [
                new WhereOp(new BinaryNode(BinaryOp.NotEqual, new MemberNode([where]), new ConstNode(null, ClrTypeTag.Null))),
                new OrderByOp(new MemberNode(["Name"]), Descending: false),
                new SelectOp(new([new("Name", new NodeValue(new MemberNode(["Name"])))]))
            ],
            stamp);

    // A shape of its own, told from the others by what it calls its one result.
    static QueryRequest Named(string stamp, string output) =>
        QueryRequest.Create(
            "Employee",
            [new SelectOp(new([new(output, new NodeValue(new MemberNode(["Name"])))]))],
            stamp);

    static async Task<IEnumerable<WireShapeTests.Entry>> Corpus() =>
        (await WireShapeTests.Groups()).SelectMany(_ => _.Entries);

    static ScryProcessor Processor() =>
        ScryProcessor.Create<TestContext>(_ => _.AddPocoSource<Holiday>(_ => Holiday.Seed()));

    static ServiceCollection Collection(Action<ScryOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddScry<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            configure(options);
        });
        return services;
    }

    static ServiceProvider Host(IScryUsageStore store, Action<ScryClientUsageOptions>? configure = null) =>
        Collection(options =>
            options.UseClientUsage(
                store,
                usage =>
                {
                    usage.Release = "2027.1";
                    usage.Clock = new Clock();
                    configure?.Invoke(usage);
                })).BuildServiceProvider();

    sealed record Measured(string Instrument, IReadOnlyDictionary<string, object?> Tags);

    static IEnumerable<string> Failures(List<Measured> measured) =>
        measured
            .Where(_ => _.Instrument == "scry.server.usage.failures")
            .Select(_ => (string) _.Tags["scry.operation"]!);

    static List<string> Requests(List<Measured> measured) =>
    [
        .. measured
            .Where(_ => _.Instrument == "scry.server.usage.requests")
            .GroupBy(_ => $"{_.Tags["scry.client"]} {_.Tags["scry.outcome"]}{(_.Tags.ContainsKey("scry.subscription") ? ", live" : "")}")
            .OrderBy(_ => _.Key, StringComparer.Ordinal)
            .Select(_ => $"{_.Key}: {_.Count()}")
    ];

    static MeterListener Listen(List<Measured> measured)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Name.StartsWith("scry.server.usage.", StringComparison.Ordinal))
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            measured.Add(new(instrument.Name, tags.ToArray().ToDictionary()));
        });
        listener.Start();
        return listener;
    }

    record Row(string Region, decimal Amount);

    sealed class Clock :
        TimeProvider
    {
        public DateTimeOffset Now { get; set; } = firstDay;

        public override DateTimeOffset GetUtcNow() =>
            Now;
    }

    // Any store but the one in this process's memory: written to now and then, and able to be down.
    sealed class Buffered :
        IScryUsageStore
    {
        public ScryMemoryUsageStore Inner { get; } = new();

        public bool Failing { get; set; }

        public bool FailingToMerge { get; set; }

        /// <summary>What a merge waits for, where a test has one take its time.</summary>
        public TaskCompletionSource? Held { get; set; }

        public TaskCompletionSource Merged { get; } = new();

        public int Calls { get; private set; }

        public Task<IReadOnlyDictionary<string, string?>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel)
        {
            Calls++;
            if (Failing)
            {
                throw new IOException("Down.");
            }

            return Inner.SaveDescription(description, release, cancel);
        }

        public async Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel)
        {
            Calls++;
            if (Failing || FailingToMerge)
            {
                throw new IOException("Down.");
            }

            if (Held is { } held)
            {
                await held.Task;
            }

            await Inner.Merge(entries, limits, cancel);
            Merged.TrySetResult();
        }

        public Task<ScryClientUsage> Read(Cancel cancel) =>
            Inner.Read(cancel);
    }
}

/// <summary>A folder of a test's own, gone when the test is, and a path in it for the one file most want.</summary>
sealed class TemporaryFolder :
    IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("scry-usage-").FullName;

    public string File => System.IO.Path.Combine(Path, "clients.json");

    public void Dispose() =>
        Directory.Delete(Path, recursive: true);
}
