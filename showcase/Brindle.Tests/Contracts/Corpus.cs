using Scry.Linq;

/// <summary>One request a released client sends: who sends it, where to, and what it carries.</summary>
/// <param name="Name">What the client is doing when it sends this, which is how a failure is reported.</param>
/// <param name="As">The persona signed in.</param>
/// <param name="Kind">
/// <c>query</c>, <c>url</c>, <c>batch</c>, <c>batchUrl</c>, <c>stream</c>, <c>live</c>, <c>command</c> or
/// <c>capabilities</c>.
/// </param>
/// <param name="Request">The request as the client wrote it, stamp and all. Null where the request has no body.</param>
public sealed record Asked(string Name, string As, string Kind, JsonNode? Request);

/// <summary>
/// Everything Brindle's clients ask, written down by sending it: the pages' named queries and the
/// commands behind every button, run as the personas who use them against a server, with what went
/// over the wire kept. A release's corpus is this, on the day it shipped.
/// </summary>
/// <remarks>
/// Recorded and not built by hand, so that it is what a client sends and not what somebody thinks
/// one does: a page's batch and its reference data as what the URL each is asked by says, a held
/// query as the request it is held with.
/// </remarks>
static class Corpus
{
    static readonly string[] kinds = ["batch", "stream", "subscribe", "command", "capabilities"];

