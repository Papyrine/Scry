

// RenameShift is deprecated in the test model, to exercise a deprecated command; its handler still
// has to name it.
#pragma warning disable CS0618

public partial class TypeScriptFixtureTests
{
    /// <summary>
    /// What the command endpoints answer, as it arrives: a command decided at once, one that failed,
    /// one refused, one whose target is not there, one that went pending and streamed its outcome, the
    /// same command asked for again by its id, an id nobody sent, the capabilities read, a command its
    /// policy refuses against the row with a reason, the capabilities read by a caller the policies
    /// refuse outright, a payload breaking the command's own rules, a command that failed saying what was
    /// wrong, member by member, a command and the capabilities read while the server is read-only, and a
    /// command carrying two files, and one whose file is not of a type it takes.
    /// </summary>
    /// <remarks>
    /// Each command is sent under an id fixed here, so a receipt's id is the request's and nothing is
    /// scrubbed but the schema stamp. A request's payload is written as the C# client writes one, through
    /// <see cref="ScryJson.Options"/>, with its members in the order introspection lists them: the server
    /// binds a payload by name, so the order is the writer's, and that one is the order every client
    /// reading the description has. The handlers write nothing, since the seeded database is shared.
    /// </remarks>
    [Test]
    public async Task CommandFramings()
    {
        var script = new FixtureCommandScript();
        var app = await CommandsHost(script);
        try
        {
            using var http = app.GetTestClient();

            // language=json
            var created = Command(
                "CreateShift",
                1,
                new
                {
                    day = new Date(2026, 3, 4),
                    name = "Late <shift> & \"night\" \u00e9",
                    perks = new List<Perks> {Perks.Parking | Perks.Gym, Perks.None}
                });
            // language=json
            var renamed = Command("RenameShift", 2, new {id = 1, name = "Night"});
            // language=json
            var refused = Command("CreateShift", 3, new {day = new Date(2026, 3, 4), name = "Night", perks = new List<Perks>(), colour = "red"});
            // language=json
            var absent = Command("SealContract", 4, new {contractId = 999});
            // language=json
            var pending = Command("RenameShift", 5, new {id = 1, name = "Slow"});
            // language=json
            var refusedRow = Command("CloseShift", 6, new {id = 2});
            // language=json
            var invalid = Command("CreateShift", 7, new {day = new Date(2026, 3, 4), name = "", perks = new List<Perks>()});
            // language=json
            var faulted = Command("CreateShift", 8, new {day = new Date(2026, 3, 4), name = "Evening", perks = new List<Perks> {Perks.Gym, Perks.None}});
            // language=json
            var frozen = Command("CreateShift", 9, new {day = new Date(2026, 3, 4), name = "Night", perks = new List<Perks>()});

            var answeredAtOnce = await Send(http, "A command answered at once, with its result", HttpMethod.Post, "/api/query/command", created);

            script.Fail = "The rota is locked this week.";
            var failed = await Send(http, "A command that failed", HttpMethod.Post, "/api/query/command", renamed);
            script.Fail = null;

            script.Fail = "Not booked.";
            script.Errors =
            [
                new("'None' cannot be listed beside other perks.")
                {
                    Member = "Perks",
                    Index = 1
                },
                new("That name is kept for the night roster.")
                {
                    Member = "Name"
                },
                new("Shifts are booked through the rota this week.")
            ];
            var failedSaying = await Send(http, "A command that failed, saying what was wrong", HttpMethod.Post, "/api/query/command", faulted);
            script.Fail = null;
            script.Errors = null;

            script.Frozen = "The rota is frozen while it is published.";
            var readOnly = await Send(http, "A command sent while the server is read-only", HttpMethod.Post, "/api/query/command", frozen);
            var readOnlyCapabilities = await Send(http, "What a caller may send while the server is read-only", HttpMethod.Get, "/api/query/capabilities", null);
            script.Frozen = null;

            // language=json
            var scanned = Command(
                "ScanContract",
                10,
                new
                {
                    contractId = 1,
                    cover = new
                    {
                        name = "cover é.txt",
                        contentType = "text/plain",
                        length = 7
                    },
                    note = "Signed",
                    scan = new
                    {
                        name = "lease.pdf",
                        contentType = "application/pdf",
                        length = 12
                    }
                });
            // language=json
            var mistyped = Command(
                "ScanContract",
                11,
                new
                {
                    contractId = 1,
                    scan = new
                    {
                        name = "lease.zip",
                        contentType = "application/zip",
                        length = 3
                    }
                });

            Exchange[] exchanges =
            [
                answeredAtOnce,
                failed,
                await Send(http, "A command refused", HttpMethod.Post, "/api/query/command", refused),
                await Send(http, "A command whose target is not there", HttpMethod.Post, "/api/query/command", absent),
                await Pending(http, script, "A command going pending, then its outcome", pending),
                await Send(http, "A command asked for again by its id", HttpMethod.Get, $"/api/query/command/{Id(5)}", null),
                await Send(http, "An id nobody sent", HttpMethod.Get, $"/api/query/command/{Id(99)}", null),
                await Send(http, "What a caller may send", HttpMethod.Get, "/api/query/capabilities", null),
                await Send(http, "A command its policy refuses against the row, with why", HttpMethod.Post, "/api/query/command", refusedRow),
                await Shut(http, script, "What a caller the policies refuse may send, and why not"),
                await Send(http, "A command whose payload breaks its rules", HttpMethod.Post, "/api/query/command", invalid),
                failedSaying,
                readOnly,
                readOnlyCapabilities,
                await SendFiles(
                    http,
                    "A command carrying two files",
                    scanned,
                    ("cover", "Cover\r\n"u8.ToArray()),
                    ("scan", "%PDF-1.7\r\n--"u8.ToArray())),
                await SendFiles(
                    http,
                    "A command whose file is not of a type it takes",
                    mistyped,
                    ("scan", "zip"u8.ToArray()))
            ];

            var json = Document(writer =>
            {
                writer.WriteStartArray();
                foreach (var exchange in exchanges)
                {
                    exchange.Write(writer);
                }

                writer.WriteEndArray();
            });

            await Verify(json, "json")
                .UseFileName("commands")
                .NotInline();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    // Framed by the C# client, so what is recorded is what another client has to write: every byte of it
    // but the boundary, which is random and replaced here as a response's is.
    static async Task<Exchange> SendFiles(HttpClient http, string name, [Json] string command, params (string Key, byte[] Content)[] files)
    {
        // language=uri
        const string path = "/api/query/command";
        using var content = new UploadContent(
            Encoding.UTF8.GetBytes(command),
            [.. files.Select(_ => new CommandUploads.Upload(_.Key, _.Key, Limit: null, ScryUpload.FromBytes(_.Key, "", _.Content)))]);
        var boundary = content.Headers.ContentType!.Parameters.Single(_ => _.Name == "boundary").Value!;
        // Kept where every other request has its JSON, which is what this begins with.
        // language=json
        var sent = (await content.ReadAsStringAsync()).Replace(boundary, "{boundary}");
        using var response = await http.PostAsync(path, content);
        return Exchange.From(name, HttpMethod.Post, path, sent, response, await response.Content.ReadAsByteArrayAsync());
    }

    static async Task<Exchange> Shut(HttpClient http, FixtureCommandScript script, string name)
    {
        script.Shut = true;
        try
        {
            return await Send(http, name, HttpMethod.Get, "/api/query/capabilities", null);
        }
        finally
        {
            script.Shut = false;
        }
    }

    static Guid Id(int value) =>
        new($"00000000-0000-0000-0000-{value:D12}");

    [return: Json]
    static string Command(string name, int id, object payload) =>
        Encoding.UTF8.GetString(ScryJson.SerializeToUtf8(CommandRequest.Create(name, Id(id), JsonSerializer.SerializeToElement(payload, ScryJson.Options))));

    static async Task<WebApplication> CommandsHost(FixtureCommandScript script)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddScoped(_ => TestContext.CreateSeeded());
        builder.Services
            .AddSingleton(script)
            .AddSingleton<FixtureWorker>()
            .AddScoped<ICommandHandler<Seal>, FixtureSealHandler>()
            .AddScoped<ICommandHandler<ScanContract>, FixtureScanContractHandler>()
            .AddScoped<ICommandHandler<RenameShift>, FixtureRenameShiftHandler>()
            .AddScoped<ICommandHandler<CloseShift>, FixtureCloseShiftHandler>()
            .AddScoped<ICommandHandler<RestoreNotice>, FixtureRestoreNoticeHandler>()
            .AddScoped<ICommandHandler<ThawRota>, FixtureThawRotaHandler>()
            .AddScoped<ICommandHandler<SubmitReport>, FixtureSubmitReportHandler>()
            .AddScoped(_ => new CommandGate {Open = !_.GetRequiredService<FixtureCommandScript>().Shut})
            .AddScoped(_ => new RotaFreeze {Reason = _.GetRequiredService<FixtureCommandScript>().Frozen})
            .AddScoped<ICommandHandler<CreateShift, ShiftCreated>, FixtureCreateShiftHandler>();
        builder.Services.AddScry<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.AllowUnmappedSources = true;
            // The test model's Announcement carries a policy Post does not, to pin that a policy
            // inherits downwards only.
            options.AllowUnpolicedBaseSources = true;
            options.MaxPendingCommands = 10;
            options.AllowIgnoringQueryFilters();
            options.UseReadOnlyPolicy<RotaFreezePolicy>();
            options.CommandSyncWindow = TimeSpan.FromMilliseconds(200);
            options.AddDispatcher<FixtureWorker>();
        });

