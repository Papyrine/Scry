namespace Brindle.Web.Lens;

/// <summary>One query as it was sent, and the part of the page it was for where it said.</summary>
public sealed record AskedQuery(string? Part, QueryRequest Request);

/// <summary>One request to the query endpoint and what came back, as the app saw it.</summary>
/// <param name="Id">Its place in the order the app asked, which is not always the order it was answered in.</param>
/// <param name="Queries">What it carried: one query, a batch of them, or none for a file.</param>
/// <param name="Bytes">The length the response declared, where it declared one.</param>
/// <param name="Node">Which API node answered, from the header every node sets.</param>
/// <param name="Tagged">Whether the request carried the tag of an answer already held.</param>
public sealed record Exchange(
    int Id,
    DateTimeOffset At,
    string Method,
    string Path,
    IReadOnlyList<AskedQuery> Queries,
    int? Status,
    long? Bytes,
    TimeSpan Took,
    string? Node,
    bool Tagged,
    string? Error)
{
    public bool Batch => Path.EndsWith("/batch", StringComparison.Ordinal);

    public bool File => Path.EndsWith("/attachment", StringComparison.Ordinal);

    /// <summary>The question of what this caller may do, which carries no query.</summary>
    public bool Capabilities => Path.EndsWith("/capabilities", StringComparison.Ordinal);

    /// <summary>The command it sent, by name, where it sent one.</summary>
    public string? Command { get; init; }

    /// <summary>
    /// How the answer was compressed for the journey, where it was. Such an answer declares no
    /// length: it was written as it was compressed, and nobody knew how long it would come to.
    /// </summary>
    public string? Encoding { get; init; }

    /// <summary>An outcome acknowledged to the mailbox, so that it is not offered to this caller again.</summary>
    public bool Mailbox => Path.Contains("/command/mailbox", StringComparison.Ordinal);

    /// <summary>A command's outcome asked for by its id, after its first answer said it was pending.</summary>
    public bool Followed => !Mailbox && Path.Contains("/command/", StringComparison.Ordinal);

    /// <summary>The parts of the page it was for, each once, in the order they were asked.</summary>
    public IReadOnlyList<string> Parts => [.. Queries.Select(_ => _.Part).OfType<string>().Distinct()];
}

/// <summary>
/// What the app has asked since it started, newest last, for the Lens to explain. Kept in the
/// browser's memory and nowhere else, and only so many.
/// </summary>
public sealed class LensLog
{
    const int kept = 60;

    readonly List<Exchange> exchanges = [];
    int next;

    public IReadOnlyList<Exchange> Exchanges => exchanges;

    public event Action? Changed;

    public int NextId() => ++next;

    /// <summary>
    /// Puts a request in the list once it has been answered, where it stood when it was asked: two
    /// sent at the same moment come back in either order, and the list is of what was asked.
    /// </summary>
    public void Add(Exchange exchange)
    {
        exchanges.Insert(exchanges.FindLastIndex(_ => _.Id < exchange.Id) + 1, exchange);
        if (exchanges.Count > kept)
        {
            exchanges.RemoveAt(0);
        }

        Changed?.Invoke();
    }

    /// <summary>The most recent request that carried a query for that part of a page.</summary>
    public Exchange? Latest(string part) =>
        exchanges.LastOrDefault(_ => _.Queries.Any(asked => asked.Part == part));
}

