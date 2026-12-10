// RenameShift is deprecated in the test model, to exercise a deprecated command.

#pragma warning disable CS0618

/// <summary>
/// The command mailbox: a kept command's outcome reaches its caller whichever node hears how it ended,
/// whichever client of theirs is reading, and after the node that accepted it is gone. Two hosts over
/// one store are two nodes; a host started on a store another has written to is a restart.
/// </summary>
public class CommandMailboxTests
{
    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static object rename = new
    {
        id = 1,
        name = "Night"
    };

    [Test]
    public async Task AnotherNodeFinishesAPendingCommand()
    {
        var store = new ScryMemoryCommandStore();
        await using var accepting = await Node("MailboxNodesA", store);
        await using var hearing = await Node("MailboxNodesB", store);
        var id = Guid.NewGuid();

        var sending = accepting.Send("RenameShift", rename, "ann", id);
        await WaitFor(() => accepting.Audited.Count == 1);
        var won = await hearing.Processor.CompleteCommandAsync(id, services: hearing.Services, cancel: Cancel.None);
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(won).IsTrue();
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
            await Assert.That(accepting.Processor.PendingCommands).IsEqualTo(0);

            // The first entry where it was accepted, the second where it was finished, each once.
            await Assert.That(accepting.Audited.Select(_ => _.CommandStatus)).IsEquivalentTo(new CommandStatus?[]
            {
                CommandStatus.Pending
            });
            await Assert.That(hearing.Audited.Select(_ => _.CommandStatus)).IsEquivalentTo(new CommandStatus?[]
            {
                CommandStatus.Completed
            });
            await Assert.That(hearing.Audited[0].Command!.Command).IsEqualTo("RenameShift");
        }
    }

    [Test]
    public async Task ACommandIsAnsweredByIdAfterTheNodeThatTookItIsGone()
    {
        var store = new ScryMemoryCommandStore();
        var id = Guid.NewGuid();
        await using (var gone = await Node("MailboxRestartA", store))
        {
            using var leaving = new CancelSource();
            var sending = gone.Send("RenameShift", rename, "ann", id, cancel: leaving.Token);
            await WaitFor(() => gone.Audited.Count == 1);
            await leaving.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));
        }

        await using var node = await Node("MailboxRestartB", store);
        await using var asked = node.Processor.Receipt(id, node.Services, "ann", Cancel.None).GetAsyncEnumerator();
        await Assert.That(await asked.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(asked.Current.Status).IsEqualTo(CommandStatus.Pending);

        await Assert.That(await node.Processor.FailCommandAsync(id, "Out of stock.", node.Services, Cancel.None)).IsTrue();
        await Assert.That(await asked.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        using (Assert.Multiple())
        {
            await Assert.That(asked.Current.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(asked.Current.Error).IsEqualTo("Out of stock.");
            await Assert.That(node.Audited.Select(_ => _.CommandStatus)).IsEquivalentTo(new CommandStatus?[]
            {
                CommandStatus.Failed
            });
        }

        // Asked for once it has finished, it is answered with the outcome alone, and only to its caller.
        var again = await Receipts(node.Processor.Receipt(id, node.Services, "ann", Cancel.None));
        await Assert.That(again.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed]);
        await Assert.ThrowsAsync<ScryCommandNotFoundException>(() => Receipts(node.Processor.Receipt(id, node.Services, "bob", Cancel.None)));
    }

    [Test]
    public async Task AnotherClientOfTheCallerIsToldHowItEnded()
    {
        var store = new ScryMemoryCommandStore();
        await using var accepting = await Node("MailboxClientsA", store);
        await using var reading = await Node("MailboxClientsB", store);
        var id = Guid.NewGuid();

        using var leaving = new CancelSource();
        var sending = accepting.Send("RenameShift", rename, "ann", id, cancel: leaving.Token);
        await WaitFor(() => accepting.Audited.Count == 1);
        await leaving.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));

        await using var mailbox = new Reader(reading, "ann");
        await using var other = new Reader(reading, "bob");
        var whole = await mailbox.Next();
        var entry = whole.Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(whole.Whole).IsTrue();
            await Assert.That(entry.Id).IsEqualTo(id);
            await Assert.That(entry.Command).IsEqualTo("RenameShift");
            await Assert.That(entry.Target).IsEqualTo("Shift");
            await Assert.That(entry.Keys!.Single().GetInt32()).IsEqualTo(1);
            await Assert.That(entry.Receipt!.Status).IsEqualTo(CommandStatus.Pending);
            await Assert.That((await other.Next()).Entries).IsEmpty();
        }

        await accepting.Processor.CompleteCommandAsync(id, services: accepting.Services, cancel: Cancel.None);
        var landed = await mailbox.Next();
        using (Assert.Multiple())
        {
            await Assert.That(landed.Whole).IsNull();
            await Assert.That(landed.Entries.Single().Receipt!.Status).IsEqualTo(CommandStatus.Completed);
        }

        // Acknowledged on one node, and the reader on the other is told it has left the mailbox.
        var marked = await accepting.Processor.AcknowledgeCommands(CommandAcknowledgement.Create([id]), accepting.Services, "ann", Cancel.None);
        var left = await mailbox.Next();
        using (Assert.Multiple())
        {
            await Assert.That(marked).IsEqualTo(1);
            await Assert.That(left.Entries.Single().Acknowledged).IsTrue();
            await Assert.That(left.Entries.Single().Receipt).IsNull();
        }
    }

    [Test]
    public async Task AnOutcomeIsToldAgainUntilItIsAcknowledged()
    {
        var store = new ScryMemoryCommandStore();
        await using var node = await Node("MailboxAgain", store);
        var id = await Pending(node, "ann");
        await node.Processor.CompleteCommandAsync(id, services: node.Services, cancel: Cancel.None);

        var first = await node.Processor.ReadMailbox(node.Services, "ann");
        var second = await node.Processor.ReadMailbox(node.Services, "ann");
        var theirs = await node.Processor.AcknowledgeCommands(CommandAcknowledgement.Create([id]), node.Services, "bob", Cancel.None);
        var third = await node.Processor.ReadMailbox(node.Services, "ann");
        var marked = await node.Processor.AcknowledgeCommands(CommandAcknowledgement.Create([id, Guid.NewGuid()]), node.Services, "ann", Cancel.None);
        var twice = await node.Processor.AcknowledgeCommands(CommandAcknowledgement.Create([id]), node.Services, "ann", Cancel.None);
        var after = await node.Processor.ReadMailbox(node.Services, "ann");

        using (Assert.Multiple())
        {
            await Assert.That(first.Entries.Single().Receipt!.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(second.Entries.Single().Id).IsEqualTo(id);
            await Assert.That(theirs).IsEqualTo(0);
            await Assert.That(third.Entries.Single().Id).IsEqualTo(id);
            await Assert.That(marked).IsEqualTo(1);
            await Assert.That(twice).IsEqualTo(0);
            await Assert.That(after.Entries).IsEmpty();
        }
    }

    [Test]
    public async Task ACommandFinishedTwiceAtOnceSettlesOnce()
    {
        var store = new ScryMemoryCommandStore();
        await using var one = await Node("MailboxTwiceA", store);
        await using var two = await Node("MailboxTwiceB", store);
        var id = await Pending(one, "ann");

        var finished = await Task.WhenAll(
            Task.Run(() => one.Processor.CompleteCommandAsync(id, services: one.Services, cancel: Cancel.None).AsTask()),
            Task.Run(() => two.Processor.FailCommandAsync(id, "Too late.", two.Services, Cancel.None).AsTask()));
        await WaitFor(() => one.Processor.PendingCommands == 0);
        var again = await one.Processor.CompleteCommandAsync(id, services: one.Services, cancel: Cancel.None);

        using (Assert.Multiple())
        {
            await Assert.That(finished.Count(_ => _)).IsEqualTo(1);
            await Assert.That(again).IsFalse();

            // One pending entry from the send, and one second entry from whichever node won.
            await Assert.That(one.Audited.Count + two.Audited.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task TheServerGivesUpInTheEnd()
    {
        var store = new ScryMemoryCommandStore();
        var clock = new TestClock();
        await using var node = await Node(
            "MailboxExpiry",
            store,
            _ =>
            {
                _.Clock = clock;
                _.Retention = TimeSpan.FromDays(7);
                _.MaxPerCaller = 2;
            });

        // Finished, and nobody ever acknowledges it.
        var unread = await Pending(node, "ann");
        await node.Processor.CompleteCommandAsync(unread, services: node.Services, cancel: Cancel.None);
        clock.Advance(TimeSpan.FromDays(6));
        await node.Processor.SweepMailbox(node.Services);
        await Assert.That((await node.Processor.ReadMailbox(node.Services, "ann")).Entries.Single().Id).IsEqualTo(unread);

        clock.Advance(TimeSpan.FromDays(2));
        await node.Processor.SweepMailbox(node.Services);
        await Assert.That((await node.Processor.ReadMailbox(node.Services, "ann")).Entries).IsEmpty();

        // Asked of a node that never held it: the one that did remembers its own for a while yet.
        await using var fresh = await Node("MailboxExpiryB", store, _ => _.Clock = clock);
        await Assert.ThrowsAsync<ScryCommandNotFoundException>(() => Receipts(fresh.Processor.Receipt(unread, fresh.Services, "ann", Cancel.None)));

        // In flight for far too long: failed, and told as failed.
        var lost = await Pending(node, "ann");
        clock.Advance(TimeSpan.FromDays(1));
        await node.Processor.SweepMailbox(node.Services);
        var failed = (await node.Processor.ReadMailbox(node.Services, "ann")).Entries.Single();
        using (Assert.Multiple())
        {
            await Assert.That(failed.Id).IsEqualTo(lost);
            await Assert.That(failed.Receipt!.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(failed.Receipt.Error).IsEqualTo("No completion was received.");
            await Assert.That(node.Processor.PendingCommands).IsEqualTo(0);
        }

        // More owed to one caller than a caller may be owed: the oldest go.
        var second = await Pending(node, "ann");
        await node.Processor.CompleteCommandAsync(second, services: node.Services, cancel: Cancel.None);
        clock.Advance(TimeSpan.FromSeconds(1));
        var third = await Pending(node, "ann");
        await node.Processor.CompleteCommandAsync(third, services: node.Services, cancel: Cancel.None);
        await node.Processor.SweepMailbox(node.Services);
        var kept = (await node.Processor.ReadMailbox(node.Services, "ann")).Entries.Select(_ => _.Id);
        await Assert.That(kept).IsEquivalentTo([second, third]);
    }

    [Test]
    public async Task ACommandHandledInItsRequestIsKeptOnlyWhereAsked()
    {
        var plain = new ScryMemoryCommandStore();
        await using var unasked = await CommandHost.Start("MailboxInRequestA", _ => _.UseCommandMailbox(plain));
        await unasked.Send("RenameShift", rename, "ann");
        await Assert.That(plain.Count).IsEqualTo(0);

        var store = new ScryMemoryCommandStore();
        var clock = new TestClock();
        await using var asked = await CommandHost.Start(
            "MailboxInRequestB",
            _ => _.UseCommandMailbox(
                store,
                _ =>
                {
                    _.Keep<RenameShift>();
                    _.Clock = clock;
                    _.Grace = TimeSpan.FromSeconds(2);
                }));
        var receipts = await asked.Send("RenameShift", rename, "ann");
        var other = await asked.Send("CreateShift", new
        {
            name = "Late",
            day = "2026-03-05"
        }, "ann");

        // Its sender has the outcome, and the grace to say so: nobody else is told yet.
        var early = await asked.Processor.ReadMailbox(asked.Services, "ann");
        clock.Advance(TimeSpan.FromSeconds(3));
        var due = await asked.Processor.ReadMailbox(asked.Services, "ann");

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed]);
            await Assert.That(other.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(store.Count).IsEqualTo(1);
            await Assert.That(early.Entries).IsEmpty();
            await Assert.That(due.Entries.Single().Receipt!.Status).IsEqualTo(CommandStatus.Completed);

            // Answered with its outcome, so there is no second entry to write.
            await Assert.That(asked.Audited.Count).IsEqualTo(2);
        }
    }

    // A command the host left out is as every command is with no mailbox, though a dispatcher carries
    // it and though every other command is kept.
    [Test]
    public async Task ACommandTheHostLeftOutIsNotKept()
    {
        var store = new ScryMemoryCommandStore();
        await using var node = await Node(
            "MailboxSkipped",
            store,
            _ =>
            {
                _.KeepAll();
                _.Skip<RenameShift>();
            });

        var sending = node.Send("RenameShift", rename, "ann");
        await WaitFor(() => node.Audited.Count == 1);
        var listed = await node.Processor.ReadMailbox(node.Services, "ann");
        node.Finish();
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
            await Assert.That(store.Count).IsEqualTo(0);
            await Assert.That(listed.Entries).IsEmpty();
            await Assert.That(node.Audited.Count).IsEqualTo(2);
        }

        // Kept and left out at once is a mistake in the host, said as it is configured.
        var options = new ScryOptions(typeof(TestContext));
        await Assert.That(() => options.UseCommandMailbox(_ =>
            {
                _.Keep<RenameShift>();
                _.Skip<RenameShift>();
            }))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task ACommandNobodyCanBeNamedTheSenderOfIsNotKept()
    {
        var store = new ScryMemoryCommandStore();
        await using var node = await Node("MailboxAnonymous", store);
        var sending = node.Send("RenameShift", rename);
        await WaitFor(() => node.Audited.Count == 1);
        node.Finish();
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
            await Assert.That(store.Count).IsEqualTo(0);
            await Assert.That(node.Audited.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task ACommandWhoseOutcomeCouldNotBeKeptIsNotStarted()
    {
        await using var node = await Node("MailboxStoreDown", new Unreachable());

        await Assert.ThrowsAsync<IOException>(() => node.Send("RenameShift", rename, "ann"));

        using (Assert.Multiple())
        {
            await Assert.That(node.Worker.Carried).IsEmpty();
            await Assert.That(node.Processor.PendingCommands).IsEqualTo(0);
            await Assert.That(node.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Failed);
        }
    }

    [Test]
    public async Task AnIdAnotherNodeHoldsIsRefused()
    {
        var store = new ScryMemoryCommandStore();
        await using var one = await Node("MailboxDuplicateA", store);
        await using var two = await Node("MailboxDuplicateB", store);
        var id = await Pending(one, "ann");

        await Assert.ThrowsAsync<ScryValidationException>(() => two.Send("RenameShift", rename, "bob", id));
        await Assert.That(two.Worker.Carried).IsEmpty();
    }

    [Test]
    public async Task AMailboxIsACallers()
    {
        var store = new ScryMemoryCommandStore();
        await using var node = await Node("MailboxCaller", store, _ => _.MaxReadersPerCaller = 1);

        await Assert.ThrowsAsync<ScryPermissionException>(() => node.Processor.ReadMailbox(node.Services, caller: null));
        await Assert.ThrowsAsync<ScryPermissionException>(() => node.Processor.AcknowledgeCommands(CommandAcknowledgement.Create([Guid.NewGuid()]), node.Services, caller: null, cancel: Cancel.None));

        await using var first = new Reader(node, "ann");
        await first.Next();
        await using var second = new Reader(node, "ann");
        var refused = await Assert.ThrowsAsync<ScryCommandLimitException>(() => second.Next());
        await Assert.That(refused!.PerCaller).IsTrue();

        await using var reading = node.Database.NewDbContext();
        using (Assert.Multiple())
        {
            await Assert.That(node.Processor.Capabilities(reading, node.Services, new HeaderDictionary(), "ann").Mailbox).IsTrue();
            await Assert.That(node.Processor.Capabilities(reading, node.Services, new HeaderDictionary(), caller: null).Mailbox).IsNull();
        }
    }

    [Test]
    public async Task WithNoMailboxNothingIsKeptOrSaid()
    {
        await using var node = await CommandHost.StartCarried("MailboxOff", _ => _.CommandSyncWindow = TimeSpan.FromMilliseconds(50));
        await using var reading = node.Database.NewDbContext();

        using (Assert.Multiple())
        {
            await Assert.That(node.Processor.HasCommandMailbox).IsFalse();
            await Assert.That(node.Processor.Capabilities(reading, node.Services, new HeaderDictionary(), "ann").Mailbox).IsNull();
            await Assert.That(ScryJson.Serialize(node.Processor.Capabilities(reading, node.Services, new HeaderDictionary(), "ann"))).DoesNotContain("mailbox");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => node.Processor.ReadMailbox(node.Services, "ann"));
    }

    // The node a sender waits on hears that another node finished its command, and cannot read how:
    // it asks again, rather than leaving the sender waiting on it for good.
    [Test]
    public async Task AFinishThisNodeCouldNotReadIsReadAgain()
    {
        var store = new Faulty(new ScryMemoryCommandStore());
        await using var accepting = await Node("MailboxRelandA", store);
        await using var hearing = await Node("MailboxRelandB", store);
        var id = Guid.NewGuid();

        var sending = accepting.Send("RenameShift", rename, "ann", id);
        await WaitFor(() => accepting.Audited.Count == 1);
        store.FindFails = true;
        await hearing.Processor.CompleteCommandAsync(id, services: hearing.Services, cancel: Cancel.None);
        await WaitFor(() => store.FindsRefused > 0);
        await Assert.That(sending.IsCompleted).IsFalse();

        store.FindFails = false;
        await accepting.Processor.SweepMailbox(accepting.Services);
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
            await Assert.That(accepting.Processor.PendingCommands).IsEqualTo(0);
        }
    }

    // A command handled in its request, whose outcome the store could not be given: its sender is
    // told all the same, and the store is given it later rather than failing it as never heard of.
    [Test]
    public async Task AnOutcomeTheStoreCouldNotBeGivenIsGivenLater()
    {
        var store = new Faulty(new ScryMemoryCommandStore());
        var clock = new TestClock();
        await using var node = await CommandHost.Start(
            "MailboxOwed",
            _ => _.UseCommandMailbox(
                store,
                _ =>
                {
                    _.Keep<RenameShift>();
                    _.Clock = clock;
                    _.Grace = TimeSpan.Zero;
                }));

        store.FinishFails = true;
        var receipts = await node.Send("RenameShift", rename, "ann");
        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed]);

        // Long past when a command nobody heard the end of is failed, with the store still refusing.
        clock.Advance(TimeSpan.FromDays(1));
        await node.Processor.SweepMailbox(node.Services);
        await Assert.That((await node.Processor.ReadMailbox(node.Services, "ann")).Entries).IsEmpty();

        store.FinishFails = false;
        await node.Processor.SweepMailbox(node.Services);
        var told = (await node.Processor.ReadMailbox(node.Services, "ann")).Entries.Single();
        await Assert.That(told.Receipt!.Status).IsEqualTo(CommandStatus.Completed);
    }

    // The store keeps a command and its answer is lost, so the command is refused and never handed
    // on. It is taken back: nobody is told of it, then or once it would have been failed as overdue,
    // and its sender, asking by id, is told it was not accepted.
    [Test]
    public async Task ACommandRefusedAfterTheStoreKeptItIsTakenBack()
    {
        var kept = new ScryMemoryCommandStore();
        var store = new Faulty(kept);
        var clock = new TestClock();
        await using var node = await Node("MailboxTakenBack", store, _ => _.Clock = clock);
        var id = Guid.NewGuid();

        store.AcceptLosesItsAnswer = true;
        await Assert.ThrowsAsync<IOException>(() => node.Send("RenameShift", rename, "ann", id));
        store.AcceptLosesItsAnswer = false;
        await Assert.That(kept.Count).IsEqualTo(1);
        await Assert.That(node.Worker.Carried).IsEmpty();

        await node.Processor.SweepMailbox(node.Services);
        var asked = await Receipts(node.Processor.Receipt(id, node.Services, "ann", Cancel.None));
        clock.Advance(TimeSpan.FromHours(2));
        await node.Processor.SweepMailbox(node.Services);

        using (Assert.Multiple())
        {
            await Assert.That(asked.Single().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(asked.Single().Error).IsEqualTo("The command was not accepted.");
            await Assert.That((await node.Processor.ReadMailbox(node.Services, "ann")).Entries).IsEmpty();
        }
    }

    // The same, on a store that keeps times to the microsecond and no finer, as PostgreSQL does, with
    // a clock that reads half a microsecond past one. The server hands the store whole microseconds,
    // so the entry it reads back is the one it offered, and is taken back.
    [Test]
    public async Task ACommandIsTakenBackFromAStoreThatKeepsMicroseconds()
    {
        var kept = new ScryMemoryCommandStore();
        var store = new Faulty(new Microseconds(kept));
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromTicks(5));
        await using var node = await Node("MailboxTakenBackMicroseconds", store, _ => _.Clock = clock);
        var id = Guid.NewGuid();

        store.AcceptLosesItsAnswer = true;
        await Assert.ThrowsAsync<IOException>(() => node.Send("RenameShift", rename, "ann", id));
        store.AcceptLosesItsAnswer = false;
        await node.Processor.SweepMailbox(node.Services);
        // Bounded: a command not taken back is still in flight, and asking for it would wait on.
        var asked = await Receipts(node.Processor.Receipt(id, node.Services, "ann", Cancel.None)).WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(asked.Single().Error).IsEqualTo("The command was not accepted.");
            await Assert.That((await node.Processor.ReadMailbox(node.Services, "ann")).Entries).IsEmpty();
        }
    }

    // A report of how a command ended is written to the store and the answer lost, so whatever
    // brought it brings it again: the second time it is still the one that finished the command.
    [Test]
    public async Task AFinishWhoseAnswerWasLostIsStillTheOneThatFinishedIt()
    {
        var store = new Faulty(new ScryMemoryCommandStore());
        await using var accepting = await Node("MailboxRetriedA", store);
        await using var hearing = await Node("MailboxRetriedB", store);
        var id = Guid.NewGuid();

        var sending = accepting.Send("RenameShift", rename, "ann", id);
        await WaitFor(() => accepting.Audited.Count == 1);
        store.FinishLosesItsAnswer = true;
        await Assert.ThrowsAsync<IOException>(async () => await hearing.Processor.CompleteCommandAsync(id, services: hearing.Services, cancel: Cancel.None));
        store.FinishLosesItsAnswer = false;
        var won = await hearing.Processor.CompleteCommandAsync(id, services: hearing.Services, cancel: Cancel.None);
        var again = await hearing.Processor.CompleteCommandAsync(id, services: hearing.Services, cancel: Cancel.None);
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(won).IsTrue();
            await Assert.That(again).IsFalse();
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed]);
            await Assert.That(hearing.Audited.Select(_ => _.CommandStatus)).IsEquivalentTo(new CommandStatus?[]
            {
                CommandStatus.Completed
            });
        }
    }

    // A node whose commands are all carried, answering pending almost at once, and hearing of what
    // another node did within a few milliseconds.
    static Task<CommandHost> Node(string name, IScryCommandStore store, Action<ScryCommandMailboxOptions>? configure = null) =>
        CommandHost.StartCarried(
            name,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.FromMilliseconds(50);
                _.UseCommandMailbox(
                    store,
                    _ =>
                    {
                        _.PollInterval = TimeSpan.FromMilliseconds(20);
                        _.Grace = TimeSpan.Zero;
                        configure?.Invoke(_);
                    });
            });

    // Sends a command its sender then walks away from, once it has been answered pending.
    static async Task<Guid> Pending(CommandHost node, string caller)
    {
        var id = Guid.NewGuid();
        var audited = node.Audited.Count;
        using var leaving = new CancelSource();
        var sending = node.Send("RenameShift", rename, caller, id, cancel: leaving.Token);
        await WaitFor(() => node.Audited.Count > audited);
        await leaving.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));
        return id;
    }

    static async Task<List<CommandReceipt>> Receipts(IAsyncEnumerable<CommandReceipt> source)
    {
        List<CommandReceipt> receipts = [];
        await foreach (var receipt in source)
        {
            receipts.Add(receipt);
        }

        return receipts;
    }

    static async Task WaitFor(Func<bool> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(patience);
            await Task.Delay(10);
        }
    }

    // One client reading a caller's mailbox, a document at a time.
    sealed class Reader(CommandHost node, string caller) :
        IAsyncDisposable
    {
        CancelSource stop = new();
        IAsyncEnumerator<CommandMailbox>? documents;
        Task<bool>? moving;

        public async Task<CommandMailbox> Next()
        {
            documents ??= node.Processor.Mailbox(node.Services, caller, stop.Token).GetAsyncEnumerator();
            moving = documents.MoveNextAsync().AsTask();
            await Assert.That(await moving.WaitAsync(patience)).IsTrue();
            return documents.Current;
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            try
            {
                if (moving is not null)
                {
                    await moving;
                }
            }
            catch (Exception)
            {
                // Stopped mid-wait, or refused: either way it has ended.
            }

            if (documents is not null)
            {
                await documents.DisposeAsync();
            }

            stop.Dispose();
        }
    }

    sealed class TestClock :
        TimeProvider
    {
        DateTimeOffset now = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() =>
            now;

        public void Advance(TimeSpan by) =>
            now += by;
    }

    // A store that keeps times to the microsecond and no finer, as PostgreSQL does.
    sealed class Microseconds(IScryCommandStore inner) :
        IScryCommandStore
    {
        public ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel) =>
            inner.Accept(
                command with
                {
                    Accepted = Cut(command.Accepted)
                },
                cancel);

        public ValueTask<bool> MarkPending(Guid id, Cancel cancel) =>
            inner.MarkPending(id, cancel);

        public ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel) =>
            inner.Finish(id, outcome, Cut(at), cancel);

        public ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel) =>
            inner.Find(id, caller, cancel);

        public ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel) =>
            inner.Waiting(caller, limit, cancel);

        public ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel) =>
            inner.ChangesSince(version, limit, cancel);

        public ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel) =>
            inner.Acknowledge(caller, ids, Cut(at), cancel);

        public ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel) =>
            inner.Expire(expiry, cancel);

        static DateTimeOffset Cut(DateTimeOffset at) =>
            at.AddTicks(-(at.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    // A store that can be made to refuse a read of one command, or the writing of an outcome.
    sealed class Faulty(IScryCommandStore inner) :
        IScryCommandStore
    {
        int findsRefused;

        public volatile bool FindFails;

        public volatile bool FinishFails;

        public int FindsRefused => Volatile.Read(ref findsRefused);

        public volatile bool AcceptLosesItsAnswer;

        public volatile bool FinishLosesItsAnswer;

        public async ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel)
        {
            var accepted = await inner.Accept(command, cancel);
            if (AcceptLosesItsAnswer)
            {
                throw new IOException("The connection was cut.");
            }

            return accepted;
        }

        public ValueTask<bool> MarkPending(Guid id, Cancel cancel) =>
            inner.MarkPending(id, cancel);

        public async ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel)
        {
            if (FinishFails)
            {
                throw new IOException("The store is down.");
            }

            var finished = await inner.Finish(id, outcome, at, cancel);
            if (FinishLosesItsAnswer)
            {
                throw new IOException("The connection was cut.");
            }

            return finished;
        }

        public ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel)
        {
            if (FindFails)
            {
                Interlocked.Increment(ref findsRefused);
                throw new IOException("The store is down.");
            }

            return inner.Find(id, caller, cancel);
        }

        public ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel) =>
            inner.Waiting(caller, limit, cancel);

        public ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel) =>
            inner.ChangesSince(version, limit, cancel);

        public ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel) =>
            inner.Acknowledge(caller, ids, at, cancel);

        public ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel) =>
            inner.Expire(expiry, cancel);
    }

    // A store nothing can be written to.
    sealed class Unreachable :
        IScryCommandStore
    {
        public ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<bool> MarkPending(Guid id, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel) =>
            throw new IOException("The store is down.");

        public ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel) =>
            throw new IOException("The store is down.");
    }
}
