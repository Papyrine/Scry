/// <summary>
/// Telemetry for commands: an <see cref="Activity"/> per command sent, how long answering it took, how
/// long handling it took, and how many are in flight. Pay-for-play, as a query's is.
/// </summary>
static class CommandRecorder
{
    static string? version = typeof(CommandRecorder).Assembly.GetName().Version?.ToString();

    static ActivitySource activitySource = new(ScryInstrumentation.ActivitySourceName, version);

    static Meter meter = new(ScryInstrumentation.MeterName, version);

    static Histogram<double> duration = meter.CreateHistogram<double>(
        "scry.server.command.duration",
        unit: "s",
        description: "Duration of answering one command: its outcome where it finished inside the sync window, pending where it did not, or its refusal.",
        advice: new()
        {
            HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10]
        });

    static Histogram<double> handling = meter.CreateHistogram<double>(
        "scry.server.command.handling.duration",
        unit: "s",
        description: "Duration of one command from being accepted to finishing, however and wherever it was handled.",
        advice: new()
        {
            HistogramBucketBoundaries = [0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 300]
        });

    static UpDownCounter<long> pending = meter.CreateUpDownCounter<long>(
        "scry.server.commands.pending",
        unit: "{command}",
        description: "Commands accepted and not yet finished.");

    public static Activity? Start(string command)
    {
        var activity = activitySource.StartActivity($"scry.command {command}");
        activity?.SetTag("scry.command", command);
        return activity;
    }

    /// <summary>
    /// Records how a command was answered — <c>completed</c>, <c>failed</c> and <c>pending</c> for one
    /// that was accepted; <c>rejected</c>, <c>denied</c>, <c>not_found</c>, <c>refused</c>,
    /// <c>read_only</c>, <c>limited</c>, <c>canceled</c> and <c>failed</c> for one that was not — and
    /// ends its activity.
    /// </summary>
    public static void Answered(Activity? activity, string command, string outcome, TimeSpan elapsed, string? error = null)
    {
        duration.Record(
            elapsed.TotalSeconds,
            new TagList
            {
                { "scry.command", command },
                { "scry.outcome", outcome }
            });
        if (activity is null)
        {
            return;
        }

        activity.SetTag("scry.outcome", outcome);
        if (error is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error, error);
        }

        activity.Dispose();
    }

    public static void Handled(string command, CommandStatus status, TimeSpan elapsed) =>
        handling.Record(
            elapsed.TotalSeconds,
            new TagList
            {
                { "scry.command", command },
                { "scry.outcome", status == CommandStatus.Completed ? "completed" : "failed" }
            });

    static Counter<long> auditFailures = meter.CreateCounter<long>(
        "scry.server.command.audit.failures",
        unit: "{failure}",
        description: "Auditors that threw recording a command answered pending as it finished, which nothing is left to fail.");

    public static void AuditFailed(string command, Exception exception) =>
        auditFailures.Add(
            1,
            new TagList
            {
                { "scry.command", command },
                { "error.type", exception.GetType().FullName }
            });

    static UpDownCounter<long> mailboxReaders = meter.CreateUpDownCounter<long>(
        "scry.server.command.mailbox.readers",
        unit: "{reader}",
        description: "Clients reading their caller's command mailbox on this node.");

    public static void MailboxReaders(int change) =>
        mailboxReaders.Add(change);

    static Counter<long> mailboxDelivered = meter.CreateCounter<long>(
        "scry.server.command.mailbox.delivered",
        unit: "{entry}",
        description: "Mailbox entries handed to a client of their caller, each time one was.");

    public static void MailboxDelivered(int entries) =>
        mailboxDelivered.Add(entries);

    static Counter<long> mailboxAcknowledged = meter.CreateCounter<long>(
        "scry.server.command.mailbox.acknowledged",
        unit: "{entry}",
        description: "Command outcomes a client of their caller acknowledged.");

    public static void MailboxAcknowledged(int entries) =>
        mailboxAcknowledged.Add(entries);

    static Counter<long> mailboxAbandoned = meter.CreateCounter<long>(
        "scry.server.command.mailbox.abandoned",
        unit: "{entry}",
        description: "Command outcomes forgotten with nobody having acknowledged them: the server gave up on telling their caller.");

    public static void MailboxAbandoned(int entries) =>
        mailboxAbandoned.Add(entries);

    static Counter<long> storeFailures = meter.CreateCounter<long>(
        "scry.server.command.store.failures",
        unit: "{failure}",
        description: "Calls to the command mailbox's store that failed, by what was being done.");

    public static void StoreFailed(string operation, Exception exception) =>
        storeFailures.Add(
            1,
            new TagList
            {
                { "scry.operation", operation },
                { "error.type", exception.GetType().FullName }
            });

    public static void Accepted() =>
        pending.Add(1);

    public static void Released() =>
        pending.Add(-1);
}
