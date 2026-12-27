# The operations tool

`brindle` is Brindle from a terminal, for the people who run it: a third front end over the same API. It references `Brindle.Client`, so it asks with the generated types and the named queries the staff app asks with, and it holds no connection string. What it reads is what its caller may.

```
dotnet run --project showcase/Brindle.Cli -- whoami --as priya
```

```
Priya Nair (priya)
  Claims adjuster, North
  at http://localhost:5400/
  answered by node-a
```

| Command | What it does | What of Scry it uses |
| --- | --- | --- |
| `whoami` | Says who is asking and which node answered | |
| `export` | Writes the board as CSV | A streamed query |
| `watch workload`, `watch board` | Prints a query's answer each time it changes | A live query, over the hub or over events |
| `mailbox` | Lists slow work the caller sent, from anywhere | The command mailbox |
| `screen <claim>` | Sends a claim for fraud screening and waits for the worker | A capability read as a member, and a carried command |
| `soak` | Many callers asking at once | The app's own batches, under load |

Every command takes `--url` (the gateway; `http://localhost:5400` otherwise) and either `--as <login>` or `--key <agent key>`. Each can be left in the environment instead: `BRINDLE_URL`, `BRINDLE_AS`, `BRINDLE_KEY`.


## Who is asking

A person signs in and is given a cookie, which the tool keeps for as long as it runs. An agent presents the key it was issued and asks as the person it works for, as [an agent over MCP](agents-and-explorer.md) does.

<!-- snippet: brindleCliSession -->
<a id='snippet-brindleCliSession'></a>
```cs
public static async Task<ToolSession> Open(Uri url, string? login, string? key, ToolEnvironment environment, Cancel cancel)
{
    if (key is null &&
        login is null)
    {
        throw new ToolException("Say who is asking: --as <login>, or --key <agent key>.", Tool.Misused);
    }

    var transport = environment.Handler?.Invoke() ??
                    new SocketsHttpHandler
                    {
                        UseCookies = false
                    };

    // A person's sign-in is a cookie, which this keeps and sends back. An agent has a key and
    // no cookie, and the server takes the key where a request carries one.
    var cookies = key is null ? new Cookies(transport) : null;
    var http = new HttpClient(cookies ?? transport)
    {
        BaseAddress = url
    };
    if (key is not null)
    {
        http.DefaultRequestHeaders.Authorization = new("Bearer", key);
    }

    try
    {
        var (who, node) = key is null
            ? await SignIn(http, login!, cancel)
            : await Current(http, cancel);
        return new(url, http, who, node, cookies, key);
    }
    catch
    {
        http.Dispose();
        throw;
    }
}
```
<sup><a href='/showcase/Brindle.Cli/ToolSession.cs#L75-L115' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliSession' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

From there the tool holds what the staff app holds: an HTTP client, Scry's client over it, and the generated entry point. The whole tool is a function of its arguments and where it writes, which is how the tests run it.

<!-- snippet: brindleCliRun -->
<a id='snippet-brindleCliRun'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Tool.cs#L71-L133' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliRun' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It ends with 0 when it did what was asked, 1 when the server refused or the thing asked for is not there, and 2 when the command line made no sense and nothing was sent.


## Export

```
brindle export --as marcus --stage all --out claims.csv
```

The board's own query and filter, ended in a stream in place of a page.

<!-- snippet: brindleCliExport -->
<a id='snippet-brindleCliExport'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Export.cs#L51-L79' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliExport' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server writes rows as the database yields them and the tool writes each as it arrives, so neither holds a board of any length in memory. Ctrl+C stops the reading, which closes the response, which stops the server's query. A file is written beside its name and moved over it at the end, so a run that was stopped or refused leaves no file that looks whole.

The rows are the caller's. The same command line run as an adjuster and as a supervisor writes two different files, and `--stage archived` is refused for anyone without the capability to read the archive.

