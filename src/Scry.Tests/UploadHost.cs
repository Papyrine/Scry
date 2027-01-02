/// <summary>
/// A server taking files with a command, over a database of its own: <see cref="ScanContract"/> handled in
/// the request by the handler a <see cref="CommandScript"/> steers, and every other command carried away.
/// Asked with a body the test made, whose reading it can follow, or through an <see cref="HttpClient"/>,
/// which is in memory unless the host was started on a socket.
/// </summary>
sealed class UploadHost :
    IAsyncDisposable
{
    CommandHost commands;
    WebApplication app;

    UploadHost(CommandHost commands, WebApplication app)
    {
        this.commands = commands;
        this.app = app;
    }

    public CommandScript Script => commands.Script;

    public UploadSwitches Switches => app.Services.GetRequiredService<UploadSwitches>();

    public List<ScryAuditEntry> Audited => app.Services.GetRequiredService<RecordingAuditor>().Entries;

    public ConcurrentQueue<string> Logged => app.Services.GetRequiredService<RecordingLog>().Lines;

    public static async Task<UploadHost> Start(
        string name,
        Action<ScryOptions>? configure = null,
        Action<IServiceCollection>? register = null,
        Action<IEndpointConventionBuilder>? map = null,
        bool socket = false)
    {
        var commands = await CommandHost.Start(name);
        var builder = WebApplication.CreateBuilder();
        if (!socket)
        {
            builder.WebHost.UseTestServer();
        }

        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Services
            .AddSingleton(commands.Script)
            .AddSingleton<RecordingLog>()
            .AddSingleton<ILoggerProvider>(_ => _.GetRequiredService<RecordingLog>())
            .AddSingleton<RecordingAuditor>()
            .AddSingleton<IScryAuditor>(_ => _.GetRequiredService<RecordingAuditor>())
            .AddSingleton(new Archivist {Allowed = true})
            .AddSingleton<UploadSwitches>()
            .AddScoped(_ => new CommandGate {Open = !_.GetRequiredService<UploadSwitches>().Shut})
            .AddScoped(_ => new RotaFreeze {Reason = _.GetRequiredService<UploadSwitches>().Frozen})
            .AddSingleton<Worker>()
            .AddScoped(_ => commands.Database.NewDbContext())
            .AddScoped<ICommandHandler<ScanContract>, ScanContractHandler>();
        register?.Invoke(builder.Services);
        builder.Services.AddScry<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowUnmappedSources = true;
            // The test model's Announcement carries a policy Post does not, to pin that a policy
            // inherits downwards only.
            options.AllowUnpolicedBaseSources = true;
            options.AllowIgnoringQueryFilters();
            options.MaxPendingCommands = 10;
            options.UseReadOnlyPolicy<RotaFreezePolicy>();
            options.AddDispatcher<Worker>();
            configure?.Invoke(options);
        });

        var app = builder.Build();
        var endpoints = app.MapScry("/api/query");
        map?.Invoke(endpoints);
        if (socket)
        {
            app.Urls.Add("http://127.0.0.1:0");
        }

        await app.StartAsync();
        commands.Script.Steps.Clear();
        return new(commands, app);
    }

    public HttpClient Http()
    {
        if (app.Services.GetService<IServer>() is TestServer server)
        {
            return server.CreateClient();
        }

        return new()
        {
            BaseAddress = new(app.Urls.Single())
        };
    }

    /// <summary>The bytes kept of a contract's scan, or null where none were.</summary>
    public byte[]? Document(int contract = 1)
    {
        using var context = commands.Database.NewDbContext();
        return context.Contracts.Single(_ => _.Id == contract).Document;
    }

    public string ContractName()
    {
        using var context = commands.Database.NewDbContext();
        return context.Contracts.Single(_ => _.Id == 1).Name;
    }

    /// <summary>
    /// Posts a body to the command endpoint as it is, read by the server straight off
    /// <paramref name="body"/>: nothing between them buffers, so how far it was read is how far the
    /// server read it.
    /// </summary>
    public async Task<Answer> Send(
        Stream body,
        string contentType = $"multipart/mixed; boundary={UploadBody.Boundary}",
        long? length = null,
        Action<HttpContext>? configure = null)
    {
        var context = await app.GetTestServer().SendAsync(context =>
        {
            context.Request.Method = HttpMethods.Post;
            context.Request.Path = "/api/query/command";
            context.Request.ContentType = contentType;
            context.Request.ContentLength = length;
            context.Request.Body = body;
            configure?.Invoke(context);
        });
        using var reader = new StreamReader(context.Response.Body);
        return new(context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    /// <summary>Sends a scan of the contract, with whatever else the payload says, and its bytes.</summary>
    public Task<Answer> Scan(UploadBody body) =>
        Send(body);

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        await commands.DisposeAsync();
    }

    public sealed record Answer(int Status, [Json] string Body)
    {
        public CommandReceipt Receipt
        {
            get
            {
                if (Status != StatusCodes.Status200OK)
                {
                    throw new($"Answered {Status}: {Body}");
                }

                return JsonSerializer.Deserialize<CommandReceipt>(Body, ScryJson.Options)!;
            }
        }

        public ScryError Error => JsonSerializer.Deserialize<ScryError>(Body, ScryJson.Options)!;
    }
}

