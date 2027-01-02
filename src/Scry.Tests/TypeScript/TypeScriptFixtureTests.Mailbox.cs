// RenameShift is deprecated in the test model, to exercise a deprecated command; its handler still
// has to name it.
#pragma warning disable CS0618

public partial class TypeScriptFixtureTests
{
    /// <summary>
    /// What the command mailbox answers, as it arrives: the capabilities read that says a mailbox is
    /// kept, the mailbox holding one command still pending and one whose outcome nobody acknowledged and
    /// then told how the first ended, the acknowledgement of both, the mailbox with nothing left in it,
    /// and the mailbox asked for by a caller with no name.
    /// </summary>
    /// <remarks>
    /// A host of its own, so that what <see cref="CommandFramings"/> records is what a server with no
    /// mailbox answers, unchanged. The clock is fixed, since an entry says when its command was accepted.
    /// </remarks>
    [Test]
    public async Task MailboxFramings()
    {
        var script = new FixtureCommandScript();
        var clock = new FixtureClock();
        var app = await MailboxHost(script, clock);
        try
        {
            using var http = app.GetTestClient();
            // language=uri
            const string command = "/api/query/command";
            // language=uri
            const string mailbox = "/api/query/command/mailbox";

            // Still pending when the mailbox is read: its connection is left once it has said so.
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            script.Gate = first;
            await Opened(http, "", HttpMethod.Post, command, Command("RenameShift", 1, new {id = 1, name = "Night"}), events: 1);

            // Finished, and nobody told the server its outcome arrived.
            clock.Advance(TimeSpan.FromSeconds(1));
            await Pending(http, script, "", Command("RenameShift", 2, new {id = 2, name = "Late"}));

            var capabilities = await Send(http, "What a caller the server keeps a mailbox for may send", HttpMethod.Get, "/api/query/capabilities", null);
            var held = await Opened(http, "The mailbox, then a command in it ending", HttpMethod.Get, mailbox, null, events: 2, first.SetResult);

            var acknowledgement = ScryJson.Serialize(CommandAcknowledgement.Create([Id(1), Id(2)]));
            var acknowledged = await Send(http, "Outcomes acknowledged", HttpMethod.Post, $"{mailbox}/ack", acknowledgement);
            var emptied = await Opened(http, "The mailbox with nothing left in it", HttpMethod.Get, mailbox, null, events: 1);

            script.Anonymous = true;
            var nameless = await Send(http, "The mailbox asked for by a caller with no name", HttpMethod.Get, mailbox, null);

            Exchange[] exchanges =
            [
                capabilities,
                held,
                acknowledged,
                emptied,
                nameless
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
                .UseFileName("mailbox")
                .NotInline();
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    static async Task<WebApplication> MailboxHost(FixtureCommandScript script, FixtureClock clock)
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
            .AddScoped(_ => new CommandGate())
            .AddScoped(_ => new RotaFreeze())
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
            options.Caller = _ =>
            {
                if (script.Anonymous)
                {
                    return null;
                }

                return "ann";
            };
            options.UseCommandMailbox(
                new ScryMemoryCommandStore(),
                _ =>
                {
                    _.Clock = clock;
                    _.Grace = TimeSpan.Zero;
                });
        });

        var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        return app;
    }

    // A stream read for so many events and then left, as a client that has heard enough leaves it:
    // after each event but the last, the next step of the story is taken.
    static async Task<Exchange> Opened(HttpClient http, string name, HttpMethod method, [Uri] string path, [Json] string? body, int events, Action? next = null)
    {
        using var cancel = new CancelSource(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonBody(body);
        }

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var text = new StringBuilder();
        var read = 0;
        while (read < events &&
               await reader.ReadLineAsync(cancel.Token) is { } line)
        {
            text.Append(line);
            text.Append('\n');
            if (line.Length != 0)
            {
                continue;
            }

            read++;
            if (read < events)
            {
                next?.Invoke();
            }
        }

        return Exchange.From(name, method, path, body, response, Encoding.UTF8.GetBytes(text.ToString()));
    }

    sealed class FixtureClock :
        TimeProvider
    {
        DateTimeOffset now = new(2026, 3, 4, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() =>
            now;

        public void Advance(TimeSpan by) =>
            now += by;
    }
}
