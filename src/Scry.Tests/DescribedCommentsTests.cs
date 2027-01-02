/// <summary>
/// The model's comments in the description a server gives: only where the host asks, the same text the
/// source generator writes into a client, and never anything that changes what the description is
/// compared by.
/// </summary>
public class DescribedCommentsTests
{
    static string Model => typeof(TestContext).Assembly.Location;

    static ScryProcessor Commented { get; } = ScryProcessor.Create<TestContext>(
        options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.DescribeComments = true;
        });

    // The test model has a documentation file beside it, so its comments are left out because the option
    // is, and for no other reason.
    [Test]
    public async Task TheyAreLeftOutUnlessTheHostAsks()
    {
        using (Assert.Multiple())
        {
            await Assert.That(new ScryOptions(typeof(TestContext)).DescribeComments).IsFalse();
            await Assert.That(File.Exists(Path.ChangeExtension(Model, ".xml"))).IsTrue();
            await Assert.That(ScryJson.Serialize(SharedProcessor.Instance.Describe())).DoesNotContain("\"summar");
            await Assert.That(ScryJson.Serialize(Commented.Describe())).Contains("\"summary\":");
        }
    }

    // Both descriptions are of one surface, and everything that compares two by their stamp may go on
    // doing so.
    [Test]
    public async Task TheyMoveNothingElse()
    {
        var with = Commented.Describe();
        var without = SharedProcessor.Instance.Describe();

        using (Assert.Multiple())
        {
            await Assert.That(with.SchemaStamp).IsEqualTo(without.SchemaStamp);
            await Assert.That(with.Version).IsEqualTo(without.Version);
            await Assert.That(ScryJson.Serialize(Less(with))).IsEqualTo(ScryJson.Serialize(without));
        }
    }

    // One description is kept for each stamp, which a comment never moves, so the one kept says nothing
    // that a comment could change.
    [Test]
    public async Task TheRecordOfWhatClientsSendKeepsNone()
    {
        var options = new ScryOptions(typeof(TestContext))
        {
            DescribeComments = true
        };
        options.AddPocoSource<Holiday>(_ => Holiday.Seed());
        var schema = Schema.Build(options);
        var store = new ScryMemoryUsageStore();

        _ = new UsageRecorder(new(schema, options), schema, new(), store);
        store.Add(new QueryRequest(WireFormat.Version, "Employee", []) {Stamp = schema.Stamp});

        await Assert.That(ScryJson.Serialize(store.Read().Clients.Single().Description))
            .IsEqualTo(ScryJson.Serialize(schema.Describe(options)));
    }

    // A release's description may have been saved with comments, by a host that describes them or before
    // one was reworded, and a reworded comment is not a changed model.
    [Test]
    public async Task ACommentIsNothingToACheckOfAnOlderClient()
    {
        var saved = Commented.Describe();

        var report = SharedProcessor.Instance.CheckClients(new([new(saved, [])]));

        using (Assert.Multiple())
        {
            await Assert.That(report.Breaks).IsEmpty();
            await Assert.That(report.Risks).IsEmpty();
        }
    }

    // What is recorded as sent is what was sent: the document with comments to what asks for it, and
    // the one without to a transport that serves none.
    [Test]
    public async Task TheDisclosureRecordHasTheDocumentThatWasSent()
    {
        var (processor, store) = Disclosures.Audited(_ => _.DescribeComments = true);

        var served = processor.Describe(EmptyServiceProvider.Instance);
        var plain = processor.Describe(EmptyServiceProvider.Instance, caller: null, comments: false);
        processor.Describe(EmptyServiceProvider.Instance);

        var recorded = new List<string>();
        foreach (var batch in await Disclosures.Events(store))
        {
            var answer = (await store.Reconstruct(batch.Event.Id))!;
            recorded.Add(Encoding.UTF8.GetString(answer.Units.Single().Content.Bytes.Span));
        }

        using (Assert.Multiple())
        {
            await Assert.That(ScryJson.Serialize(served)).IsNotEqualTo(ScryJson.Serialize(plain));
            await Assert.That(recorded).IsEquivalentTo([ScryJson.Serialize(served), ScryJson.Serialize(plain), ScryJson.Serialize(served)]);
            await Assert.That(store.ContentCount).IsEqualTo(2);
        }
    }

    [Test]
    public async Task TheBuildTimeDescriptionHasTheSameComments()
    {
        var served = Commented.Describe();

        var built = ModelDescriber.Describe(MetadataModelReader.Read(Model), served.MaxPageSize, served.QueryUrlLimit, comments: true);

        await Assert.That(ScryJson.Serialize(built)).IsEqualTo(ScryJson.Serialize(served));
    }

    [Test]
    public async Task TheCommandDescribesThemWhereAsked()
    {
        var directory = Directory.CreateTempSubdirectory("scry-describe-").FullName;
        try
        {
            var path = Path.Combine(directory, "scry.description.json");

            var code = DescribeCommand.Run(["--comments", "--model", Model, "--output", path], TextWriter.Null, TextWriter.Null);

            using (Assert.Multiple())
            {
                await Assert.That(code).IsEqualTo(0);
                await Assert.That(await File.ReadAllTextAsync(path)).IsEqualTo(ScryJson.Serialize(Commented.Describe()));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A model with a comment in every place one can be, and in every place a client cannot see: the
    // generator's reading of the file and the server's, which find what is declared by different means.
    [Test]
    public async Task TheGeneratorAndTheServerReadTheSameComments()
    {
        var documentation = new MemoryStream();
        var (assembly, image) = CompiledModel.Compile(
            $$"""
              {{CommentedSource.Text}}

              public sealed class Context : DbContext;

              public sealed class SeeWithdrawnPolicy : ICapabilityPolicy<Commented.SeeWithdrawn>
              {
                  public string? Refuse(ScryPolicyContext context) => null;
              }
              """,
            documentation);
        var options = new ScryOptions(assembly.GetType("Context")!);
        options.CapabilityPolicies[assembly.GetType("Commented.SeeWithdrawn")!] = assembly.GetType("SeeWithdrawnPolicy")!;
        var schema = Schema.Build(options);

        var path = Path.Combine(Path.GetTempPath(), $"{assembly.GetName().Name}.dll");
        var comments = Path.ChangeExtension(path, ".xml");
        await File.WriteAllBytesAsync(path, image);
        await File.WriteAllBytesAsync(comments, documentation.ToArray());
        try
        {
            var served = Schema.WithComments(schema.Describe(options), schema.ReadComments(comments, assembly)!);
            var built = ModelDescriber.Describe(MetadataModelReader.Read(path), served.MaxPageSize, served.QueryUrlLimit, comments: true);

            await Assert.That(ScryJson.Serialize(built)).IsEqualTo(ScryJson.Serialize(served));
            await Verify(Said(served));
        }
        finally
        {
            File.Delete(path);
            File.Delete(comments);
        }
    }

    // Loaded from bytes, so there is no folder to look in, and no file by its name beside the program.
    [Test]
    public async Task AModelWithNoFileIsDescribedWithout()
    {
        var (assembly, _) = CompiledModel.Compile(
            """
            /// <summary>Never read.</summary>
            [Queryable]
            public class Item
            {
                public int Id { get; set; }
            }

            public sealed class Context : DbContext;
            """);
        var options = new ScryOptions(assembly.GetType("Context")!)
        {
            DescribeComments = true
        };
        var processor = new ScryProcessor(Schema.Build(options), options);

        await Assert.That(ScryJson.Serialize(processor.Describe())).IsEqualTo(ScryJson.Serialize(processor.DescribeSurface()));
    }

    static ScryIntrospection Less(ScryIntrospection description) =>
        description with
        {
            Types = [.. description.Types.Select(type => type with {Summary = null, Members = Less(type.Members)})],
            Enums = [.. description.Enums.Select(enumeration => enumeration with {Summary = null, Summaries = null})],
            Commands =
            [
                .. description.Commands.Select(command => command with
                {
                    Summary = null,
                    Properties = Less(command.Properties),
                    Result = command.Result is null ? null : command.Result with {Summary = null, Properties = Less(command.Result.Properties)}
                })
            ],
            Capabilities = description.Capabilities?.Select(capability => capability with {Summary = null}).ToList()
        };

    static List<ScryMemberInfo> Less(IReadOnlyList<ScryMemberInfo> members) =>
        [.. members.Select(member => member with {Summary = null})];

    // Each thing described, and what is said of it.
    static SortedDictionary<string, string?> Said(ScryIntrospection description)
    {
        var said = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var type in description.Types)
        {
            Add(type.Model, type.Summary, type.Members);
        }

        foreach (var enumeration in description.Enums)
        {
            said.Add(enumeration.Name, enumeration.Summary);
            foreach (var (value, summary) in enumeration.Values.Zip(enumeration.Summaries!))
            {
                said.Add($"{enumeration.Name}.{value}", summary);
            }
        }

        foreach (var command in description.Commands)
        {
            Add(command.Name, command.Summary, command.Properties);
            if (command.Result is { } result)
            {
                Add(result.Name, result.Summary, result.Properties);
            }
        }

        foreach (var capability in description.Capabilities ?? [])
        {
            said.Add(capability.Name, capability.Summary);
        }

        return said;

        void Add(string name, string? summary, IReadOnlyList<ScryMemberInfo> members)
        {
            said.Add(name, summary);
            foreach (var member in members)
            {
                said.Add($"{name}.{member.Name}", member.Summary);
            }
        }
    }
}
