/// <summary>
/// Work that outlasts a request, across real processes: an API node accepts a command and puts it on
/// a queue in SQL Server, the worker takes it from there, and its report comes back on another queue
/// to whichever node reads it first. A topology of its own, since these tests write.
/// </summary>
[NotInParallel(nameof(WorkerTests))]
public class WorkerTests
{
    [ClassDataSource<TimedTopology>(Shared = SharedType.PerClass)]
    public required Topology Topology { get; init; }

    static readonly TimeSpan patience = TimeSpan.FromSeconds(60);

    // begin-snippet: brindleWorkerJourney
    [Test]
    public async Task APaymentIsApprovedByOnePersonAndIssuedByAnotherThroughTheWorker()
    {
        var supervisor = await Topology.As("marcus");
        var waiting = await supervisor.Query.Payment
            .Where(_ => _.Status == PaymentStatus.Proposed)
            .OrderBy(_ => _.Id)
            .Select(_ => new {_.Id, _.CanApprovePayment})
            .ToListAsync();
        var payment = waiting.First(_ => _.CanApprovePayment).Id;

        var sent = DateTimeOffset.UtcNow;
        var approved = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
        await Assert.That(approved.Status).IsEqualTo(ScryCommandStatus.Completed).Because(await Timing(approved, sent));

        // Finance sends it to the bank, which takes two seconds here. The answer to the request is
        // that it was accepted; how it ended arrives afterwards.
        var finance = await Topology.As("felix");
        finance.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
        var issued = await finance.Query.Commands.IssuePayment(new() {Id = payment});
        await Assert.That(issued.Status).IsEqualTo(ScryCommandStatus.Pending);

        var ended = await issued.Completion.WaitAsync(patience);
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);

