/// <summary>How a held query is carried.</summary>
enum Over
{
    /// <summary>The hub: one web socket, as the staff app uses.</summary>
    Socket,

    /// <summary>A held HTTP response of server-sent events.</summary>
    Events
}

/// <summary>
/// A live query in a terminal: the staff app's own, printed each time the server sends a new answer.
/// Nothing is polled. The server runs the query again when something it read has changed, and says
/// nothing where the answer came out the same.
/// </summary>
static class Watch
{
    // How much of the board a terminal is shown. The query watches more: a change further down
    // still arrives, and is counted.
    const int shown = 10;

    public static async Task<int> Run(ToolSession session, Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var what = arguments.Bare(0);
        if (what is not ("workload" or "board"))
        {
            throw new ToolException($"'watch' follows workload or board, and '{what}' is neither.", Tool.Misused);
        }

        var over = arguments.Choice("over", Over.Socket);
        var limit = arguments["answers"] is null ? int.MaxValue : arguments.Number("answers", 1);

        // begin-snippet: brindleCliWatch
        // Over the hub the generated types are backed by a client whose every call is a hub
        // invocation. The query is written once and neither knows nor says which carries it.
        await using var hub = over == Over.Socket ? await session.OpenHub(cancel) : null;
        var query = hub?.Query ?? session.Query;

        var answers = 0;
        try
        {
            if (what == "workload")
            {
                await foreach (var regions in query.WorkloadNow().WithCancellation(cancel))
                {
                    await Workload(environment.Output, ++answers, regions);
                    if (answers == limit)
                    {
                        break;
                    }
                }
            }
            else
            {
                await foreach (var rows in query.BoardNow(new()).WithCancellation(cancel))
                {
                    await Board(environment.Output, ++answers, rows);
                    if (answers == limit)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Ctrl+C is how a watch ends. Leaving the loop closes the held query.
        }
        // end-snippet

        return Tool.Done;
    }

    static async Task Workload(TextWriter output, int answer, IReadOnlyList<RegionLoad> regions)
    {
        await output.WriteLineAsync($"-- answer {answer}");
        await Table.Write(
            output,
            ["Region", "Open", "Unassigned", "Reserve"],
            [false, true, true, true],
            regions.Select(
                _ => new[]
                {
                    _.Region,
                    _.Open.ToString(CultureInfo.InvariantCulture),
                    _.Unassigned.ToString(CultureInfo.InvariantCulture),
                    _.Reserve.ToString("N0", CultureInfo.InvariantCulture)
                }));
        await output.FlushAsync();
    }

    static async Task Board(TextWriter output, int answer, IReadOnlyList<WorkboardRow> rows)
    {
        await output.WriteLineAsync($"-- answer {answer}");
        await Table.Write(
            output,
            ["Claim", "Due", "Status", "Adjuster", "What happened"],
            [false, false, false, false, false],
            rows
                .Take(shown)
                .Select(
                    _ => new[]
                    {
                        _.Number,
                        _.DueAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        _.Status.ToString(),
                        _.Adjuster ?? "-",
                        _.Summary
                    }));
        if (rows.Count > shown)
        {
            await output.WriteLineAsync($"   and {rows.Count - shown} more due after these");
        }

        await output.FlushAsync();
    }
}

/// <summary>Columns of text, each as wide as its widest cell.</summary>
static class Table
{
    public static async Task Write(TextWriter output, string[] headings, bool[] right, IEnumerable<string[]> rows)
    {
        List<string[]> lines = [headings, .. rows];
        var widths = headings
            .Select((_, column) => lines.Max(line => line[column].Length))
            .ToArray();
        foreach (var line in lines)
        {
            var cells = line.Select(
                (_, column) => right[column] ? _.PadLeft(widths[column]) : _.PadRight(widths[column]));
            await output.WriteLineAsync(("   " + string.Join("  ", cells)).TrimEnd());
        }
    }
}
