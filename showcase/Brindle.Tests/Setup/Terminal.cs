using Brindle.Cli;

/// <summary>What a run of the operations tool came to: its exit code, and what it wrote where.</summary>
public sealed record Ran(int Code, string Output, string Error);

/// <summary>
/// The operations tool, run in this process against a test server: its real entry point, handed the
/// server's handler in place of the network, and writers in place of a console.
/// </summary>
sealed class Terminal(BrindleApp app)
{
    readonly StringWriter output = new();
    readonly StringWriter error = new();
    readonly CancellationTokenSource stopping = new();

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

    /// <summary>Runs the tool to its end.</summary>
    public static async Task<Ran> Run(BrindleApp app, params string[] args)
    {
        var terminal = new Terminal(app);
        var code = await terminal.Start(args).WaitAsync(TimeSpan.FromSeconds(60));
        return new(code, terminal.Output, terminal.error.ToString());
    }

    /// <summary>Starts the tool and leaves it running, for a test that does something while it is.</summary>
    public Task<int> Start(params string[] args) =>
        Tool.Run(
            args,
            new(
                new Locked(output),
                error,
                app.Handler,
                _ => null),
            stopping.Token);

    /// <summary>Ctrl+C.</summary>
    public void Stop() =>
        stopping.Cancel();

    /// <summary>Waits until the tool has written that.</summary>
    public async Task Printed(string text)
    {
        for (var attempt = 0; attempt < 800; attempt++)
        {
            if (Output.Contains(text))
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new($"The tool never wrote '{text}'. It wrote: {Output}{error}");
    }

    // A StringWriter read from one thread while another writes to it. Every write the tool makes
    // comes through here under the lock a read takes.
    sealed class Locked(StringWriter inner) :
        TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            lock (inner)
            {
                inner.Write(value);
            }
        }

        public override void Write(string? value)
        {
            lock (inner)
            {
                inner.Write(value);
            }
        }

        public override Task WriteLineAsync(string? value)
        {
            lock (inner)
            {
                inner.WriteLine(value);
            }

            return Task.CompletedTask;
        }

        public override Task WriteLineAsync()
        {
            lock (inner)
            {
                inner.WriteLine();
            }

            return Task.CompletedTask;
        }

        public override Task FlushAsync() =>
            Task.CompletedTask;
    }
}