        var reference = await Topology.Scalar<string>($"select Reference from Payments where Id = {payment}");
        await Assert.That(reference).StartsWith("BACS-");
    }
    // end-snippet

    // begin-snippet: brindleAcrossNodes
    [Test]
    public async Task WorkAcceptedByOneNodeIsFollowedOnTheOther()
    {
        // The same person at each node, with no gateway between: two windows that happen to have
        // been sent to different nodes.
        var cookies = new CookieContainer();
        var onFirst = await Topology.As("dana", Topology.Nodes[0].Url, cookies);
        var onSecond = await Topology.As("dana", Topology.Nodes[1].Url, cookies);
        onFirst.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
        _ = onSecond.Scry.FollowMailboxAsync();

        // Whether a row can be screened is a member of the row, so it can be asked for like any other.
        var claim = (await onFirst.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Select(_ => new {_.Id}).FirstAsync())!.Id;
        var sent = await onFirst.Query.Commands.ScreenClaim(new() {Id = claim});
        await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);

        // The second node accepted nothing. It knows of the command because the mailbox is a table
        // both nodes read, and it tells this caller how the command ended for the same reason.
        var elsewhere = await Eventually(() => onSecond.Scry.PendingWork.Items.SingleOrDefault(_ => _.Id == sent.Id));
        await Assert.That(elsewhere.SentElsewhere).IsTrue();
        var seen = await elsewhere.Completion.WaitAsync(patience);
        await Assert.That(seen.Status).IsEqualTo(ScryCommandStatus.Completed);

        var ended = await sent.Completion.WaitAsync(patience);
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
    }
    // end-snippet

    [Test]
    public async Task ACommandAskedToWaitWaitsInTheWorkerAndIsPendingOnEveryNode()
    {
        // What the Lens has a tab ask for. The node that is asked accepts the command at once and
        // writes the wait on its message, which is a row in SQL Server until the worker reads it.
        var cookies = new CookieContainer();
        var onFirst = await Topology.As("dana", Topology.Nodes[0].Url, cookies);
        var onSecond = await Topology.As("dana", Topology.Nodes[1].Url, cookies);

        // Let go of at the end. A client still following this person's mailbox would be told how
        // the next test's work ended, and might say it had been seen before that test was told.
        await using var sender = onFirst.Scry;
        await using var follower = onSecond.Scry;
        onFirst.Http.DefaultRequestHeaders.Add(CommandDelay.Header, "6");
        onFirst.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
        _ = onSecond.Scry.FollowMailboxAsync();

        var claim = (await onFirst.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Skip(2).Select(_ => new {_.Id}).FirstAsync())!.Id;
        var waited = Stopwatch.StartNew();
        var sent = await onFirst.Query.Commands.ScreenClaim(new() {Id = claim});

        var elsewhere = await Eventually(() => onSecond.Scry.PendingWork.Items.SingleOrDefault(_ => _.Id == sent.Id));
        await Assert.That(elsewhere.Status).IsEqualTo(ScryCommandStatus.Pending);

        // The screening itself takes a second here, and the wait is before it.
        var ended = await sent.Completion.WaitAsync(patience);
        await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(waited.Elapsed).IsGreaterThanOrEqualTo(TimeSpan.FromSeconds(6.5));
    }

    // begin-snippet: brindleWorkerDown
    [Test]
    public async Task WorkWaitsForAWorkerThatIsDown()
    {
        var desk = await Topology.As("dana");
        desk.Scry.CommandWait = TimeSpan.FromMilliseconds(100);
        var claim = (await desk.Query.Claim.Where(_ => _.CanScreenClaim).OrderByDescending(_ => _.Id).Select(_ => new {_.Id}).FirstAsync())!.Id;

        await Topology.Worker.Stop();
        try
        {
            // Accepted all the same: the API checked it and put it on the queue, which is a table.
            var sent = await desk.Query.Commands.ScreenClaim(new() {Id = claim});
            await Assert.That(sent.Status).IsEqualTo(ScryCommandStatus.Pending);

            await Task.Delay(TimeSpan.FromSeconds(3));
            await Assert.That(sent.Completion.IsCompleted).IsFalse();

            // The worker comes back, finds it waiting, and does it.
            await Topology.Worker.Start();
            var ended = await sent.Completion.WaitAsync(patience);
            await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed);
        }
        finally
        {
            if (!Topology.Worker.Running)
            {
                await Topology.Worker.Start();
            }
        }
    }
    // end-snippet

    // begin-snippet: brindleWorkerAsDeployed
    [Test]
    public async Task AWorkerStartsAsADeploymentRunsIt()
    {
        // Every other host in these tests runs as Development. Wolverine behaves differently
        // outside it: by default it wants handler code written at build time and makes no tables.
        // A second worker, started as Production against the same databases, takes work like the
        // first.
        var settings = Topology.Settings("worker-as-deployed");
        settings["DOTNET_ENVIRONMENT"] = "Production";
        await using var worker = await HostProcess.Start("Brindle.Worker", "/health/ready", settings);
        await Topology.Worker.Stop();
        try
        {
            var desk = await Topology.As("dana");
            var claim = (await desk.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Skip(1).Select(_ => new {_.Id}).FirstAsync())!.Id;
            var sent = await desk.Query.Commands.ScreenClaim(new() {Id = claim});
            var ended = await sent.Completion.WaitAsync(patience);

            await Assert.That(ended.Status).IsEqualTo(ScryCommandStatus.Completed).Because(worker.Output);
        }
        finally
        {
            await Topology.Worker.Start();
        }
    }
    // end-snippet

    // Why a command handled in its request was not answered in time: when the answer did come, and what
    // each host wrote from the send on, with its own time for every request and statement. Only for the
    // message of a failure, so it says nothing, and waits for nothing, where the command had finished.
    async Task<string> Timing(ScryCommandOutcome outcome, DateTimeOffset sent)
    {
        if (outcome.Status != ScryCommandStatus.Pending)
        {
            return $"it ended {outcome.Status}: {outcome.Error}";
        }

        var report = new StringBuilder();
        report.AppendLine($"{outcome.Command} {outcome.Id}, sent at {sent:HH:mm:ss.fff} UTC, was still pending after {Milliseconds(sent)} ms.");
        try
        {
            var ended = await outcome.Completion.WaitAsync(patience);
            report.AppendLine($"It ended {ended.Status} after {Milliseconds(sent)} ms. {ended.Error}");
        }
        catch (TimeoutException)
        {
            report.AppendLine($"It had not ended after {Milliseconds(sent)} ms.");
        }

        // A host's last lines, on the finished request, can be a moment behind its answer.
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        foreach (var host in (HostProcess[]) [Topology.Gateway, .. Topology.Nodes, Topology.Worker])
        {
            report.AppendLine($"--- {host.Project} at {host.Url}");
            report.AppendLine(host.OutputSince(sent));
        }

        return report.ToString();
    }

    static long Milliseconds(DateTimeOffset since) =>
        (long) (DateTimeOffset.UtcNow - since).TotalMilliseconds;

    static async Task<T> Eventually<T>(Func<T?> read)
        where T : class
    {
        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < patience)
        {
            if (read() is { } value)
            {
                return value;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("Nothing arrived within a minute.");
    }
}