<!-- snippet: brindleCliExportTest -->
<a id='snippet-brindleCliExportTest'></a>
```cs
[Test]
public async Task TheBoardIsExportedAsItsCallerReadsIt()
{
    var app = await SharedApp.Instance;

    // Two desks, one command line. Each file is the rows that desk's policies leave it.
    var adjuster = await Terminal.Run(app, "export", "--as", "priya", "--loss", "Storm");
    var supervisor = await Terminal.Run(app, "export", "--as", "marcus", "--loss", "Storm");

    await Assert.That(adjuster.Code).IsEqualTo(Tool.Done);
    var hers = adjuster.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    var theirs = supervisor.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    await Assert.That(hers.Length).IsGreaterThan(1);
    await Assert.That(theirs.Length).IsGreaterThan(hers.Length);
    await Assert.That(theirs).Contains(hers[1]);
    await Verify(adjuster.Output);
}
```
<sup><a href='/showcase/Brindle.Tests/Cli/ToolTests.cs#L75-L93' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliExportTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A claim's summary is whatever a customer typed, and a spreadsheet runs a cell that starts as a formula does. Those are written as text.

<!-- snippet: brindleCliCsv -->
<a id='snippet-brindleCliCsv'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Export.cs#L91-L110' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliCsv' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Watch

```
brindle watch workload --as marcus
```

The dashboard's live query, printed each time the server sends a new answer. Nothing is polled: the server runs the query again when something it read has changed, and sends nothing where the answer came out the same.

<!-- snippet: brindleCliWatch -->
<a id='snippet-brindleCliWatch'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Watch.cs#L33-L69' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliWatch' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

By default it is carried over the hub, as the staff app's are: one web socket, opened without negotiation for the reason [the staff app's is](live.md), with the sign-in's cookie or the agent's key on the opening request.

<!-- snippet: brindleCliHub -->
<a id='snippet-brindleCliHub'></a>
```cs
public async Task<Hub> OpenHub(Cancel cancel)
{
    var connection = new HubConnectionBuilder()
        .WithUrl(
            new Uri(Url, Routes.Hub.TrimStart('/')),
            _ =>
            {
                // No negotiation: behind the gateway it could be answered by one node and the
                // socket opened on another.
                _.SkipNegotiation = true;
                _.Transports = HttpTransportType.WebSockets;
                if (key is not null)
                {
                    _.Headers["Authorization"] = $"Bearer {key}";
                }

                if (cookies is not null)
                {
                    _.Cookies = cookies.Held;
                }
            })
        .Build();
    try
    {
        await connection.StartAsync(cancel);
    }
    catch
    {
        await connection.DisposeAsync();
        throw;
    }

    var scry = ScrySignalRClient.Create(connection);
    return new(connection, scry, new(scry));
}
```
<sup><a href='/showcase/Brindle.Cli/ToolSession.cs#L153-L189' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliHub' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`--over events` holds an HTTP response open instead. The query is the same object either way.

<!-- snippet: brindleCliWatchTest -->
<a id='snippet-brindleCliWatchTest'></a>
```cs
[Test]
public async Task AWatchPrintsAgainWhenTheAnswerChanges()
{
    var app = await tool.Value;
    var hers = Seeded.OpenClaimOf(app, "harriet", except: Stories.Roof(app));

    // Held open over server-sent events: a test server has no socket to open.
    var terminal = new Terminal(app);
    var watching = terminal.Start("watch", "workload", "--as", "marcus", "--over", "events", "--answers", "2");
    await terminal.Printed("-- answer 1");

    // One fewer open claim in a region, by a command from somebody else.
    var customer = await app.As("harriet");
    await customer.Query.Commands.WithdrawClaim(new() {Id = hers, Reason = "Found the bicycle in the shed."});

    var code = await watching.WaitAsync(patience);
    await Assert.That(code).IsEqualTo(Tool.Done);
    await Assert.That(terminal.Output).Contains("-- answer 2");
}
```
<sup><a href='/showcase/Brindle.Tests/Cli/ToolTests.cs#L152-L172' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliWatchTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Against real processes the watch is over the socket, through the gateway, and the change is made on whichever node the gateway picks.