/// <summary>What a test turns on a running server to have it refuse a command.</summary>
sealed class UploadSwitches
{
    public bool Shut { get; set; }

    public string? Frozen { get; set; }
}

/// <summary>Everything the server logged, at any level, so a test can look for what must not be in it.</summary>
sealed class RecordingLog :
    ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) =>
        new Logger(this, categoryName);

    public void Dispose()
    {
    }

    sealed class Logger(RecordingLog log, string category) :
        ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) =>
            true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}

/// <summary>A part of a body after the command: the headers it is written with, and what it holds.</summary>
/// <param name="Length">How many bytes it has, made as they are read where no content is given.</param>
sealed record UploadPart(string Headers, long Length, byte[]? Content = null)
{
    /// <summary>A file as a client frames one, holding <paramref name="content"/>.</summary>
    public static UploadPart Of(string key, string content) =>
        Of(key, Encoding.UTF8.GetBytes(content));

    public static UploadPart Of(string key, byte[] content) =>
        new(Framed(key), content.Length, content);

    /// <summary>A file of any size, which is in memory nowhere: each byte is made from its place as it is read.</summary>
    public static UploadPart Made(string key, long length) =>
        new(Framed(key), length);

    public static byte At(long position) =>
        (byte) (position % 251);

    static string Framed(string key) =>
        $"Content-Type: application/octet-stream\r\nScry-File: {key}";
}

/// <summary>
/// The body of a command and its files, made as it is read: how far the server has read it is
/// <see cref="Taken"/>, and it can end early, or break, at any byte.
/// </summary>
sealed class UploadBody :
    Stream
{
    public const string Boundary = "scry-test-boundary";

    List<(byte[]? Bytes, long Length)> segments = [];
    int segment;
    long within;

    /// <summary>A scan of contract 1, described as what <paramref name="parts"/> hold.</summary>
    public static UploadBody Scan(params UploadPart[] parts) =>
        new(Described(parts), parts);

    /// <summary>What a command says of its files: the payload a client would write for these parts.</summary>
    public static JsonObject Described(params UploadPart[] parts)
    {
        var payload = new JsonObject
        {
            ["contractId"] = 1
        };
        foreach (var part in parts)
        {
            var key = part.Headers[(part.Headers.LastIndexOf(' ') + 1)..];
            payload[key] = File(length: part.Length);
        }

        return payload;
    }

    public static JsonObject File(string name = "lease.pdf", string contentType = "application/pdf", long? length = null)
    {
        var file = new JsonObject
        {
            ["name"] = name,
            ["contentType"] = contentType
        };
        if (length is not null)
        {
            file["length"] = length;
        }

        return file;
    }

    public UploadBody(JsonObject payload, params UploadPart[] parts) :
        this(Json(payload), "application/json", parts)
    {
    }

    public UploadBody([Json] string first, string firstType, UploadPart[] parts, string ending = $"\r\n--{Boundary}--\r\n")
    {
        Add($"--{Boundary}\r\nContent-Type: {firstType}\r\n\r\n{first}");
        foreach (var part in parts)
        {
            Add($"\r\n--{Boundary}\r\n{part.Headers}\r\n\r\n");
            Head ??= Total;
            segments.Add((part.Content, part.Length));
        }

        Add(ending);
    }

    void Add(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        segments.Add((bytes, bytes.Length));
    }

    [return: Json]
    public static string Json(JsonObject payload, Guid? id = null, string command = "ScanContract") =>
        ScryJson.Serialize(CommandRequest.Create(command, id ?? Guid.NewGuid(), JsonSerializer.SerializeToElement(payload)));

    /// <summary>How many bytes come before the first file's own: the command, and what frames it.</summary>
    public long? Head { get; }

    /// <summary>How many bytes there are altogether.</summary>
    public long Total => segments.Sum(_ => _.Length);

    /// <summary>How many the server has read.</summary>
    public long Taken { get; private set; }

    /// <summary>Ends the body after this many bytes, as a sender that stopped and closed it tidily.</summary>
    public long? EndAt { get; init; }

    /// <summary>Breaks the connection after this many bytes.</summary>
    public long? BreakAt { get; init; }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, Cancel cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Taken == BreakAt)
        {
            throw new IOException("The connection was reset.");
        }

        while (segment < segments.Count &&
               within == segments[segment].Length)
        {
            segment++;
            within = 0;
        }

        if (segment == segments.Count ||
            Taken == EndAt)
        {
            return new(0);
        }

        var (bytes, length) = segments[segment];
        var count = (int) Math.Min(
            Math.Min(buffer.Length, length - within),
            (EndAt ?? BreakAt ?? long.MaxValue) - Taken);
        var target = buffer.Span[..count];
        if (bytes is null)
        {
            for (var i = 0; i < count; i++)
            {
                target[i] = UploadPart.At(within + i);
            }
        }
        else
        {
            bytes.AsSpan((int) within, count).CopyTo(target);
        }

        within += count;
        Taken += count;
        return new(count);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, Cancel cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("A request is read asynchronously.");

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException();

    public override void SetLength(long value) =>
        throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
