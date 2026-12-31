/// <summary>
/// One accepted command: its id, whose it is, and — once it has finished — its outcome. The receipt a
/// client asking for it again is answered with, and the task a pending answer waits on.
/// </summary>
sealed class CommandRecord(CommandRequest request, CommandMeta meta, string? caller, DateTimeOffset accepted, string stamp)
{
    TaskCompletionSource<CommandReceipt> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Guid Id { get; } = request.Id;

    /// <summary>The command as it arrived, for the audit trail's second entry.</summary>
    public CommandRequest Request { get; } = request;

    public CommandMeta Meta { get; } = meta;

    public string? Caller { get; } = caller;

    public DateTimeOffset Accepted { get; } = accepted;

    public long AcceptedTimestamp { get; } = Stopwatch.GetTimestamp();

    /// <summary>When it finished, or null while it is pending. Read and written under the tracker's lock.</summary>
    public DateTimeOffset? Finished { get; private set; }

    /// <summary>The receipt as it stands: pending until the command finishes, and its outcome after.</summary>
    public CommandReceipt Current { get; private set; } =
        CommandReceipt.Create(request.Id, CommandStatus.Pending) with
        {
            Stamp = stamp
        };

    /// <summary>Completes with the final receipt. Never faults.</summary>
    public Task<CommandReceipt> Completion => completion.Task;

    /// <summary>
    /// Set where the command was answered as pending, so its finishing is audited as a second entry —
    /// from a scope of its own, since the request that sent it is long gone.
    /// </summary>
    public IServiceScopeFactory? AuditScopes { get; set; }

    /// <summary>Whether its sender was told it is pending, whether or not a scope was to hand to audit its end from.</summary>
    public bool ToldPending { get; set; }

    /// <summary>
    /// Whether the command mailbox keeps it: its outcome is then the store's to decide, and this node
    /// is one of those waiting to hear it.
    /// </summary>
    public bool Kept { get; set; }

    /// <summary>
    /// Held for as long as a kept command is in flight here, so that this node goes on asking the
    /// store how it ended: another node may be the one that hears.
    /// </summary>
    public IDisposable? Watch { get; set; }

    /// <summary>
    /// Whether what follows a command's finishing once — its handling time, its second audit entry —
    /// was done by whoever finished it in the store. Written under the tracker's lock.
    /// </summary>
    public bool Settled { get; private set; }

    /// <summary>
    /// The target row's key as the disclosure audit records keys, where the audit is on and the
    /// command has a target. Worked out when the command is accepted, which is the one time the model
    /// that says what order a key is in is to hand.
    /// </summary>
    [Json]
    public string? DisclosureKey { get; set; }

    /// <summary>
    /// The rows its handler said the result was made from, as the disclosure audit names rows: empty
    /// until it completes, and where the audit is off.
    /// </summary>
    public IReadOnlyList<ScryDisclosureEntity> ResultRows { get; private set; } = [];

    /// <summary>The real failure, for the audit trail, where the client was shown a fixed message.</summary>
    public Exception? Failure { get; private set; }

    // Called under the tracker's lock, once: from here the command reads as finished to everything
    // that asks, while whoever awaits its outcome is not told until Release.
    public void Finish(CommandReceipt receipt, DateTimeOffset at, Exception? failure, IReadOnlyList<ScryDisclosureEntity> rows, bool settled)
    {
        Finished = at;
        Settled = settled;
        Failure = failure;
        Current = receipt;
        ResultRows = rows;
    }

    // Called once, outside the lock, after what finishing sets off — the change it reports, its audit
    // entry — so a waiter handed the outcome finds those done. The continuations run elsewhere, since
    // the completion was made with RunContinuationsAsynchronously.
    public void Release() =>
        completion.TrySetResult(Current);
}