<!-- snippet: brindleCliSocketTest -->
<a id='snippet-brindleCliSocketTest'></a>
```cs
[Test]
public async Task AWatchOverTheHubIsToldOfAChangeMadeThroughTheGateway()
{
    // Over the hub, which is the default: one web socket through the gateway to one node.
    using var tool = Run("watch", "workload", "--as", "marcus", "--answers", "2");
    await tool.Printed("-- answer 1");

    // A customer withdraws a claim, on whichever node the gateway sends her to. The node holding
    // the socket hears of it from the database, runs the query again, and sends what it came to.
    var customer = await Topology.As("harriet");
    var hers = (await customer.Query.Claim.Where(_ => _.CanWithdrawClaim).OrderBy(_ => _.Id).Select(_ => new {_.Id}).FirstAsync())!.Id;
    var withdrawn = await customer.Query.Commands.WithdrawClaim(new() {Id = hers, Reason = "Found the bicycle in the shed."});
    await Assert.That(withdrawn.Status).IsEqualTo(ScryCommandStatus.Completed);

    await Assert.That(await tool.Exit()).IsEqualTo(0);
    await Assert.That(tool.Output).Contains("-- answer 2");
}
```
<sup><a href='/showcase/Brindle.IntegrationTests/Topology/ToolTests.cs#L39-L57' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliSocketTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A watch does not reconnect. A node that leaves ends it with the reason, and running it again goes to a node that is there.


## Mailbox

```
brindle mailbox --as felix
```

```
running  Send payment 27 to the bank  (sent from elsewhere)
```

[The mailbox](messaging.md) is kept by the server for each caller, so the tool lists work sent from a browser and a browser lists work the tool sent. `--follow` keeps listing as things change.

<!-- snippet: brindleCliMailbox -->
<a id='snippet-brindleCliMailbox'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Mailbox.cs#L16-L28' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliMailbox' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Looking does not count as seeing. An outcome stays in the mailbox until one of its caller's clients says it arrived, and a terminal that listed it should not take it from the window waiting to show it. `--acknowledge` says so for everything listed as finished.

<!-- snippet: brindleCliMailboxTest -->
<a id='snippet-brindleCliMailboxTest'></a>
```cs
[Test]
public async Task WorkSentFromADeskIsListedInATerminalAndStaysForTheDesk()
{
    var app = await tool.Value;
    var payment = Seeded.ProposedPayment(app, Stories.Kitchen(app));
    var supervisor = await app.As("marcus");
    var approved = await supervisor.Query.Commands.ApprovePayment(new() {Id = payment});
    await Assert.That(approved.Error).IsNull();

    // Felix sends a payment to the bank from a window that has not yet shown how it ended.
    var finance = await app.As("felix");
    finance.Scry.CommandWait = TimeSpan.FromMilliseconds(50);
    finance.Scry.AcknowledgeOutcomes = false;
    var outcome = await finance.Query.Commands.IssuePayment(new() {Id = payment});
    await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);

    // His terminal lists it while the worker has it, worded as the window words it.
    // The client stopped waiting before the server did, and the mailbox lists the command from
    // the moment the server answers that it is pending.
    var during = await Terminal.Run(app, "mailbox", "--as", "felix");
    for (var attempt = 0; attempt < 40 && !during.Output.Contains("running  "); attempt++)
    {
        await Task.Delay(25);
        during = await Terminal.Run(app, "mailbox", "--as", "felix");
    }

    await Assert.That(during.Output).Contains($"running  Send payment {payment} to the bank  (sent from elsewhere)");

    // And once it is done, for as long as nobody has said they saw it. Looking twice changes nothing.
    await outcome.Completion;
    var after = await Terminal.Run(app, "mailbox", "--as", "felix");
    var again = await Terminal.Run(app, "mailbox", "--as", "felix");
    await Assert.That(after.Output).Contains($"done     Send payment {payment} to the bank  (sent from elsewhere)");
    await Assert.That(again.Output).IsEqualTo(after.Output);

    // Acknowledged, it is nobody's to be told again.
    await Terminal.Run(app, "mailbox", "--as", "felix", "--acknowledge");
    var cleared = await Terminal.Run(app, "mailbox", "--as", "felix");
    await Assert.That(cleared.Output).Contains("Nothing is running, and nothing has finished unseen.");
}
```
<sup><a href='/showcase/Brindle.Tests/Cli/ToolTests.cs#L219-L260' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliMailboxTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Each line is worded by `Labels` in `Brindle.Client`, which the staff app words its own panel with.

<!-- snippet: brindleLabels -->
<a id='snippet-brindleLabels'></a>
```cs
public static ScryCommandLabels AddBrindle(this ScryCommandLabels labels) =>
    labels
        .Add<IssuePayment>(_ => $"Send payment {_.Id} to the bank")
        .Add<ScreenClaim>(_ => $"Screen claim {_.Id} for fraud")
        .Add<ReassignClaims>(_ => "Move an adjuster's claims");
```
<sup><a href='/showcase/Brindle.Client/Labels.cs#L9-L15' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleLabels' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Screen

