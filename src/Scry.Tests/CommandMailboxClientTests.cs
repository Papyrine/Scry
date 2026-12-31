/// <summary>
/// The client as the receiving end of the command mailbox: a command one of a caller's clients sent
/// is listed, completed and acknowledged by another, and a client's own commands are not told to it
/// twice. Each client here talks to a real processor, in process, as the caller it is given.
/// </summary>
public class CommandMailboxClientTests
{
    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static RenameShiftFromAClient Rename => new()
    {
        Id = 1,
        Name = "Night"
    };

    [Test]
    public async Task AnotherClientIsToldHowACommandEnded()
    {
        var store = new ScryMemoryCommandStore();
        await using var host = await Host("MailboxClientOther", store);
        await using var sender = Client(host, "ann");
        await using var other = Client(host, "ann");
        await using var stranger = Client(host, "bob");
        List<ScryCommandActivityKind> heard = [];
        other.CommandActivity += _ => heard.Add(_.Kind);

        var sent = await sender.SendCommandAsync(Rename);
        await other.FollowMailboxAsync().WaitAsync(patience);
        await stranger.FollowMailboxAsync().WaitAsync(patience);
        var listed = other.PendingWork.Items.Single();
        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(listed.Id).IsEqualTo(sent.Id);
            await Assert.That(listed.SentElsewhere).IsTrue();
            await Assert.That(listed.Command).IsEqualTo("RenameShift");
            await Assert.That(listed.Target).IsEqualTo("Shift");
            await Assert.That(listed.Keys.Single()).IsEqualTo("1");
            await Assert.That(listed.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(sender.PendingWork.Items.Single().SentElsewhere).IsFalse();
            await Assert.That(stranger.PendingWork.Items).IsEmpty();
        }

        host.Finish();
        var theirs = await listed.Completion.WaitAsync(patience);
        var own = await sent.Completion.WaitAsync(patience);
        await WaitFor(async () => (await store.Find(sent.Id, "ann", Cancel.None))?.Acknowledged is not null);

        using (Assert.Multiple())
        {
            await Assert.That(theirs.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(own.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(heard).IsEquivalentTo([ScryCommandActivityKind.Pending, ScryCommandActivityKind.Completed], CollectionOrdering.Matching);
        }
    }

    // The application names each kind of command from what it was sent with: the instance a client
    // sent, and the payload the mailbox kept, for a client that did not send it.
    [Test]
    public async Task ALabelNamesACommandWhereverItIsListed()
    {
        var store = new ScryMemoryCommandStore();
        await using var host = await Host("MailboxClientLabel", store);
        var labels = new ScryCommandLabels()
            .Add<RenameShiftFromAClient>(_ => $"Rename shift {_.Id} to {_.Name}");
        await using var sender = Client(host, "ann");
        await using var other = Client(host, "ann");
        await using var unlabelled = Client(host, "ann");
        sender.CommandLabels = labels;
        other.CommandLabels = labels;

        var sent = await sender.SendCommandAsync(Rename);
        await other.FollowMailboxAsync().WaitAsync(patience);
        await unlabelled.FollowMailboxAsync().WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(sender.PendingWork.Items.Single().Label).IsEqualTo("Rename shift 1 to Night");
            await Assert.That(other.PendingWork.Items.Single().Label).IsEqualTo("Rename shift 1 to Night");
            await Assert.That(unlabelled.PendingWork.Items.Single().Label).IsEqualTo("RenameShift · Shift 1");
        }

        host.Finish();
        await sent.Completion.WaitAsync(patience);
    }

    [Test]
    public async Task AClientIsNotToldOfItsOwnCommandTwice()
    {
        var store = new ScryMemoryCommandStore();
        await using var host = await Host("MailboxClientOwn", store);
        await using var client = Client(host, "ann");
        await client.FollowMailboxAsync().WaitAsync(patience);

        var sent = await client.SendCommandAsync(Rename);
        await WaitFor(async () => (await store.Find(sent.Id, "ann", Cancel.None))?.Pending == true);

        // Long enough for the mailbox to have told it of the command it is already following.
        await Task.Delay(200);
        await Assert.That(client.PendingWork.Items).Count().IsEqualTo(1);

        host.Finish();
        var outcome = await sent.Completion.WaitAsync(patience);
        await WaitFor(async () => (await store.Find(sent.Id, "ann", Cancel.None))?.Acknowledged is not null);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(client.PendingWork.Items.Count(_ => _.SentElsewhere)).IsEqualTo(0);
        }
    }

