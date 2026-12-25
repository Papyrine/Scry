/// <summary>
/// The operations tool as it is run: the built <c>brindle</c> in a process of its own, against the
/// gateway, with two API nodes and a worker behind it. A topology of its own, since it writes.
/// </summary>
[NotInParallel(nameof(ToolTests))]
public class ToolTests
{
    [ClassDataSource<Topology>(Shared = SharedType.PerClass)]
    public required Topology Topology { get; init; }

    static readonly TimeSpan patience = TimeSpan.FromSeconds(90);

    [Test]
    public async Task ItSignsInThroughTheGatewayAndSaysWhichNodeAnswered()
    {
        using var tool = Run("whoami", "--as", "priya");

        await Assert.That(await tool.Exit()).IsEqualTo(0);
        await Assert.That(tool.Output).Contains("Priya Nair (priya)");
        await Assert.That(tool.Output.Contains("answered by node-a") || tool.Output.Contains("answered by node-b")).IsTrue();
    }

    [Test]
    public async Task AnAgentsKeyExportsWhatItsPersonMayRead()
    {
        using var tool = Run("export", "--key", Topology.AgentKey, "--stage", "all");

        await Assert.That(await tool.Exit()).IsEqualTo(0);
        var lines = tool.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        await Assert.That(lines[0]).IsEqualTo("Number,Summary,Loss,Status,Customer,Adjuster,Region,Lodged,Due,Claimed");

        // Every claim the fraud desk reads, which is more than a page of the board holds.
        var dana = await Topology.As("dana");
        var count = await dana.Query.Matching(new(Stage: Stage.All)).CountAsync();
        await Assert.That(lines.Length - 1).IsEqualTo(count);
        await Assert.That(count).IsGreaterThan(WorkboardQueries.PageSize);
    }

    // begin-snippet: brindleCliSocketTest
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
    // end-snippet

    [Test]
    public async Task AClaimIsScreenedByTheWorkerWhileTheToolWaits()
    {
        var dana = await Topology.As("dana");
        var claim = (await dana.Query.Claim.Where(_ => _.CanScreenClaim).OrderBy(_ => _.Id).Select(_ => new {_.Number}).FirstAsync())!;

        using var tool = Run("screen", claim.Number, "--as", "dana");

        await Assert.That(await tool.Exit()).IsEqualTo(0);
        await Assert.That(tool.Output).Contains($"Screened: {claim.Number}, ");
        await Assert.That(tool.Output).Contains(" of 100.");
    }

    Running Run(params string[] args) =>
        new([Builds.Dll("Brindle.Cli", "brindle"), .. args, "--url", Topology.Url], patience);

    /// <summary>The tool, running: what it has written so far, and how it ended.</summary>
    sealed class Running :
        IDisposable
    {
        readonly Process process;
        readonly StringBuilder output = new();
        readonly StringBuilder error = new();
        readonly TimeSpan patience;

        public Running(string[] arguments, TimeSpan patience)
        {
            this.patience = patience;
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            // Nothing of the machine's own decides who the tool asks as.
            start.Environment.Remove("BRINDLE_URL");
            start.Environment.Remove("BRINDLE_AS");
            start.Environment.Remove("BRINDLE_KEY");
            process = Process.Start(start)!;
            process.OutputDataReceived += (_, line) => Append(output, line.Data);
            process.ErrorDataReceived += (_, line) => Append(error, line.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        static void Append(StringBuilder builder, string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (builder)
            {
                builder.AppendLine(line);
            }
        }

        public string Output
        {
            get
            {
                lock (output)
                {
                    return output.ToString();
                }
            }
        }

        string Error
        {
            get
            {
                lock (error)
                {
                    return error.ToString();
                }
            }
        }

        public async Task Printed(string text)
        {
            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < patience)
            {
                if (Output.Contains(text))
                {
                    return;
                }

                if (process.HasExited)
                {
                    break;
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"The tool never wrote '{text}'. It wrote: {Output}{Error}");
        }

        public async Task<int> Exit()
        {
            using var limit = new CancellationTokenSource(patience);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"The tool did not end. It wrote: {Output}{Error}");
            }

            if (process.ExitCode != 0)
            {
                throw new($"The tool ended with {process.ExitCode}. It wrote: {Output}{Error}");
            }

            return process.ExitCode;
        }

        public void Dispose()
        {
            // This process and no other: never the tree.
            if (!process.HasExited)
            {
                process.Kill();
            }

            process.Dispose();
        }
    }
}