    /// <summary>Runs every named read and every command against that server, and hands back what was sent.</summary>
    // begin-snippet: brindleCorpus
    public static async Task<IReadOnlyList<Asked>> Record(BrindleApp app)
    {
        var sent = new List<Asked>();
        var now = Seed.ReferenceTime;
        var roof = Stories.Roof(app);
        var kitchen = Stories.Kitchen(app);
        var burglary = Stories.Burglary(app);
        var archived = Stories.Archived(app);

        // An adjuster's day: the board, the dashboard, a claim's file, and what each page holds open.
        await As("priya", async (desk, step) =>
        {
            await step("What a caller may do", () => desk.Scry.RefreshCapabilitiesAsync());
            await step("Reference data: regions", () => desk.Query.Regions().ToListAsync());
            await step("Reference data: cover types", () => desk.Query.CoverTypes().ToListAsync());
            await step("Reference data: promises", () => desk.Query.Promises().ToListAsync());
            await step("The board", () => desk.Scry.StartBoard(desk.Query, new()));
            await step("The board, searched", () => desk.Scry.StartBoard(desk.Query, new("gale", Stage.All, LossType.Storm)));
            await step("The board, late claims", () => desk.Scry.StartBoard(desk.Query, new(DueBefore: now)));
            await step("The board, exported", () => desk.Query.Board(new()).ToAsyncEnumerable().Take(3).ToListAsync().AsTask());
            await step("The dashboard", () => desk.Scry.ReadDashboard(desk.Query, now));
            await step("A claim's file", () => desk.Scry.ReadClaimFile(desk.Query, roof, ClaimParts.All));
            await step("The adjusters to assign to", () => desk.Query.ReadAdjusters());
            await step("Held: the freeze", () => First(desk.Query.FreezeNow()));
            await step("Held: the board", () => First(desk.Query.BoardNow(new())));
            await step("Held: a claim", () => First(desk.Query.ClaimNow(roof)));
            await step("Held: the workload", () => First(desk.Query.WorkloadNow()));
            await step("Held: the latest", () => First(desk.Query.LatestNow()));
        });
        // end-snippet

        // The others read the same pages, and are answered differently. What they send differs
        // only where a page asks more of someone who may see more: a supervisor narrows the board by
        // region, and reads the archive.
        // begin-snippet: brindleCorpusBoards
        await As("marcus", async (desk, step) =>
        {
            // Every filter the board has, with a value. A list of trusted queries knows each by itself,
            // so these stand for every combination. Each way of asking for a board is another query: a
            // page and its count, a stream, and one held open.
            BoardFilter every = new("gale", Stage.Open, LossType.Storm, now, desk.Session.RegionId ?? 1, Channel.Phone);
            (string Name, BoardFilter Filter)[] boards =
            [
                ("every filter", every),
                ("closed claims", new(Stage: Stage.Closed)),
                ("the archive", every with {Stage = Stage.Archived})
            ];
            foreach (var (name, filter) in boards)
            {
                await step($"The board, {name}", () => desk.Scry.StartBoard(desk.Query, filter));
                await step($"The board, {name}, exported", () => desk.Query.Board(filter).ToAsyncEnumerable().Take(3).ToListAsync().AsTask());
                await step($"Held: the board, {name}", () => First(desk.Query.BoardNow(filter)));
            }

            await step("An archived claim's file", () => desk.Scry.ReadClaimFile(desk.Query, archived, ClaimParts.All, archive: true));
        });
        // end-snippet
        await As("dana", (desk, step) => step("A claim's file", () => desk.Scry.ReadClaimFile(desk.Query, burglary, ClaimParts.All)));
        await As("tomas", (desk, step) => step("A claim's file", () => desk.Scry.ReadClaimFile(desk.Query, roof, ClaimParts.Jobs | ClaimParts.Documents)));

        // Then the writes, in an order in which each finds what it needs.
        await As("priya", async (desk, step) =>
        {
            await step(
                "Lodge a claim",
                () => desk.Query.Commands.LodgeClaim(
                    new()
                    {
                        PolicyNumber = Seeded.PolicyOf(app, roof),
                        RegionId = desk.Session.RegionId!.Value,
                        LossType = LossType.Water,
                        LossDate = new(2026, 5, 30),
                        Summary = "Washing machine hose split and flooded the kitchen",
                        Items = ["Kitchen flooring", "Washing machine"],
                        Amounts = [1_850m, 420m]
                    }));
            await step("Write a note", () => desk.Query.Commands.AddNote(new() {ClaimId = roof, Text = "Customer rang to ask when the roofer is due."}));
            await step("Set a reserve", () => desk.Query.Commands.SetReserve(new() {ClaimId = roof, Amount = 4_600m}));
            await step("Propose a payment", () => desk.Query.Commands.ProposePayment(new() {ClaimId = roof, Amount = 900m, Payee = "Reyes Roofing"}));
        });

        var payment = Seeded.ProposedPayment(app, kitchen);
        await As("marcus", async (desk, step) =>
        {
            await step("Approve a payment", () => desk.Query.Commands.ApprovePayment(new() {Id = payment}));
            await step("Assign a claim", () => desk.Query.Commands.AssignClaim(new() {Id = roof, AdjusterId = Seeded.ColleagueOf(app, "priya")}));
            await step("Reopen a claim", () => desk.Query.Commands.ReopenClaim(new() {Id = archived}));
        });

        // The three the worker does. Each is waited out, so that the next finds it done.
        await As("felix", async (desk, step) =>
        {
            await step("Issue a payment", async () => await (await desk.Query.Commands.IssuePayment(new() {Id = payment})).Completion);
            await step("Start the freeze", () => desk.Query.Commands.StartFreeze(new() {Reason = "May's books are closing."}));
            await step("End the freeze", () => desk.Query.Commands.EndFreeze(new()));
        });
        await As("dana", (desk, step) => step("Screen a claim", async () => await (await desk.Query.Commands.ScreenClaim(new() {Id = burglary})).Completion));
        await As(
            "sam",
            (desk, step) => step(
                "Reassign an adjuster's claims",
                async () => await (await desk.Query.Commands.ReassignClaims(
                    new()
                    {
                        FromAdjusterId = Seeded.Staff(app, "priya"),
                        ToAdjusterId = Seeded.ColleagueOf(app, "priya")
                    })).Completion));

        await As(
            "harriet",
            (desk, step) => step(
                "Withdraw a claim",
                () => desk.Query.Commands.WithdrawClaim(new() {Id = Seeded.OpenClaimOf(app, "harriet", roof), Reason = "Found the bicycle in the shed."})));

        return sent;

        async Task As(string login, Func<Desk, Func<string, Func<Task>, Task>, Task> day)
        {
            var recorder = new Recorder();
            var desk = await app.As(login, above: recorder);
            await day(
                desk,
                async (name, ask) =>
                {
                    recorder.Start();
                    await ask();
                    var requests = recorder.Stop();
                    for (var i = 0; i < requests.Count; i++)
                    {
                        var (kind, request) = requests[i];
                        sent.Add(new(requests.Count == 1 ? name : $"{name} ({i + 1})", login, kind, request));
                    }
                });
        }
    }

    static async Task First<T>(ScryLiveQuery<T> held)
    {
        await foreach (var _ in held)
        {
            break;
        }
    }

    public static string Write(IReadOnlyList<Asked> sent) =>
        JsonSerializer.Serialize(sent, Releases.Indented);

    public static IReadOnlyList<Asked> Read(string json) =>
        JsonSerializer.Deserialize<List<Asked>>(json, Releases.Indented)!;

    /// <summary>
    /// Sends a recorded request to a server as its persona, and says how it was answered: null
    /// where it was answered, and otherwise why not.
    /// </summary>
    // begin-snippet: brindleReplay
    public static async Task<string?> Replay(Desk desk, Asked asked)
    {
        var written = asked.Request?.DeepClone();
        if (asked.Kind == "command")
        {
            // The one thing not sent as it was recorded: a server takes a command's id once.
            written!["id"] = Guid.NewGuid().ToString("D");
        }

        var body = written?.ToJsonString();
        using var request = asked.Kind switch
        {
            "capabilities" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}/capabilities"),

            // Asked as a URL, the request is the same JSON, encoded into the address.
            "url" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}?{Address()}"),
            "batchUrl" => new(HttpMethod.Get, $"{ApiHost.QueryRoute}/batch?{Address()}"),

