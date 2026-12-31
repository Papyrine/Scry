/// <summary>
/// What an <see cref="IScryCommandStore"/> does, said once and run against each store: the in-memory
/// one, which is the plainest statement of it, and the SQL Server and PostgreSQL ones, which have to
/// agree.
/// </summary>
public abstract class CommandStoreContract
{
    static DateTimeOffset start = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);

    protected abstract Task<IScryCommandStore> Store();

    [Test]
    public async Task AnIdIsAcceptedOnce()
    {
        var store = await Store();
        var id = Guid.NewGuid();

        var first = await store.Accept(Command(id, "ann", detail: "first"), Cancel.None);
        var second = await store.Accept(Command(id, "bob", detail: "second"), Cancel.None);
        var kept = await store.Find(id, "ann", Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(first).IsTrue();
            await Assert.That(second).IsFalse();
            await Assert.That(Encoding.UTF8.GetString(kept!.Detail.Span)).IsEqualTo("first");
            await Assert.That(kept.State).IsEqualTo(ScryStoredCommandState.Accepted);
            await Assert.That(kept.Accepted).IsEqualTo(start);
            await Assert.That(await store.Find(id, "bob", Cancel.None)).IsNull();
            await Assert.That(await store.Find(id, "Ann", Cancel.None)).IsNull();
        }
    }

    [Test]
    public async Task ACommandIsToldPendingOrFinishedFirst()
    {
        var store = await Store();
        var marked = Guid.NewGuid();
        var finished = Guid.NewGuid();
        await store.Accept(Command(marked, "ann"), Cancel.None);
        await store.Accept(Command(finished, "ann"), Cancel.None);

        var pending = await store.MarkPending(marked, Cancel.None);
        var after = await store.Finish(marked, "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        var early = await store.Finish(finished, "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        var late = await store.MarkPending(finished, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(pending).IsTrue();
            await Assert.That(after!.Pending).IsTrue();
            await Assert.That(after.State).IsEqualTo(ScryStoredCommandState.Finished);
            await Assert.That(after.Finished).IsEqualTo(start.AddMinutes(1));
            await Assert.That(Encoding.UTF8.GetString(after.Outcome!.Value.Span)).IsEqualTo("done");
            await Assert.That(early!.Pending).IsFalse();
            await Assert.That(late).IsFalse();
            await Assert.That(await store.MarkPending(Guid.NewGuid(), Cancel.None)).IsFalse();
        }
    }

    [Test]
    public async Task ACommandFinishesOnce()
    {
        var store = await Store();
        var id = Guid.NewGuid();
        await store.Accept(Command(id, "ann"), Cancel.None);

        var finishes = await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(_ => Task.Run(() => store.Finish(id, Encoding.UTF8.GetBytes($"outcome {_}"), start.AddMinutes(_), Cancel.None).AsTask())));
        var won = finishes.Where(_ => _ is not null).ToList();
        var kept = await store.Find(id, "ann", Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(won).Count().IsEqualTo(1);
            await Assert.That(kept!.Outcome!.Value.ToArray()).IsEquivalentTo(won[0]!.Outcome!.Value.ToArray());
            await Assert.That(kept.Version).IsEqualTo(won[0]!.Version);
            await Assert.That(await store.Finish(Guid.NewGuid(), "x"u8.ToArray(), start, Cancel.None)).IsNull();
        }
    }

    // The call that finished a command, made again because its answer never arrived, is answered as
    // it was the first time; anyone else's is not.
    [Test]
    public async Task TheFinishThatWonIsAnsweredAgain()
    {
        var store = await Store();
        var id = Guid.NewGuid();
        await store.Accept(Command(id, "ann"), Cancel.None);

        var first = await store.Finish(id, "mine"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        var again = await store.Finish(id, "mine"u8.ToArray(), start.AddMinutes(5), Cancel.None);
        var other = await store.Finish(id, "theirs"u8.ToArray(), start.AddMinutes(5), Cancel.None);
        var kept = await store.Find(id, "ann", Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(first).IsNotNull();
            await Assert.That(again).IsNotNull();
            await Assert.That(again!.Finished).IsEqualTo(start.AddMinutes(1));
            await Assert.That(other).IsNull();
            await Assert.That(kept!.Outcome!.Value.ToArray()).IsEquivalentTo("mine"u8.ToArray());
            await Assert.That(kept.Finished).IsEqualTo(start.AddMinutes(1));
        }
    }

    [Test]
    public async Task WhatACallerIsOwedIsListedOldestFirst()
    {
        var store = await Store();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        for (var index = 0; index < ids.Count; index++)
        {
            await store.Accept(Command(ids[index], "ann", start.AddSeconds(ids.Count - index)), Cancel.None);
        }

        await store.Accept(Command(Guid.NewGuid(), "bob"), Cancel.None);
        await store.Finish(ids[0], "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        await store.Finish(ids[1], "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);

        // Only a finished command is acknowledged, and only by its caller.
        var theirs = await store.Acknowledge("bob", [ids[0]], start.AddMinutes(2), Cancel.None);
        var unfinished = await store.Acknowledge("ann", [ids[3]], start.AddMinutes(2), Cancel.None);
        var marked = await store.Acknowledge("ann", [ids[0], Guid.NewGuid()], start.AddMinutes(2), Cancel.None);
        var again = await store.Acknowledge("ann", [ids[0]], start.AddMinutes(3), Cancel.None);
        var waiting = await store.Waiting("ann", 10, Cancel.None);
        var two = await store.Waiting("ann", 2, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(theirs).IsEqualTo(0);
            await Assert.That(unfinished).IsEqualTo(0);
            await Assert.That(marked).IsEqualTo(1);
            await Assert.That(again).IsEqualTo(0);
            await Assert.That(waiting.Select(_ => _.Id)).IsEquivalentTo([ids[3], ids[2], ids[1]], CollectionOrdering.Matching);
            await Assert.That(two.Select(_ => _.Id)).IsEquivalentTo([ids[3], ids[2]], CollectionOrdering.Matching);
            await Assert.That((await store.Find(ids[0], "ann", Cancel.None))!.Acknowledged).IsEqualTo(start.AddMinutes(2));
        }
    }

    [Test]
    public async Task ChangesAreReadInTheOrderTheyWereMade()
    {
        var store = await Store();
        var from = (await store.ChangesSince(null, 10, Cancel.None)).Version;
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await store.Accept(Command(first, "ann"), Cancel.None);
        await store.Accept(Command(second, "bob"), Cancel.None);
        await store.Finish(second, "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        await store.MarkPending(first, Cancel.None);

        // Each entry once, as it now stands, in the order of its last change.
        var all = await store.ChangesSince(from, 10, Cancel.None);
        var page = await store.ChangesSince(from, 1, Cancel.None);
        var next = await store.ChangesSince(page.Version, 1, Cancel.None);
        var none = await store.ChangesSince(all.Version, 10, Cancel.None);
        await store.Acknowledge("bob", [second], start.AddMinutes(2), Cancel.None);
        var later = await store.ChangesSince(none.Version, 10, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(all.Changes.Select(_ => (_.Id, _.Caller, _.State)))
                .IsEquivalentTo([(second, "bob", ScryStoredCommandState.Finished), (first, "ann", ScryStoredCommandState.Pending)], CollectionOrdering.Matching);
            await Assert.That(all.Changes[0].Version).IsLessThan(all.Changes[1].Version);
            await Assert.That(page.Changes.Single().Id).IsEqualTo(second);
            await Assert.That(next.Changes.Single().Id).IsEqualTo(first);
            await Assert.That(none.Changes).IsEmpty();
            await Assert.That(none.Version).IsGreaterThanOrEqualTo(all.Version);
            await Assert.That(later.Changes.Single().State).IsEqualTo(ScryStoredCommandState.Acknowledged);
        }
    }

    // An acknowledgement changes several entries in one call, which a store may give one version.
    // Read a page of one at a time, each is read once all the same.
    [Test]
    public async Task EveryEntryOneCallChangesIsRead()
    {
        var store = await Store();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            await store.Accept(Command(id, "ann"), Cancel.None);
            await store.Finish(id, "done"u8.ToArray(), start.AddMinutes(1), Cancel.None);
        }

        var cursor = (await store.ChangesSince(null, 10, Cancel.None)).Version;
        await store.Acknowledge("ann", ids, start.AddMinutes(2), Cancel.None);
        List<ScryCommandChange> read = [];
        for (var turn = 0; turn < 10; turn++)
        {
            var page = await store.ChangesSince(cursor, 1, Cancel.None);
            read.AddRange(page.Changes);
            cursor = page.Version;
            if (page.Changes.Count == 0)
            {
                break;
            }
        }

        using (Assert.Multiple())
        {
            await Assert.That(read.Select(_ => _.Id)).IsEquivalentTo(ids);
            await Assert.That(read.Select(_ => _.State).Distinct()).IsEquivalentTo([ScryStoredCommandState.Acknowledged]);
        }
    }

    // A server tells the entry it wrote from the same id sent again by its accept time, so every time
    // comes back as it was given, to the microsecond.
    [Test]
    public async Task TimesAreKeptToTheMicrosecond()
    {
        var store = await Store();
        var id = Guid.NewGuid();
        var accepted = start.AddMicroseconds(123_457);
        var finished = start.AddMinutes(1).AddMicroseconds(1);
        var acknowledged = start.AddMinutes(2).AddMicroseconds(999_999);

        await store.Accept(Command(id, "ann", accepted), Cancel.None);
        var won = await store.Finish(id, "done"u8.ToArray(), finished, Cancel.None);
        await store.Acknowledge("ann", [id], acknowledged, Cancel.None);
        var kept = await store.Find(id, "ann", Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(won!.Accepted).IsEqualTo(accepted);
            await Assert.That(won.Finished).IsEqualTo(finished);
            await Assert.That(kept!.Accepted).IsEqualTo(accepted);
            await Assert.That(kept.Finished).IsEqualTo(finished);
            await Assert.That(kept.Acknowledged).IsEqualTo(acknowledged);
        }
    }

    [Test]
    public async Task WhatIsPastKeepingIsLetGo()
    {
        var store = await Store();
        var acknowledged = Guid.NewGuid();
        var stale = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        var overdue = Guid.NewGuid();
        var running = Guid.NewGuid();
        await store.Accept(Command(acknowledged, "ann"), Cancel.None);
        await store.Accept(Command(stale, "ann"), Cancel.None);
        await store.Accept(Command(fresh, "ann"), Cancel.None);
        await store.Accept(Command(overdue, "ann", start.AddDays(-1)), Cancel.None);
        await store.Accept(Command(running, "ann", start.AddHours(2)), Cancel.None);
        await store.Finish(acknowledged, "done"u8.ToArray(), start.AddHours(1), Cancel.None);
        await store.Acknowledge("ann", [acknowledged], start.AddHours(1), Cancel.None);
        await store.Finish(stale, "done"u8.ToArray(), start.AddDays(-8), Cancel.None);
        await store.Finish(fresh, "done"u8.ToArray(), start.AddHours(1), Cancel.None);

        var expired = await store.Expire(
            new(
                AcknowledgedBefore: start.AddHours(2),
                FinishedBefore: start.AddDays(-7),
                AcceptedBefore: start.AddHours(1),
                MaxPerCaller: 10),
            Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(expired.Forgotten).IsEqualTo(1);
            await Assert.That(expired.Abandoned).IsEqualTo(1);
            await Assert.That(expired.Overdue).IsEquivalentTo([overdue]);
            await Assert.That(await store.Find(acknowledged, "ann", Cancel.None)).IsNull();
            await Assert.That(await store.Find(stale, "ann", Cancel.None)).IsNull();
            await Assert.That(await store.Find(fresh, "ann", Cancel.None)).IsNotNull();

            // Overdue is the server's to fail, which is what finishes it: the store leaves it be.
            await Assert.That((await store.Find(overdue, "ann", Cancel.None))!.Finished).IsNull();
            await Assert.That(await store.Find(running, "ann", Cancel.None)).IsNotNull();
        }
    }

    [Test]
    public async Task ACallerIsOwedOnlySoMuch()
    {
        var store = await Store();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        for (var index = 0; index < ids.Count; index++)
        {
            await store.Accept(Command(ids[index], "ann"), Cancel.None);
            await store.Finish(ids[index], "done"u8.ToArray(), start.AddMinutes(index), Cancel.None);
        }

        var other = Guid.NewGuid();
        await store.Accept(Command(other, "bob"), Cancel.None);
        await store.Finish(other, "done"u8.ToArray(), start, Cancel.None);

        var expired = await store.Expire(new(start.AddDays(-1), start.AddDays(-1), start.AddDays(-1), MaxPerCaller: 2), Cancel.None);
        var kept = await store.Waiting("ann", 10, Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(expired.Abandoned).IsEqualTo(2);
            await Assert.That(kept.Select(_ => _.Id)).IsEquivalentTo([ids[2], ids[3]]);
            await Assert.That(await store.Waiting("bob", 10, Cancel.None)).Count().IsEqualTo(1);
        }
    }

    protected static ScryStoredCommand Command(Guid id, string caller, DateTimeOffset? accepted = null, string detail = "detail") =>
        new(id, caller, accepted ?? start, Encoding.UTF8.GetBytes(detail));
}

[InheritsTests]
public class MemoryCommandStoreTests :
    CommandStoreContract
{
    protected override Task<IScryCommandStore> Store() =>
        Task.FromResult<IScryCommandStore>(new ScryMemoryCommandStore());
}
