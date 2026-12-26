using System.Diagnostics;

/// <summary>
/// Many callers at once, each doing what a person at the desk does: open the board, open the
/// dashboard, open a claim. It asks through the same named queries the staff app does, so what it
/// loads a deployment with is the application's own traffic and not an imitation of it.
/// </summary>
/// <remarks>
/// A load test. Its figures mean something only on a machine doing nothing else, against a
/// deployment that is not somebody's working one.
/// </remarks>
static class Soak
{
    sealed class Tally(string kind)
    {
        public string Kind { get; } = kind;

        public List<double> Milliseconds { get; } = [];

        public int Errors { get; set; }

        public string? FirstError { get; set; }
    }

    public static async Task<int> Run(Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var url = ToolSession.Address(arguments, environment);
        var (asking, key) = ToolSession.Asking(arguments, environment);
        var clients = arguments.Number("clients", 8);
        var seconds = arguments.Number("seconds", 30);
        var rounds = arguments["rounds"] is null ? (int?)null : arguments.Number("rounds", 1);
        var logins = (asking ?? "priya,marcus,dana,felix")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (logins.Length == 0)
        {
            throw new ToolException("--as is one login or several, with commas between.", Tool.Misused);
        }

        // Every client signs in for itself: a session of its own, as each person at a desk has.
        List<ToolSession> sessions = [];
        try
        {
            for (var index = 0; index < clients; index++)
            {
                sessions.Add(
                    key is null
                        ? await ToolSession.Open(url, logins[index % logins.Length], null, environment, cancel)
                        : await ToolSession.Open(url, null, key, environment, cancel));
            }

            Tally[] tallies = [new("Board"), new("Dashboard"), new("Claim file")];
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            if (rounds is null)
            {
                stopping.CancelAfter(TimeSpan.FromSeconds(seconds));
            }

            var clock = Stopwatch.StartNew();
            await Task.WhenAll(sessions.Select(_ => Work(_, rounds, tallies, stopping.Token)));
            clock.Stop();

            await Report(environment.Output, tallies, clients, clock.Elapsed);
            return tallies.Any(_ => _.Errors > 0) ? Tool.Failed : Tool.Done;
        }
        finally
        {
            foreach (var session in sessions)
            {
                await session.DisposeAsync();
            }
        }
    }

    // begin-snippet: brindleCliSoak
    static async Task Work(ToolSession session, int? rounds, Tally[] tallies, Cancel cancel)
    {
        var claim = 0;
        for (var round = 0; rounds is null || round < rounds; round++)
        {
            if (cancel.IsCancellationRequested)
            {
                return;
            }

            // The workboard's opening batch: a page and a count, in one request.
            await Timed(
                tallies[0],
                async () =>
                {
                    var board = await session.Scry.StartBoard(session.Query, new(), cancel: cancel);
                    if (board.Page.Items.Count > 0)
                    {
                        claim = board.Page.Items[round % board.Page.Items.Count].Id;
                    }
                },
                cancel);

            // The dashboard's ten queries, in one.
            await Timed(
                tallies[1],
                () => session.Scry.ReadDashboard(session.Query, DateTimeOffset.UtcNow, cancel),
                cancel);

            // A claim off the board, as its page reads it.
            if (claim != 0)
            {
                await Timed(
                    tallies[2],
                    () => session.Scry.ReadClaimFile(session.Query, claim, ClaimParts.All, cancel: cancel),
                    cancel);
            }
        }
    }
    // end-snippet

    static async Task Timed(Tally tally, Func<Task> ask, Cancel cancel)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            await ask();
            var took = clock.Elapsed.TotalMilliseconds;
            lock (tally)
            {
                tally.Milliseconds.Add(took);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Time ran out with this one in the air. It is neither counted nor an error.
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException or HttpRequestException)
        {
            lock (tally)
            {
                tally.Errors++;
                tally.FirstError ??= exception.Message;
            }
        }
    }

    static async Task Report(TextWriter output, Tally[] tallies, int clients, TimeSpan elapsed)
    {
        await Table.Write(
            output,
            ["Request", "Answered", "Errors", "Median ms", "95th ms", "Slowest ms"],
            [false, true, true, true, true, true],
            tallies.Select(
                _ =>
                {
                    var sorted = _.Milliseconds.Order().ToList();
                    return new[]
                    {
                        _.Kind,
                        sorted.Count.ToString(CultureInfo.InvariantCulture),
                        _.Errors.ToString(CultureInfo.InvariantCulture),
                        At(sorted, 0.5),
                        At(sorted, 0.95),
                        At(sorted, 1)
                    };
                }));

        var answered = tallies.Sum(_ => _.Milliseconds.Count);
        var rate = elapsed.TotalSeconds > 0 ? answered / elapsed.TotalSeconds : 0;
        await output.WriteLineAsync(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{answered} requests from {clients} clients in {elapsed.TotalSeconds:F1} s, {rate:F1} a second"));
        foreach (var tally in tallies.Where(_ => _.FirstError is not null))
        {
            await output.WriteLineAsync($"{tally.Kind}, first error: {tally.FirstError}");
        }
    }

    static string At(List<double> sorted, double share) =>
        sorted.Count == 0
            ? "-"
            : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(sorted.Count * share) - 1)].ToString("F1", CultureInfo.InvariantCulture);
}
