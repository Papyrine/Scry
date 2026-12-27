namespace Brindle.Cli;

/// <summary>Where the tool writes, and how it reaches a server.</summary>
/// <param name="Output">What was asked for: rows, tables, a file's name.</param>
/// <param name="Error">What went wrong, and anything said while rows are going to <paramref name="Output"/>.</param>
/// <param name="Handler">
/// What carries a request, in place of the network: a test hands the tool a server in its own process.
/// </param>
/// <param name="Variable">Reads an environment variable. A test gives its own.</param>
public sealed record ToolEnvironment(
    TextWriter Output,
    TextWriter Error,
    Func<HttpMessageHandler>? Handler = null,
    Func<string, string?>? Variable = null)
{
    public string? Read(string name) =>
        Variable is null ? Environment.GetEnvironmentVariable(name) : Variable(name);
}

/// <summary>The operations tool, as something to call: what <c>Program</c> runs, and what a test does.</summary>
public static class Tool
{
    /// <summary>Everything went as asked.</summary>
    public const int Done = 0;

    /// <summary>The server refused, or what was asked for is not there.</summary>
    public const int Failed = 1;

    /// <summary>The command line made no sense, and nothing was sent.</summary>
    public const int Misused = 2;

    public const string Usage =
        """
        brindle <command> [options]

        Commands
          whoami                    Who the tool is asking as, and which node answered.
          export                    Every claim the caller may read, as CSV, streamed row by row.
              --stage <stage>         open (the default), closed, all or archived
              --loss <type>           Storm, Fire, Theft, Collision, Water or Liability
              --channel <how>         Phone, Portal or Broker
              --text <text>           in the number, the summary or the customer's name
              --out <file>            a file to write, in place of the terminal
          watch <what>              A live query, printed each time its answer changes.
              workload                each region's open claims
              board                   the claims promised soonest
              --over <transport>      socket (the default: the hub) or events (a held response)
              --answers <count>       stop after this many answers
          mailbox                   Work this caller sent that is running, or done and not yet seen.
              --follow                keep listing as it changes
              --acknowledge           tell the server what was listed as finished has been seen
          screen <claim number>     Sends a claim for fraud screening, which the worker carries out.
              --no-wait               answer once it is accepted, and leave it to the mailbox
          soak                      Many callers at once, for a while. A load test: run it on purpose.
              --clients <count>       callers asking at once (8)
              --seconds <count>       how long to keep asking (30)
              --rounds <count>        or: this many rounds each, however long they take
              --as <logins>           who they sign in as, in turn (priya,marcus,dana,felix)

        Options for every command
          --url <address>           The gateway. Or BRINDLE_URL. http://localhost:5400 otherwise.
          --as <login>              Sign in as a person: priya, marcus, dana, felix, olive, sam.
                                    Or BRINDLE_AS.
          --key <agent key>         Ask with an agent's key in place of a sign-in. Or BRINDLE_KEY.
        """;

    // What the tool says of itself it says whether or not it was stopped, so none of it takes the token.
    // "Stopped." is written once the token is cancelled, and so is the notice of an older build after a
    // watch, which Ctrl+C is the ordinary end of.
    // ReSharper disable MethodSupportsCancellation
    // begin-snippet: brindleCliRun
    public static async Task<int> Run(string[] args, ToolEnvironment environment, Cancel cancel = default)
    {
        if (!Arguments.TryParse(args, out var arguments, out var wrong))
        {
            await environment.Error.WriteLineAsync(wrong);
            await environment.Error.WriteLineAsync("'brindle help' lists the commands and their options.");
            return Misused;
        }

        if (arguments.Command is "help")
        {
            await environment.Output.WriteLineAsync(Usage);
            return Done;
        }

        try
        {
            if (arguments.Command is "soak")
            {
                // Many callers, each signing in for itself.
                return await Soak.Run(arguments, environment, cancel);
            }

            await using var session = await ToolSession.Open(arguments, environment, cancel);
            var code = arguments.Command switch
            {
                "whoami" => await WhoAmI.Run(session, environment),
                "export" => await Export.Run(session, arguments, environment, cancel),
                "watch" => await Watch.Run(session, arguments, environment, cancel),
                "mailbox" => await Mailbox.Run(session, arguments, environment, cancel),
                _ => await Screen.Run(session, arguments, environment, cancel)
            };

            // Every answer carries the server's stamp of its model. One that is not this build's
            // means the server has been deployed since: said once, and apart from what was asked for.
            if (code == Done &&
                session.Scry.SchemaStale)
            {
                await environment.Error.WriteLineAsync(
                    "This build of brindle is older than the server it asked. It still works; update it when convenient.");
            }

            return code;
        }
        catch (ToolException exception)
        {
            await environment.Error.WriteLineAsync(exception.Message);
            return exception.Code;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await environment.Error.WriteLineAsync("Stopped.");
            return Failed;
        }
        catch (Exception exception) when (exception is ScryRequestException or ScryPermissionException or HttpRequestException)
        {
            // The server's own words. A refusal names what it would not do, and nothing inside it.
            await environment.Error.WriteLineAsync(exception.Message);
            return Failed;
        }
    }
    // end-snippet
    // ReSharper restore MethodSupportsCancellation
}