```
brindle screen BR-2026-000041 --as dana
```

Fraud screening is one of the three commands [the worker carries out](messaging.md). The tool finds the claim by its number, asks in the same query whether this caller may screen it, sends the command, and waits for the worker.

<!-- snippet: brindleCliScreen -->
<a id='snippet-brindleCliScreen'></a>
```cs
// The claim by the number a person knows it by, with whether this caller may send the
// command for this row and the server's reason where not. One query: the capability is a
// member like any other, decided by the same policy that would refuse the command.
var claim = await query
    .Claim
    .Where(_ => _.Number == number)
    .Select(_ => new Found(_.Id, _.Summary, _.CanScreenClaim, _.WhyNotScreenClaim))
    .FirstOrDefaultAsync(cancel);
if (claim is null)
{
    // Not there, and there but not this caller's to read, are one answer.
    throw new ToolException($"There is no claim {number} that {session.Who.Name} may read.");
}

if (!claim.May)
{
    throw new ToolException($"{number} cannot be screened: {claim.WhyNot ?? "that is not this caller's to ask for."}");
}

if (arguments.Has("no-wait"))
{
    // No time at all for the worker: the answer is that it was accepted.
    session.Scry.CommandWait = TimeSpan.Zero;
}

var outcome = await query.Commands.ScreenClaim(new() {Id = claim.Id}, cancel);
if (outcome.Status == ScryCommandStatus.Pending)
{
    if (arguments.Has("no-wait"))
    {
        await output.WriteLineAsync($"Accepted: {number}, {claim.Summary}", cancel);
        await output.WriteLineAsync("The worker has it. 'brindle mailbox' says how it ended.", cancel);
        return Tool.Done;
    }

    await environment.Error.WriteLineAsync("Accepted, and with the worker.", cancel);

    // The same outcome, whenever it comes. It never faults: a failure is a status.
    outcome = await outcome.Completion.WaitAsync(cancel);
}
```
<sup><a href='/showcase/Brindle.Cli/Screen.cs#L15-L56' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliScreen' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Someone who may not is told the server's reason and nothing is sent. Someone who cannot read the claim is told there is no such claim. `--no-wait` answers once the command is accepted and leaves its ending to `brindle mailbox`.

<!-- snippet: brindleCliScreenTest -->
<a id='snippet-brindleCliScreenTest'></a>
```cs
[Test]
public async Task AClaimIsSentForScreeningAndTheToolWaitsForTheWorker()
{
    var app = await tool.Value;
    var number = Stories.Number(app, Stories.Burglary(app));

    var ran = await Terminal.Run(app, "screen", number, "--as", "dana");

    await Assert.That(ran.Code).IsEqualTo(Tool.Done);
    await Assert.That(ran.Output).Contains($"Screened: {number}, Jewellery and laptop stolen while away");
    await Assert.That(ran.Output).Contains(" of 100.");
}
```
<sup><a href='/showcase/Brindle.Tests/Cli/ToolTests.cs#L186-L199' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliScreenTest' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Soak

```
brindle soak --clients 16 --seconds 60 --as priya,marcus,dana,felix
```

Many callers at once, each signed in for itself, each doing what a person at a desk does: the board, the dashboard, a claim.

<!-- snippet: brindleCliSoak -->
<a id='snippet-brindleCliSoak'></a>
```cs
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
```
<sup><a href='/showcase/Brindle.Cli/Soak.cs#L72-L112' title='Snippet source file'>snippet source</a> | <a href='#snippet-brindleCliSoak' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It asks through the named queries the pages use, so what it loads a deployment with is the application's own requests: the workboard's batch, the dashboard's ten queries in one, a claim's file. It prints how many of each were answered, how many failed, and the median, 95th percentile and slowest time for each.

It is a load test. Its figures mean something only from a machine doing nothing else, against a deployment that is nobody's working one. The tests run it for a fixed, small number of rounds (`--rounds`) to say that it works, and look at none of its timings.


## Tests

`Brindle.Tests` runs the tool's entry point in the test process, handed the test server's handler in place of the network and writers in place of a console. `Brindle.IntegrationTests` runs the built `brindle` as a process against the gateway, two nodes and a worker.
