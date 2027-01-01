namespace Brindle.Client;

/// <summary>An answer kept whole, with the tag that says whether it is still the answer.</summary>
/// <param name="ContentType">
/// JSON, or the parts of an answer that carries pictures as bytes, whose boundary is named here.
/// </param>
public sealed record KeptAnswer(string ETag, byte[] Body, string ContentType, string? Stamp);

/// <summary>
/// The answers a client with no browser under it has been given, kept so that a <c>304</c> has
/// something to stand for. In the staff app the browser's own cache does this and this is not used.
/// </summary>
/// <remarks>
/// Bounded by count: the least recently used answer goes when there is no room. An answer belongs
/// to whoever was signed in when it came, so <see cref="Clear"/> it whenever that changes. The
/// server would not confirm one caller's answer to another, since its tag is made from who asked,
/// and a client should not be holding the rows at all.
/// </remarks>
public sealed class AnswerCache(int capacity = 200)
{
    readonly Lock gate = new();
    readonly Dictionary<string, LinkedListNode<(string Key, KeptAnswer Answer)>> entries = [];
    readonly LinkedList<(string Key, KeptAnswer Answer)> order = [];
    int confirmed;
    int answered;

    /// <summary>Requests the server answered with <c>304</c>: nothing had changed, and no rows were sent.</summary>
    public int Confirmed => confirmed;

    /// <summary>Requests the server answered in full.</summary>
    public int Answered => answered;

    public KeptAnswer? Get(string key)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(key, out var node))
            {
                return null;
            }

            order.Remove(node);
            order.AddFirst(node);
            return node.Value.Answer;
        }
    }

    public void Keep(string key, KeptAnswer answer)
    {
        lock (gate)
        {
            if (entries.Remove(key, out var old))
            {
                order.Remove(old);
            }

            entries[key] = order.AddFirst((key, answer));
            if (entries.Count > capacity)
            {
                var last = order.Last!;
                order.RemoveLast();
                entries.Remove(last.Value.Key);
            }
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            order.Clear();
        }
    }

    internal void Count(bool notModified)
    {
        if (notModified)
        {
            Interlocked.Increment(ref confirmed);
        }
        else
        {
            Interlocked.Increment(ref answered);
        }
    }
}

/// <summary>
/// The client half of a conditional request, for a host with no browser: the operations tool, a
/// service, a test. It sends the tag of an answer it holds, and turns a <c>304</c> back into the
/// answer the tag stands for, so nothing above it can tell the rows were not sent.
/// </summary>
// begin-snippet: brindleAnswerCacheHandler
public sealed class AnswerCacheHandler(AnswerCache cache) :
    DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
    {
        // Only what was asked by address has an answer that can be known again: a query, or a page's
        // whole batch of them. One too long for an address, a command and a sign-in are passed
        // straight through.
        if (request.Method != HttpMethod.Get ||
            request.RequestUri is not { } address ||
            !address.Query.StartsWith($"?{QueryUrl.Parameter}=", StringComparison.Ordinal))
        {
            return await base.SendAsync(request, cancel);
        }

        var key = address.ToString();
        var held = cache.Get(key);
        if (held is not null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", held.ETag);
        }

        var response = await base.SendAsync(request, cancel);

        if (response.StatusCode == HttpStatusCode.NotModified &&
            held is not null)
        {
            cache.Count(notModified: true);
            return Rebuilt(request, response, held, held.Stamp);
        }

        cache.Count(notModified: false);
        if (!response.IsSuccessStatusCode ||
            response.Headers.ETag?.ToString() is not { } tag ||
            response.Content.Headers.ContentType?.ToString() is not { } type)
        {
            // Nothing to keep: a refusal, or an answer the server would not have kept.
            return response;
        }

        var body = await response.Content.ReadAsByteArrayAsync(cancel);
        var answer = new KeptAnswer(tag, body, type, Stamp(response));
        cache.Keep(key, answer);
        return Rebuilt(request, response, answer, null);
    }
    // end-snippet

    // The answer over the bytes held, under the headers this exchange came with: what the server
    // said just now is what the client above reads. A 304 may carry no schema stamp, and then the
    // one the answer came with stands.
    static HttpResponseMessage Rebuilt(HttpRequestMessage request, HttpResponseMessage response, KeptAnswer answer, string? stamp)
    {
        var content = new ByteArrayContent(answer.Body);
        content.Headers.TryAddWithoutValidation("Content-Type", answer.ContentType);
        var rebuilt = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content,
            RequestMessage = request,
            Version = response.Version
        };
        foreach (var header in response.Headers)
        {
            rebuilt.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (stamp is not null &&
            !rebuilt.Headers.Contains(WireFormat.SchemaStampHeader))
        {
            rebuilt.Headers.TryAddWithoutValidation(WireFormat.SchemaStampHeader, stamp);
        }

        response.Dispose();
        return rebuilt;
    }

    static string? Stamp(HttpResponseMessage response) =>
        response.Headers.TryGetValues(WireFormat.SchemaStampHeader, out var values)
            ? values.FirstOrDefault()
            : null;
}
