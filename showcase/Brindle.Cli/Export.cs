/// <summary>
/// The board, as CSV. The staff app's query and its filter, read from the streaming endpoint: the
/// server writes rows as the database yields them and the tool writes each as it arrives, so a
/// board of any length is held in memory by neither.
/// </summary>
static class Export
{
    public static async Task<int> Run(ToolSession session, Arguments arguments, ToolEnvironment environment, Cancel cancel)
    {
        var filter = new BoardFilter(
            arguments["text"] ?? "",
            arguments.Choice("stage", Stage.Open),
            arguments["loss"] is null ? null : arguments.Choice<LossType>("loss", default),
            Channel: arguments["channel"] is null ? null : arguments.Choice<Channel>("channel", default));

        if (arguments["out"] is not { } path)
        {
            var written = await Write(session, filter, environment.Output, cancel);
            await environment.Error.WriteLineAsync(Counted(written), cancel);
            return Tool.Done;
        }

        // Written beside the file and moved over it at the end, so a run that is stopped, or that
        // the server ends, leaves no file that looks whole and is not.
        var partial = path + ".partial";
        try
        {
            int count;
            await using (var file = new StreamWriter(partial, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                count = await Write(session, filter, file, cancel);
            }

            File.Move(partial, path, overwrite: true);

            // The file is whole and in its place, which is said even to somebody who has just pressed Ctrl+C.
            // ReSharper disable once MethodSupportsCancellation
            await environment.Output.WriteLineAsync($"{Counted(count)} to {path}");
            return Tool.Done;
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
    }

    static string Counted(int count) =>
        count == 1 ? "1 claim written" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} claims written";

    // begin-snippet: brindleCliExport
    static async Task<int> Write(ToolSession session, BoardFilter filter, TextWriter writer, Cancel cancel)
    {
        await writer.WriteLineAsync("Number,Summary,Loss,Status,Customer,Adjuster,Region,Lodged,Due,Claimed", cancel);
        var count = 0;

        // The same named query the workboard pages through, ended in a stream in place of a page.
        // Cancelling stops reading, which closes the response, which stops the server's query.
        await foreach (var row in session.Query.Board(filter).ToAsyncEnumerable(cancel))
        {
            await writer.WriteLineAsync(
                Csv.Line(
                    row.Number,
                    row.Summary,
                    row.LossType.ToString(),
                    row.Status.ToString(),
                    row.Customer,
                    row.Adjuster,
                    row.Region,
                    Csv.Moment(row.LodgedAt),
                    Csv.Moment(row.DueAt),
                    row.ClaimedAmount?.ToString(CultureInfo.InvariantCulture)),
                cancel);
            count++;
        }

        return count;
    }
    // end-snippet
}

/// <summary>CSV as a spreadsheet reads it, written so that nothing a customer typed is taken for a formula.</summary>
static class Csv
{
    public static string Line(params string?[] cells) =>
        string.Join(',', cells.Select(Cell));

    public static string Moment(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // begin-snippet: brindleCliCsv
    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        // A summary is whatever a customer wrote. One that starts as a formula does is run by the
        // spreadsheet that opens the file, so it is written as text: a leading apostrophe.
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") < 0
            ? value
            : $"\"{value.Replace("\"", "\"\"")}\"";
    }
    // end-snippet
}