    // A command whose first answer is its outcome, here one handled in its request and kept, is
    // acknowledged by the client that sent it. The server's grace is how long it waits for that before
    // it tells the caller's other clients, so they are never told of it.
    [Test]
    public async Task ACommandAnsweredAtOnceIsAcknowledgedByItsSender()
    {
        var store = new ScryMemoryCommandStore();

        // Stands still until advanced, so the grace does not pass on its own. Were it to pass, the
        // mailbox would tell the sender of its own command, and the sender would acknowledge it then.
        var clock = new StillClock();
        await using var host = await CommandHost.Start(
            "MailboxClientAtOnce",
            _ => _.UseCommandMailbox(
                store,
                _ =>
                {
                    _.KeepAll();
                    _.Clock = clock;
                    _.PollInterval = TimeSpan.FromMilliseconds(20);
                }));
        await using var client = Client(host, "ann");

        // Long enough that the first answer is the outcome, however slow the first write to a new
        // database is: a command the client stopped waiting for is followed, which is another path.
        client.CommandWait = patience;
        await client.FollowMailboxAsync().WaitAsync(patience);

        var sent = await client.SendCommandAsync(Rename);
        await WaitFor(async () => (await store.Find(sent.Id, "ann", Cancel.None))?.Acknowledged is not null);
        clock.Advance(TimeSpan.FromMinutes(1));
        var told = await host.Processor.ReadMailbox(host.Services, "ann");

        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(told.Entries).IsEmpty();
        }
    }

    [Test]
    public async Task AnOutcomeWaitsForAClientThatWasNotThere()
    {
        var store = new ScryMemoryCommandStore();
        await using var host = await Host("MailboxClientLater", store);
        Guid id;
        await using (var sender = Client(host, "ann"))
        {
            id = (await sender.SendCommandAsync(Rename)).Id;
        }

        await host.Processor.FailCommandAsync(id, "Out of stock.", host.Services, Cancel.None);

        // A page loaded afterwards, on another machine for all the server knows.
        await using var later = Client(host, "ann");
        later.AcknowledgeOutcomes = false;
        await later.FollowMailboxAsync().WaitAsync(patience);
        var listed = later.PendingWork.Items.Single();
        var outcome = await listed.Completion.WaitAsync(patience);
        await WaitFor(() => Task.FromResult(listed.Status == ScryCommandStatus.Failed));

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("Out of stock.");
            await Assert.That(listed.Error).IsEqualTo("Out of stock.");

            // Not acknowledged until the application says so.
            await Assert.That((await store.Find(id, "ann", Cancel.None))!.Acknowledged).IsNull();
        }

        await later.AcknowledgeAsync([id]);
        await Assert.That((await store.Find(id, "ann", Cancel.None))!.Acknowledged).IsNotNull();
    }

    [Test]
    public async Task ACommandWhoseAnswerWasCutIsAskedForByItsId()
    {
        var store = new ScryMemoryCommandStore();
        await using var host = await Host("MailboxClientCut", store);

        // The command reaches the server, and the connection goes before the server's answer does.
        await using var client = Client(
            host,
            "ann",
            async (request, cancel) =>
            {
                await using var receipts = Send(host, request, "ann", cancel).GetAsyncEnumerator(cancel);
                await receipts.MoveNextAsync();
                throw new IOException("The connection was reset.");
            });
        await client.FollowMailboxAsync().WaitAsync(patience);

        var sent = await client.SendCommandAsync(Rename);
        await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);

        host.Finish();
        var outcome = await sent.Completion.WaitAsync(patience);
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    // The mailbox says how a command ended while the client's own follower of it is still asking, and
    // the follower then loses track of it: the outcome is the one the mailbox gave, not unknown.
    [Test]
    public async Task ACommandLostTrackOfEndsAsTheMailboxSaidItDid()
    {
        var accepted = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Guid> acknowledged = [];

        async IAsyncEnumerable<CommandReceipt> Receipts(CommandRequest request, [EnumeratorCancellation] Cancel cancel)
        {
            yield return CommandReceipt.Create(request.Id, CommandStatus.Pending);
            accepted.TrySetResult(request.Id);
            await cut.Task.WaitAsync(cancel);

            // Not a failure worth asking again past: the follower gives the command up.
            throw new InvalidOperationException("Not allowed to ask.");
        }

        async IAsyncEnumerable<CommandMailbox> Mailbox([EnumeratorCancellation] Cancel cancel)
        {
            yield return CommandMailbox.Create([], whole: true);
            var id = await accepted.Task.WaitAsync(cancel);
            yield return CommandMailbox.Create(
            [
                new(id, "RenameShift", DateTimeOffset.UtcNow)
                {
                    Receipt = CommandReceipt.Create(id, CommandStatus.Completed)
                }
            ]);

            // Asked for the next document, so the one above has been read.
            told.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel);
        }

        await using var client = new ScryClient(
            (_, _) => throw new NotSupportedException(),
            commandTransport: Receipts,
            mailboxTransport: Mailbox,
            acknowledgeTransport: (acknowledgement, _) =>
            {
                lock (acknowledged)
                {
                    acknowledged.AddRange(acknowledgement.Ids);
                }

                return Task.CompletedTask;
            })
        {
            CommandWait = TimeSpan.FromMilliseconds(100)
        };
        await client.FollowMailboxAsync().WaitAsync(patience);

        var sent = await client.SendCommandAsync(Rename);
        await told.Task.WaitAsync(patience);
        cut.SetResult();
        var outcome = await sent.Completion.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(client.PendingWork.Items.Count(_ => _.SentElsewhere)).IsEqualTo(0);
        }

        await WaitFor(() =>
        {
            lock (acknowledged)
            {
                return Task.FromResult(acknowledged.Contains(sent.Id));
            }
        });
    }

    [Test]
    public async Task AClientThatCannotReadAMailboxSaysSo()
    {
        var client = new ScryClient((_, _) => throw new NotSupportedException());

        await Assert.That(() => client.FollowMailboxAsync()).Throws<NotSupportedException>();
        await Assert.That(() => client.AcknowledgeAsync([Guid.NewGuid()])).Throws<NotSupportedException>();
    }

    static Task<CommandHost> Host(string name, IScryCommandStore store) =>
        CommandHost.StartCarried(
            name,
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.FromMilliseconds(20);
                _.UseCommandMailbox(
                    store,
                    _ =>
                    {
                        _.PollInterval = TimeSpan.FromMilliseconds(20);
                        _.Grace = TimeSpan.Zero;
                    });
            });

    static ScryClient Client(
        CommandHost host,
        string caller,
        Func<CommandRequest, Cancel, Task<CommandReceipt>>? cut = null) =>
        new(
            (_, _) => throw new NotSupportedException(),
            commandTransport: (request, cancel) =>
            {
                if (cut is null)
                {
                    return Send(host, request, caller, cancel);
                }

                return Cut(cut, request, cancel);
            },
            receiptTransport: (id, cancel) => host.Processor.Receipt(id, host.Services, caller, cancel),
            mailboxTransport: _ => host.Processor.Mailbox(host.Services, caller, _),
            acknowledgeTransport: (acknowledgement, cancel) => host.Processor.AcknowledgeCommands(acknowledgement, host.Services, caller, cancel))
        {
            CommandWait = TimeSpan.FromMilliseconds(100)
        };

    static async IAsyncEnumerable<CommandReceipt> Send(CommandHost host, CommandRequest request, string caller, [EnumeratorCancellation] Cancel cancel)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await foreach (var receipt in host.Processor.SendCommand(request, scope.ServiceProvider, new HeaderDictionary(), caller, cancel))
        {
            yield return receipt;
        }
    }

    static async IAsyncEnumerable<CommandReceipt> Cut(Func<CommandRequest, Cancel, Task<CommandReceipt>> cut, CommandRequest request, [EnumeratorCancellation] Cancel cancel)
    {
        yield return await cut(request, cancel);
    }

    static async Task WaitFor(Func<Task<bool>> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!await condition())
        {
            await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(patience);
            await Task.Delay(10);
        }
    }

    sealed class StillClock :
        TimeProvider
    {
        DateTimeOffset now = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() =>
            now;

        public void Advance(TimeSpan by) =>
            now += by;
    }
}

[ScryCommand("RenameShift", Target = "Shift", Keys = ["Id"])]
public sealed class RenameShiftFromAClient
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
}
