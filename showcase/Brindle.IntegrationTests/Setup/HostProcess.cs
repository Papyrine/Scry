/// <summary>
/// One of Brindle's hosts running as its own process: the DLL the build wrote, started the way a
/// deployment starts it, from its own folder and configured through its environment.
/// </summary>
public sealed class HostProcess :
    IAsyncDisposable
{
    // The last of what the process wrote, kept for the message of a failure. A host that will not
    // start has usually said why.
    const int kept = 1000;

    static readonly HttpClient probe = new()
    {
        Timeout = TimeSpan.FromSeconds(2)
    };

    readonly ProcessStartInfo start;
    readonly string health;
    readonly ConcurrentQueue<(DateTimeOffset At, string Line)> output = new();
    Process? process;

    HostProcess(string project, string url, string health, ProcessStartInfo start)
    {
        Project = project;
        Url = url;
        this.health = health;
        this.start = start;
    }

    /// <summary>The project this is the build of.</summary>
    public string Project { get; }

    /// <summary>The origin it listens on, with no trailing slash.</summary>
    public string Url { get; }

    public bool Running => process is {HasExited: false};

    /// <summary>What the process has written, most recent last.</summary>
    public string Output => OutputSince(DateTimeOffset.MinValue);

    /// <summary>What the process has written from that moment on, most recent last.</summary>
    public string OutputSince(DateTimeOffset moment) =>
        string.Join(Environment.NewLine, output.Where(_ => _.At >= moment).Select(_ => _.Line));

    /// <summary>Starts a web host on a free port and waits until it answers its health address.</summary>
    /// <param name="settings">Configuration, keyed as in appsettings: <c>Gateway:Api</c>.</param>
    public static async Task<HostProcess> Start(string project, string health, IReadOnlyDictionary<string, string?> settings)
    {
        var url = $"http://127.0.0.1:{FreePort()}";
        var start = StartInfo(project, settings);
        start.Environment["ASPNETCORE_URLS"] = url;

        var host = new HostProcess(project, url, health, start);
        await host.Start();
        return host;
    }

    /// <summary>Runs a host that does its work and exits, and waits for it to.</summary>
    public static async Task<(int ExitCode, string Output)> Run(string project, IReadOnlyDictionary<string, string?> settings)
    {
        var host = new HostProcess(project, "", "", StartInfo(project, settings));
        var process = host.Launch();
        using var patience = new CancelSource(TimeSpan.FromMinutes(3));
        await process.WaitForExitAsync(patience.Token);

        // The exit is seen before the last lines are read. This waits for them.
        // ReSharper disable once MethodHasAsyncOverloadWithCancellation
        process.WaitForExit();
        return (process.ExitCode, host.Output);
    }

    /// <summary>
    /// Starts the process again where it was stopped, on the same port and with the same settings:
    /// a node that restarted.
    /// </summary>
    public async Task Start()
    {
        var launched = Launch();

        // Generous, because the first host to start may be the one that wakes the database.
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMinutes(2))
        {
            if (launched.HasExited)
            {
                throw new InvalidOperationException($"{Project} exited with code {launched.ExitCode} before it was ready.{Environment.NewLine}{Output}");
            }

            try
            {
                using var response = await probe.GetAsync(Url + health);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                // Not listening yet.
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"{Project} was not ready at {Url}{health} within two minutes.{Environment.NewLine}{Output}");
    }

    /// <summary>Ends the process abruptly, as a node that crashed or was taken away ends.</summary>
    // begin-snippet: brindleStopHost
    public Task Stop()
    {
        if (process is not {HasExited: false} running)
        {
            return Task.CompletedTask;
        }

        // The process alone, and never what it started. LocalDB runs an instance's engine as a child
        // of whichever process first asked for it: ending that process's tree ends the database under
        // every other host still using it.
        running.Kill();
        return running.WaitForExitAsync();
    }
    // end-snippet

    public async ValueTask DisposeAsync()
    {
        await Stop();
        process?.Dispose();
    }

    Process Launch()
    {
        process?.Dispose();
        process = new()
        {
            StartInfo = start
        };
        process.OutputDataReceived += (_, line) => Keep(line.Data);
        process.ErrorDataReceived += (_, line) => Keep(line.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    void Keep(string? line)
    {
        if (line is null)
        {
            return;
        }

        output.Enqueue((DateTimeOffset.UtcNow, line));
        while (output.Count > kept)
        {
            output.TryDequeue(out _);
        }
    }

    static ProcessStartInfo StartInfo(string project, IReadOnlyDictionary<string, string?> settings)
    {
        var dll = Builds.Dll(project);
        var start = new ProcessStartInfo("dotnet")
        {
            // Its own folder, where its appsettings.json is: the content root of a deployed host.
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(dll);

        // Development, so that the container checks its registrations and the gateway serves the
        // staff app from its project's build output. The one thing these tests do not exercise is a
        // published build, which the deployment's own smoke test does.
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        foreach (var (key, value) in settings)
        {
            start.Environment[key.Replace(":", "__", StringComparison.Ordinal)] = value;
        }

        return start;
    }

    static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint) listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

/// <summary>Where the build put each host.</summary>
static class Builds
{
    // .../showcase/Brindle.IntegrationTests/bin/<configuration>/<framework>/
    static DirectoryInfo Output { get; } =
        new(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    /// <summary>The showcase tree.</summary>
    public static string Showcase { get; } = Output.Parent!.Parent!.Parent!.Parent!.FullName;

    /// <summary>
    /// The customer portal as built: what this project's build wrote with <c>npm run build</c>, or a
    /// folder that is not there where the build was told to leave the portal out.
    /// </summary>
    public static string Portal { get; } = Path.Combine(Showcase, "brindle-portal", "dist");

    public static bool PortalBuilt => File.Exists(Path.Combine(Portal, "index.html"));

    /// <param name="assembly">The assembly's name, where it is not the project's.</param>
    public static string Dll(string project, string? assembly = null)
    {
        // The same configuration and framework of the host are the ones built beside these tests.
        var framework = Output.Name;
        var configuration = Output.Parent!.Name;
        var showcase = Showcase;

        // A published gateway, where one is named: the staff app as a deployment serves it, trimmed,
        // which a build's output never is. What trimming took that the app needed shows only there.
        if (project == "Brindle.Gateway" &&
            assembly is null &&
            Environment.GetEnvironmentVariable("BRINDLE_GATEWAY") is {Length: > 0} published)
        {
            return published;
        }

        var dll = Path.Combine(showcase, project, "bin", configuration, framework, $"{assembly ?? project}.dll");
        if (File.Exists(dll))
        {
            return dll;
        }

        throw new FileNotFoundException($"{project} has not been built for {configuration}. Build showcase/Showcase_Brindle.slnx first.", dll);
    }

    /// <summary>
    /// The address of every file a web host's build said it serves, read from the list the build
    /// wrote beside it: the same list the host answers from.
    /// </summary>
    public static IReadOnlyList<string> Assets(string project)
    {
        var list = Path.ChangeExtension(Dll(project), ".staticwebassets.endpoints.json");
        using var document = JsonDocument.Parse(File.ReadAllText(list));
        return
        [
            .. document.RootElement
                .GetProperty("Endpoints")
                .EnumerateArray()
                .Select(_ => _.GetProperty("Route").GetString()!)
                .Distinct()
        ];
    }

    /// <summary>
    /// The scripts of the runtime that every start of the staff app imports, whatever hash the build
    /// put in their names, in the order they are imported.
    /// </summary>
    public static IReadOnlyList<Regex> StartScripts { get; } =
    [
        new(@"/_framework/dotnet\.js$"),
        new(@"/_content/BlazorBoot/BlazorBoot\.[a-z0-9]{10}\.lib\.module\.js$"),
        new(@"/_framework/dotnet\.runtime\.[a-z0-9]{10}\.js$"),
        new(@"/_framework/dotnet\.native\.[a-z0-9]{10}\.js$")
    ];
}
