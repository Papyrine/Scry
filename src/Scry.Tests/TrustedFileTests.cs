/// <summary>
/// The file a trusted list is kept in. It grants access, so one that is not such a list, or that would
/// refuse a client its own queries, stops a server from starting; and it is committed and reviewed, so
/// it changes where a query did and nowhere else.
/// </summary>
public class TrustedFileTests
{
    static ScryClient client = new((_, _) => throw new("Nothing is sent."));

    static IQueryable<Order> Orders => client.Source<Order>("Order");

    [Test]
    public async Task TheFileHoldsTheQueriesAndNothingElse()
    {
        using var directory = new TemporaryFolder();
        var store = Store("2027.1", Orders.Where(_ => _.Amount > 100 && _.Region == "North").Take(20), Orders.OrderBy(_ => _.Id));

        var changes = store.ExportTrusted(directory.File);

        await Verify(new
        {
            changes,
            file = await File.ReadAllTextAsync(directory.File)
        });
    }

    // What a test expects: nothing, so that it fails once where a query changed and passes again with
    // the file it left.
    [Test]
    public async Task WritingTheSameListAgainChangesNothing()
    {
        using var directory = new TemporaryFolder();
        Store("2027.1", Orders.Take(20), Orders.Where(_ => _.Amount > 100)).ExportTrusted(directory.File);
        var file = await File.ReadAllBytesAsync(directory.File);

        // Asked in another order, on another day, and more than once.
        var changes = Store("2027.1", Orders.Where(_ => _.Amount > 7), Orders.Take(5), Orders.Take(9)).ExportTrusted(directory.File);

        using (Assert.Multiple())
        {
            await Assert.That(changes).IsEmpty();
            await Assert.That(await File.ReadAllBytesAsync(directory.File)).IsEquivalentTo(file, CollectionOrdering.Matching);
        }
    }

    // A release that is recorded takes the place of what was there of it, and the rest stay: a client
    // that has shipped asks what it was built to ask, and its code is no longer here to be run.
    [Test]
    public async Task AReleaseTakesThePlaceOfItselfAlone()
    {
        using var directory = new TemporaryFolder();
        Store("2026.4", Orders.Take(20)).ExportTrusted(directory.File);
        Store("2027.1", Orders.Where(_ => _.Amount > 100), Orders.Skip(5)).ExportTrusted(directory.File);

        var changes = Store("2027.1", Orders.Where(_ => _.Region == "North"), Orders.Reverse()).ExportTrusted(directory.File);

        var releases = TrustedFile.Load(directory.File);
        await Assert.That(releases.Select(_ => $"{_.Release}: {_.Queries.Count}")).IsEquivalentTo(["2026.4: 1", "2027.1: 2"], CollectionOrdering.Matching);
        await Verify(changes)
            .Snapshot(
                """
                release '2027.1'
                  - {"version":1,"root":"Order","pipeline":[]} where {"at":[0],"where":{"$type":"binary","op":"GreaterThan","left":{"$type":"member","path":"Amount"},"right":{"$type":"const","tag":"Decimal"}}}
                  - {"version":1,"root":"Order","pipeline":[{"$type":"skip","count":0}]}
                  + {"version":1,"root":"Order","pipeline":[]} where {"at":[0],"where":{"$type":"binary","op":"Equal","left":{"$type":"member","path":"Region"},"right":{"$type":"const","tag":"String"}}}
                  + {"version":1,"root":"Order","pipeline":[{"$type":"reverse"}]}

                """);
    }

    // Several models in one process have a stamp each, and one client asks of them all.
    [Test]
    public async Task TheStampsOfOneReleaseAreOneClient()
    {
        using var directory = new TemporaryFolder();
        var store = new ScryMemoryUsageStore();
        foreach (var (stamp, query) in new[] {("first", Orders.Take(20)), ("second", Orders.Skip(5)), ("second", Orders.Take(3))})
        {
            store.AddClient(SharedProcessor.Instance.Describe() with {SchemaStamp = stamp}, "2027.1");
            store.Add(query.ToScryRequest() with {Stamp = stamp});
        }

        store.ExportTrusted(directory.File);

        var release = TrustedFile.Load(directory.File).Single();
        await Assert.That(release.Queries).Count().IsEqualTo(2);
    }

