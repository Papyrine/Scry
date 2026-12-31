using System.Threading.Channels;

/// <summary>
/// The caller's command mailbox: slow work they sent that is still running, and work that finished
/// and that none of their windows has yet seen. The server keeps it by caller, so the tool lists
/// what was sent from a browser, and a browser lists what the tool sent.
/// </summary>
static class Mailbox
{
    public static async Task<int> Run(ToolSession session, Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var scry = session.Scry;
        var work = scry.PendingWork;
        var output = environment.Output;

        // begin-snippet: brindleCliMailbox
        // Looking is not seeing. An outcome stays in the mailbox until a client of its caller says it
        // arrived, and a client says so by itself unless told not to. Listing from a terminal should
        // not take an outcome away from the window that is waiting to show it, so the tool says
        // nothing by itself, and acknowledges what it listed only when asked to.
        scry.AcknowledgeOutcomes = false;
        var acknowledge = arguments.Has("acknowledge");

        // Told first of everything due, and from then on of each change, over one held response.
        var changed = System.Threading.Channels.Channel.CreateBounded<bool>(new BoundedChannelOptions(1) {FullMode = BoundedChannelFullMode.DropWrite});
        work.Changed += () => changed.Writer.TryWrite(true);
        await scry.FollowMailboxAsync(cancel);
        // end-snippet

        Dictionary<Guid, ScryCommandStatus> told = [];
        await Tell(scry, acknowledge, output, told, cancel);
        if (!arguments.Has("follow"))
        {
            if (told.Count == 0)
            {
                await output.WriteLineAsync("Nothing is running, and nothing has finished unseen.", cancel);
            }

            return Tool.Done;
        }

        try
        {
            await foreach (var _ in changed.Reader.ReadAllAsync(cancel))
            {
                await Tell(scry, acknowledge, output, told, cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Ctrl+C is how following ends.
        }

        return Tool.Done;
    }

    // Each command once as it is first listed, and again when how it stands changes.
    static async Task Tell(ScryClient scry, bool acknowledge, TextWriter output, Dictionary<Guid, ScryCommandStatus> told, Cancel cancel)
    {
        List<Guid> finished = [];
        foreach (var item in scry.PendingWork.Items)
        {
            // An entry that arrived already finished is listed first and marked finished a moment
            // after, so how it ended is read from its outcome wherever that is in hand.
            var status = item.Completion.IsCompletedSuccessfully ? item.Completion.Result.Status : item.Status;
            if (told.TryGetValue(item.Id, out var before) &&
                before == status)
            {
                continue;
            }

            told[item.Id] = status;
            await output.WriteLineAsync(Line(item, status), cancel);
            if (status != ScryCommandStatus.Pending)
            {
                finished.Add(item.Id);
            }
        }

        await output.FlushAsync(cancel);
        if (acknowledge &&
            finished.Count > 0)
        {
            // Said to the server, which then tells no window of this caller's about them again.
            await scry.AcknowledgeAsync(finished, cancel);
        }
    }

    static string Line(ScryPendingCommand item, ScryCommandStatus status)
    {
        var standing = status switch
        {
            ScryCommandStatus.Pending => "running",
            ScryCommandStatus.Completed => "done",
            ScryCommandStatus.Failed => "failed",
            _ => "unknown"
        };
        var line = $"{standing,-8} {item.Label}";
        if (status == ScryCommandStatus.Failed &&
            item.Error is { } error)
        {
            line += $": {error}";
        }

        return item.SentElsewhere ? line + "  (sent from elsewhere)" : line;
    }
}
