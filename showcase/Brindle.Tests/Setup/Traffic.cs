/// <summary>
/// What one caller sent, in order. A page's round trips are counted here, and for a batch so is what
/// it carried: the source each of its queries starts from.
/// </summary>
public sealed class Traffic(HttpMessageHandler inner) :
    DelegatingHandler(inner)
{
    readonly List<Sent> requests = [];
    readonly List<int> statuses = [];
    readonly List<string> held = [];

    /// <summary>
    /// The source of each query asked to be held open, in order. Kept apart from
    /// <see cref="Requests"/>: a held query is one connection for as long as the page is, and when
    /// it is answered is not in step with what the page asks and is answered at once.
    /// </summary>
    public IReadOnlyList<string> Held
    {
        get
        {
            lock (requests)
            {
                return [.. held];
            }
        }
    }

    /// <summary>The status each request was answered with, in the order the answers came.</summary>
    public IReadOnlyList<int> Statuses
    {
        get
        {
            lock (requests)
            {
                return [.. statuses];
            }
        }
    }

    public IReadOnlyList<Sent> Requests
    {
        get
        {
            lock (requests)
            {
                return [.. requests];
            }
        }
    }

    /// <summary>
    /// Called with each request before it is sent on, for a test in which something happens to the
    /// server between two of them.
    /// </summary>
    public Action<HttpRequestMessage>? Before { get; set; }

    /// <summary>
    /// Awaited with each answer in hand and before it is passed on, for a test in which something
    /// happens to the page while it waits.
    /// </summary>
    public Func<Task>? Answering { get; set; }

    /// <summary>Forgets what was sent so far: signing in, usually, which is not what a test is counting.</summary>
    public void Clear()
    {
        lock (requests)
        {
            requests.Clear();
            statuses.Clear();
            held.Clear();
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/subscribe", StringComparison.Ordinal) &&
            request.Content is { } asked)
        {
            await asked.LoadIntoBufferAsync(cancel);
            var live = JsonSerializer.Deserialize<QueryRequest>(await asked.ReadAsStringAsync(cancel), ScryJson.Options)!;
            lock (requests)
            {
                held.Add(live.Root);
            }

            return await base.SendAsync(request, cancel);
        }

        IReadOnlyList<string> batch = [];
        if (path.EndsWith("/batch", StringComparison.Ordinal))
        {
            var read = await Batch(request, cancel);
            batch = [.. read.Queries.Select(_ => _.Root)];
        }

        lock (requests)
        {
            requests.Add(new(request.Method.Method, path, batch));
        }

        Before?.Invoke(request);
        var response = await base.SendAsync(request, cancel);
        lock (requests)
        {
            statuses.Add((int)response.StatusCode);
        }

        if (Answering is { } answering)
        {
            await answering();
        }

        return response;
    }

    // In the address where it fits there, and in the body where it does not.
    static async Task<QueryBatchRequest> Batch(HttpRequestMessage request, Cancel cancel)
    {
        if (request.Content is not { } content)
        {
            return QueryUrl.DecodeBatch(request.RequestUri!.Query[$"?{QueryUrl.Parameter}=".Length..]);
        }

        // Buffered first, so that reading it here leaves it there to send.
        await content.LoadIntoBufferAsync(cancel);
        return JsonSerializer.Deserialize<QueryBatchRequest>(await content.ReadAsStringAsync(cancel), ScryJson.Options)!;
    }
}

/// <param name="Batch">For a batch, the source of each query in it. Empty for anything else.</param>
public sealed record Sent(string Method, string Path, IReadOnlyList<string> Batch);