    // A command and an attachment are recorded with the queries, and each has a check of its own.
    [Test]
    public async Task OnlyQueriesAreListed()
    {
        using var directory = new TemporaryFolder();
        var store = Store("2027.1", Orders.Take(20));
        store.Add(CommandRequest.Create("RenameShift", Guid.NewGuid(), JsonSerializer.SerializeToElement(new {id = 1}), SharedProcessor.Instance.SchemaStamp));

        store.ExportTrusted(directory.File);

        await Assert.That(await File.ReadAllTextAsync(directory.File)).DoesNotContain("RenameShift");
    }

    [Test]
    public async Task AStoreThatHoldsNoQueryIsNotExported()
    {
        using var directory = new TemporaryFolder();
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => Store("2027.1").ExportTrusted(directory.File));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("holds no query");
            await Assert.That(File.Exists(directory.File)).IsFalse();
        }
    }

    // What a limit left out would be refused to the client that sent it.
    [Test]
    public async Task AnIncompleteStoreIsNotExported()
    {
        using var directory = new TemporaryFolder();
        var store = Store("2027.1");
        foreach (var query in new[] {Orders.Take(20), Orders.Skip(5)})
        {
            store.Table.Add(
                SharedProcessor.Instance.SchemaStamp,
                UsageForm.Of(query.ToScryRequest()),
                default,
                new(1, int.MaxValue, int.MaxValue, null),
                int.MaxValue);
        }

        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => store.ExportTrusted(directory.File));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("'2027.1' sent more than this store was let keep");
            await Assert.That(File.Exists(directory.File)).IsFalse();
        }
    }

    // What another store holds is what its servers were sent, by whoever was asking. Read out of it and
    // into this one it has lost every mark of that, so what is remembered is that it was carried in.
    [Test]
    public async Task WhatAnotherStoreRecordedIsNotTrusted()
    {
        using var directory = new TemporaryFolder();
        var recorded = Store("2027.1", Orders.Take(20)).Read().Clients.Single();
        var store = Store("2027.1", Orders.Skip(5));
        store.ExportTrusted(directory.File);
        var file = await File.ReadAllBytesAsync(directory.File);

        // Nothing but the forgetting, which is all that a server recording into this asks for here.
        var limits = new ScryUsageLimits(100, 100, 100_000, KeepFrom: new(2027, 1, 4));
        await store.Merge([], limits, Cancel.None);
        await Assert.That(store.ExportTrusted(directory.File)).IsEmpty();

        await store.Merge([new(recorded.Stamp, recorded.Shapes)], limits, Cancel.None);
        var exception = Assert.ThrowsExactly<InvalidOperationException>(() => store.ExportTrusted(directory.File));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).Contains("was given what another one holds");
            await Assert.That(await File.ReadAllBytesAsync(directory.File)).IsEquivalentTo(file, CollectionOrdering.Matching);
        }
    }

    // The two files are told apart each way: what anybody sent is never let in by being written here,
    // and a list is not turned into a record of use by being written over.
    [Test]
    public async Task NeitherFileIsTakenForTheOther()
    {
        using var directory = new TemporaryFolder();
        var store = Store("2027.1", Orders.Take(20));
        var usage = Path.Combine(directory.Path, "usage.json");
        store.Export(usage);
        store.ExportTrusted(directory.File);
        var (usageBytes, trustedBytes) = (await File.ReadAllBytesAsync(usage), await File.ReadAllBytesAsync(directory.File));

        var overUsage = Assert.ThrowsExactly<InvalidDataException>(() => store.ExportTrusted(usage));
        var exported = Assert.ThrowsExactly<InvalidDataException>(() => store.Export(directory.File));
        var saved = Assert.ThrowsExactly<InvalidDataException>(() => store.Read().Save(directory.File));
        var read = Assert.ThrowsExactly<InvalidDataException>(() => ScryClientUsage.Load(directory.File));
        var readFirst = Assert.ThrowsExactly<InvalidDataException>(() => ScryClientUsage.Load(directory.File, usage));
        var readBeside = Assert.ThrowsExactly<InvalidDataException>(() => ScryClientUsage.Load(usage, usage, directory.File));

        using (Assert.Multiple())
        {
            await Assert.That(overUsage.Message).Contains("is not a list of trusted queries");
            await Assert.That(exported.Message).Contains("is a list of trusted queries");
            await Assert.That(saved.Message).Contains("is a list of trusted queries");
            await Assert.That(read.Message).Contains("is a list of trusted queries");
            await Assert.That(readFirst.Message).IsEqualTo(read.Message);
            await Assert.That(readBeside.Message).IsEqualTo(read.Message);
            await Assert.That(await File.ReadAllBytesAsync(usage)).IsEquivalentTo(usageBytes, CollectionOrdering.Matching);
            await Assert.That(await File.ReadAllBytesAsync(directory.File)).IsEquivalentTo(trustedBytes, CollectionOrdering.Matching);
        }
    }

    // Each of these would trust what nobody reviewed, or refuse a client what it was built to ask.
    [Test]
    public async Task WhatAServerDoesNotStartWith()
    {
        string[] files =
        [
            "a client usage export",
            "a production export renamed into place",
            "an incomplete client",
            "a list with no query",
            "an empty file",
            "a later version",
            "a query that cannot be read",
            "a missing file",
            "no list"
        ];
        List<string> refusals = [];
        foreach (var file in files)
        {
            refusals.Add($"{file}: {await StartingWith(file)}");
        }

        await Verify(string.Join("\n\n", refusals));
    }

    static async Task<string> StartingWith(string file)
    {
        using var directory = new TemporaryFolder();
        var path = directory.File;
        var store = Store("2027.1", Orders.Where(_ => _.Amount > 100));
        switch (file)
        {
            case "a client usage export":
                store.Export(path);
                break;

            // With its days and counts, and as complete as one is.
            case "a production export renamed into place":
                var written = Path.Combine(directory.Path, "production.json");
                store.Read().Save(written);
                File.Move(written, path);
                break;

            case "an incomplete client":
                store.ExportTrusted(path);
                await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("\"release\":", "\"incomplete\": true, \"release\":"));
                break;

            case "a list with no query":
                TrustedFile.Save(path, [new("2027.1", [])]);
                break;

            case "an empty file":
                await File.WriteAllTextAsync(path, "");
                break;

            case "a later version":
                store.ExportTrusted(path);
                await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("\"version\": 1,\n  \"trusted\"", "\"version\": 2,\n  \"trusted\""));
                break;

            case "a query that cannot be read":
                store.ExportTrusted(path);
                await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("\"member\"", "\"unheardOf\""));
                break;
        }

        // As it starts, and never at the first query.
        var exception = Assert.Throws<Exception>(
            () => ScryProcessor.Create<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.UseTrustedQueries(
                        trusted =>
                        {
                            if (file != "no list")
                            {
                                trusted.Load(path);
                            }
                        });
                }));

        return $"{exception.GetType().Name}: {exception.Message}"
            .Replace(directory.Path, "{folder}")
            .Replace('\\', '/');
    }

    static ScryMemoryUsageStore Store(string release, params IQueryable<Order>[] queries)
    {
        var store = new ScryMemoryUsageStore();
        store.AddClient(SharedProcessor.Instance.Describe(), release);
        foreach (var query in queries)
        {
            store.Add(query.ToScryRequest() with {Stamp = SharedProcessor.Instance.SchemaStamp});
        }

        return store;
    }
}