        var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        return app;
    }

    // Carried by the worker and held past the sync window, so the server answers with a stream: the
    // pending receipt is read first, then the worker is let go, and the stream read to its end.
    static async Task<Exchange> Pending(HttpClient http, FixtureCommandScript script, string name, [Json] string body)
    {
        // language=uri
        const string path = "/api/query/command";
        script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancelSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Content = JsonBody(body);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var text = new StringBuilder();
        var released = false;
        while (await reader.ReadLineAsync(cancel.Token) is { } line)
        {
            text.Append(line);
            text.Append('\n');
            if (line.Length == 0 &&
                !released)
            {
                released = true;
                script.Gate.SetResult();
            }
        }

        script.Gate = null;
        return Exchange.From(name, HttpMethod.Post, path, body, response, Encoding.UTF8.GetBytes(text.ToString()));
    }
}

/// <summary>
/// Stands in for a bus and its worker. Only a command a dispatcher carries is answered pending, so this
/// claims a rename while the script holds one, and reports it completed once the test lets it go.
/// </summary>
sealed class FixtureWorker(FixtureCommandScript script, IServiceProvider services) :
    ICommandDispatcher
{
    public bool CanDispatch(Type commandType) =>
        commandType == typeof(RenameShift) &&
        script.Gate is not null;

    public Task Dispatch(CommandEnvelope envelope, Cancel cancel)
    {
        _ = Report(script.Gate!.Task, envelope.Id);
        return Task.CompletedTask;
    }

    async Task Report(Task released, Guid id)
    {
        await released;
        services.GetRequiredService<ScryProcessor>().CompleteCommand(id);
    }
}