/// <summary>
/// Sits under Scry's client and notes each request on its way past: what it carried, read back out
/// of the bytes that were sent, and what the response said of itself. It changes nothing, and a
/// request it cannot read is sent on unread.
/// </summary>
public sealed class LensTap(LensLog log, TimeProvider clock) :
    DelegatingHandler
{
    // begin-snippet: brindleLensTap
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var path = request.RequestUri!.AbsolutePath;
        // The mailbox stream is left out: it is one connection held open for as long as the app is,
        // not something a page asked, and its answers are the pending-work panel's to show. So is
        // a query held open, which is answered whenever its answer changes and not once.
        if (!path.StartsWith(Routes.Query, StringComparison.Ordinal) ||
            path.EndsWith("/subscribe", StringComparison.Ordinal) ||
            request.Method == HttpMethod.Get && path.EndsWith("/command/mailbox", StringComparison.Ordinal))
        {
            return await base.SendAsync(request, cancel);
        }

        // What each query is for was said by whoever built the request, in this process, and is
        // not in the request: the server is sent exactly what it would be sent with the Lens off.
        var command = await Sent(request, path, cancel);
        var queries = Commands(path) ? [] : await Read(request, path, Purpose.Parts, cancel);
        var id = log.NextId();
        var at = clock.GetUtcNow();
        var started = Stopwatch.GetTimestamp();
        var tagged = request.Headers.IfNoneMatch.Count > 0;
        try
        {
            var response = await base.SendAsync(request, cancel);
            log.Add(
                new(
                    id,
                    at,
                    request.Method.Method,
                    path,
                    queries,
                    (int)response.StatusCode,
                    response.Content.Headers.ContentLength,
                    Stopwatch.GetElapsedTime(started),
                    response.Headers.TryGetValues("Brindle-Node", out var node) ? node.FirstOrDefault() : null,
                    tagged,
                    null)
                {
                    Command = command,
                    Encoding = response.Content.Headers.ContentEncoding.FirstOrDefault()
                });
            return response;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var took = Stopwatch.GetElapsedTime(started);
            log.Add(
                new(id, at, request.Method.Method, path, queries, null, null, took, null, tagged, exception.Message)
                {
                    Command = command
                });
            throw;
        }
    }
    // end-snippet

    static bool Commands(string path) =>
        path.EndsWith("/command", StringComparison.Ordinal) ||
        path.Contains("/command/", StringComparison.Ordinal);

    // A command is a message with a name, and the name is all the Lens reads of it.
    static async Task<string?> Sent(HttpRequestMessage request, string path, Cancel cancel)
    {
        if (request.Content is not { } content ||
            !path.EndsWith("/command", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            await content.LoadIntoBufferAsync(cancel);
            var body = await content.ReadAsByteArrayAsync(cancel);
            return JsonSerializer.Deserialize<CommandRequest>(body, ScryJson.Options)?.Command;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static async Task<IReadOnlyList<AskedQuery>> Read(HttpRequestMessage request, string path, IReadOnlyList<string>? parts, Cancel cancel)
    {
        try
        {
            IReadOnlyList<QueryRequest> sent = [];
            if (request.Method == HttpMethod.Get)
            {
                // A query or a batch of them, in the address.
                var prefix = $"{QueryUrl.Parameter}=";
                var encoded = request.RequestUri!.Query
                    .TrimStart('?')
                    .Split('&')
                    .FirstOrDefault(_ => _.StartsWith(prefix, StringComparison.Ordinal));
                if (encoded is not null)
                {
                    var asked = Uri.UnescapeDataString(encoded[prefix.Length..]);
                    sent = path.EndsWith("/batch", StringComparison.Ordinal)
                        ? QueryUrl.DecodeBatch(asked).Queries
                        : [QueryUrl.Decode(asked)];
                }
            }
            else if (request.Content is { } content &&
                     !path.EndsWith("/attachment", StringComparison.Ordinal))
            {
                // Buffered first, so that reading it here leaves it there to send.
                await content.LoadIntoBufferAsync(cancel);
                var body = await content.ReadAsByteArrayAsync(cancel);
                sent = path.EndsWith("/batch", StringComparison.Ordinal)
                    ? JsonSerializer.Deserialize<QueryBatchRequest>(body, ScryJson.Options)!.Queries
                    : [JsonSerializer.Deserialize<QueryRequest>(body, ScryJson.Options)!];
            }

            return [.. sent.Select((query, index) => new AskedQuery(parts is not null && index < parts.Count ? parts[index] : null, query))];
        }
        catch (Exception exception) when (exception is JsonException or ScryWireException)
        {
            return [];
        }
    }
}