            // A held query is the query it would be asked once with. Asked once here: whether the
            // server still answers it is the question, and holding it open adds nothing to that.
            "query" or "live" => Post(ApiHost.QueryRoute),
            _ => Post($"{ApiHost.QueryRoute}/{asked.Kind}")
        };

        using var response = await desk.Http.SendAsync(request);
        var answer = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            return $"{(int)response.StatusCode}: {answer}";
        }

        return asked.Kind switch
        {
            // A batch is answered as a whole even where a query in it was refused.
            "batch" or "batchUrl" => Batch(answer)
                .Results
                .Select(_ => _.Error)
                .FirstOrDefault(_ => _ is not null),
            "command" => Outcome(answer),
            _ => null
        };

        string Address() =>
            $"{QueryUrl.Parameter}={QueryUrl.Encode(Encoding.UTF8.GetBytes(body!))}";

        HttpRequestMessage Post(string path) =>
            new(HttpMethod.Post, path)
            {
                Content = new StringContent(body!, Encoding.UTF8, "application/json")
            };
    }
    // end-snippet

    // A batch that carries pictures is answered in parts, the JSON first and each picture's bytes
    // after it. The JSON is all that says whether a query was refused.
    static QueryBatchResponse Batch(string answer)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(answer[answer.IndexOf("{\"version\"", StringComparison.Ordinal)..]));
        return JsonSerializer.Deserialize<QueryBatchResponse>(ref reader, ScryJson.Options)!;
    }

    // A command is answered with a receipt where it finished in its request, and with a stream of
    // them where the worker did it: the last one says how it ended.
    static string? Outcome(string answer)
    {
        var last = answer.TrimStart().StartsWith('{')
            ? answer
            : answer
                .Split('\n')
                .Last(_ => _.StartsWith("data:", StringComparison.Ordinal))["data:".Length..];
        var receipt = JsonSerializer.Deserialize<CommandReceipt>(last, ScryJson.Options)!;
        return receipt.Status == CommandStatus.Completed ? null : $"{receipt.Status}: {receipt.Error}";
    }

    /// <summary>Keeps what a client sent to Scry while a step runs, in the order it was sent.</summary>
    sealed class Recorder :
        DelegatingHandler
    {
        readonly List<(string Kind, JsonNode? Request)> requests = [];
        bool recording;
        int commands;

        public void Start()
        {
            lock (requests)
            {
                requests.Clear();
                recording = true;
            }
        }

        public IReadOnlyList<(string Kind, JsonNode? Request)> Stop()
        {
            lock (requests)
            {
                recording = false;
                return [.. requests];
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
        {
            if (Read(request) is { } kind)
            {
                JsonNode? body = null;
                if (request.Content is { } content)
                {
                    await content.LoadIntoBufferAsync(cancel);
                    body = JsonNode.Parse(await content.ReadAsStringAsync(cancel));
                }
                else if (kind is "url" or "batchUrl")
                {
                    body = Carried(kind, request.RequestUri!.Query[$"?{QueryUrl.Parameter}=".Length..]);
                }

                lock (requests)
                {
                    if (recording)
                    {
                        if (kind == "command")
                        {
                            // A command's id is made up as it is sent. Numbered here, so that the
                            // same day recorded twice is the same file.
                            commands++;
                            body!["id"] = new Guid(commands, 0, 0, new byte[8]).ToString("D");
                        }

                        requests.Add((kind == "subscribe" ? "live" : kind, body));
                    }
                }
            }

            return await base.SendAsync(request, cancel);
        }

        // What an address carries, written out again as the JSON it was made from.
        static JsonNode? Carried(string kind, string encoded) =>
            kind == "url"
                ? JsonSerializer.SerializeToNode(QueryUrl.Decode(encoded), ScryJson.Options)
                : JsonSerializer.SerializeToNode(QueryUrl.DecodeBatch(encoded), ScryJson.Options);

        // The mailbox is left out: when it is read, and what is acknowledged, is a matter of
        // timing, and it asks nothing of the model.
        static string? Read(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == ApiHost.QueryRoute)
            {
                return request.Method == HttpMethod.Get ? "url" : "query";
            }

            if (request.Method == HttpMethod.Get &&
                path == $"{ApiHost.QueryRoute}/batch")
            {
                return "batchUrl";
            }

            return kinds.FirstOrDefault(_ => path == $"{ApiHost.QueryRoute}/{_}");
        }
    }
}