/// <summary>What the fixture's handlers and its worker do: hold a command, or fail one with a message to show.</summary>
sealed class FixtureCommandScript
{
    /// <summary>Set while a rename is to be carried by the worker, which holds it until this completes.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public string? Fail { get; set; }

    /// <summary>What a failure says was wrong, member by member, beside <see cref="Fail"/>.</summary>
    public IReadOnlyList<CommandError>? Errors { get; set; }

    /// <summary>Shuts every command policy that reads a <see cref="CommandGate"/>, for the capabilities read that says why not.</summary>
    public bool Shut { get; set; }

    /// <summary>Why the rota is frozen, which makes the server read-only, or null where it is not.</summary>
    public string? Frozen { get; set; }

    /// <summary>Whether the caller has no name, which is one no mailbox is kept for.</summary>
    public bool Anonymous { get; set; }

    public Task Run()
    {
        if (Fail is { } message)
        {
            throw new ScryCommandException(message, Errors ?? []);
        }

        return Task.CompletedTask;
    }
}

sealed class FixtureSealHandler(FixtureCommandScript script) :
    ICommandHandler<Seal>
{
    public Task Handle(Seal command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

// Reads neither file, which the server then reads for it: the command completes once both have arrived.
sealed class FixtureScanContractHandler(FixtureCommandScript script) :
    ICommandHandler<ScanContract>
{
    public Task Handle(ScanContract command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureRenameShiftHandler(FixtureCommandScript script) :
    ICommandHandler<RenameShift>
{
    public Task Handle(RenameShift command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureCloseShiftHandler(FixtureCommandScript script) :
    ICommandHandler<CloseShift>
{
    public Task Handle(CloseShift command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureRestoreNoticeHandler(FixtureCommandScript script) :
    ICommandHandler<RestoreNotice>
{
    public Task Handle(RestoreNotice command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureThawRotaHandler(FixtureCommandScript script) :
    ICommandHandler<ThawRota>
{
    public Task Handle(ThawRota command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureSubmitReportHandler(FixtureCommandScript script) :
    ICommandHandler<SubmitReport>
{
    public Task Handle(SubmitReport command, ScryCommandContext context, Cancel cancel) =>
        script.Run();
}

sealed class FixtureCreateShiftHandler(FixtureCommandScript script) :
    ICommandHandler<CreateShift, ShiftCreated>
{
    public async Task<ShiftCreated> Handle(CreateShift command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run();
        return new()
        {
            Id = 7
        };
    }
}
