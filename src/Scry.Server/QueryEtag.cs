/// <summary>
/// Answers a repeated query, or a repeated batch of them, with <c>304 Not Modified</c> while neither
/// what was asked, the model, nor the data behind it has changed — for one asked as a URL, which is the
/// only kind a cache can identify.
/// </summary>
/// <remarks>
/// <para>
/// Dormant unless <see cref="ScryOptions.QueryFreshness"/> is configured. Without it a response
/// carries no <c>ETag</c> and nothing is ever answered conditionally, which is exactly what this
/// server did before any of it existed.
/// </para>
/// <para>
/// The ETag is <c>"{schemaStamp}-{signature}"</c>, the signature an HMAC over the freshness token,
/// the query and the scope, and each part earns its place: the
/// schema stamp so a deployment that changed the queryable surface is never answered from a cache the
/// previous one filled, the freshness token so a write invalidates every entry, the query so one
/// query's ETag is never accepted for another, and the scope so a response shaped for one caller is
/// never handed to the next. Signed with the server's key, so a caller cannot make the tag of a
/// query it was never answered.
/// </para>
/// </remarks>
static class QueryEtag
{
    /// <summary>
    /// Writes the <c>ETag</c> for a URL-borne query or batch and reports whether the request was answered
    /// <c>304</c> — in which case the caller is done and must write nothing more.
    /// </summary>
    public static async ValueTask<bool> NotModified(HttpContext context, ScryProcessor processor, ScryOptions options)
    {
        if (options.QueryFreshness is not { } freshness ||
            Query(context.Request) is not { } query)
        {
            return false;
        }

        // A client that has just written asks not to be told its own stale answer, and says so the
        // standard way. Honoured because the alternative is worse than a slow query: the marker a
        // freshness source reads can trail a commit — SQL Server's does under delayed durability — and
        // inside that window a writer would be handed the rows it just replaced.
        if (RequestHeaders(context).CacheControl is {NoCache: true})
        {
            return false;
        }

        if (await freshness(context, context.RequestAborted) is not { Length: > 0 } token)
        {
            return false;
        }

        var etag = Etag(ServerKey.For(options), processor.SchemaStamp, token, query, options.CacheScope?.Invoke(context), processor.TrustedHash);

        // Told that its copy is still current only once that has been recorded, where the disclosure
        // audit is on. Where it cannot be — nothing is remembered of the query — the query is
        // answered in full instead, which costs one answer and loses nothing.
        if (!Matches(context, etag) ||
            !await processor.ConfirmAsync(query, options.DisclosureCaller(context), context.RequestServices, context.RequestAborted))
        {
            // Only on a response that is about to carry rows. An ETag written here would otherwise end
            // up on a 400 as well, and a client that cached the rejection could later be told its copy
            // of it is still current.
            context.Response.OnStarting(
                state =>
                {
                    var response = (HttpResponse) state;
                    var headers = response.Headers;
                    if (response.StatusCode == StatusCodes.Status200OK &&
                        !headers.CacheControl
                            .Any(_ => _ is not null &&
                                      _.Contains("no-store", StringComparison.Ordinal)))
                    {
                        headers.ETag = etag;
                    }

                    return Task.CompletedTask;
                },
                context.Response);
            return false;
        }

        context.Response.StatusCode = StatusCodes.Status304NotModified;
        context.Response.Headers.ETag = etag;
        return true;
    }

    /// <summary>
    /// Whether the client's <c>If-None-Match</c> stands for the response about to be sent.
    /// </summary>
    /// <remarks>
    /// Parsed rather than string-compared, because all three of the shapes a naive comparison misses
    /// are ones a real deployment produces: a list, a <c>*</c>, and a tag some proxy weakened on the
    /// way through. RFC 9110 asks for the weak comparison here, and using it means a weakened tag
    /// still matches instead of turning every hit into a permanent miss.
    /// </remarks>
    static bool Matches(HttpContext context, string etag)
    {
        var conditions = RequestHeaders(context).IfNoneMatch;
        if (conditions.Count == 0)
        {
            return false;
        }

        // A bare "*" is deliberately not a match. The RFC reads it as "any current representation",
        // which for a query would answer 304 to a request whose query was never decoded — including
        // one the validator would have refused. No client sends it on a GET; a cache revalidates
        // with the tag it holds.
        var current = EntityTagHeaderValue.Parse(etag);
        return conditions.Any(_ => !_.Equals(EntityTagHeaderValue.Any) &&
                                   _.Compare(current, useStrongComparison: false));
    }

    static Microsoft.AspNetCore.Http.Headers.RequestHeaders RequestHeaders(HttpContext context) =>
        context.Request.GetTypedHeaders();

    /// <summary>
    /// Identifies what a URL asks, one query or a batch. The encoded request is the whole of it, so hashing it is
    /// only about size: it runs to thousands of characters where an ETag wants a handful. Twelve bytes
    /// of SHA-256 is sixteen base64url characters, and for a cache one client keeps the odds of two of
    /// its own queries colliding are about n²/2^97.
    /// </summary>
    internal static string? Query(HttpRequest request)
    {
        if (request.Query[QueryUrl.Parameter].ToString() is not {Length: > 0} encoded)
        {
            return null;
        }

        return Fingerprint.Of(encoded);
    }

    // Signed, not only hashed. Every part but the key is something a caller can compute or has been
    // handed: the stamp is a response header, the query is its own URL, and a genuine tag carries the
    // rest. An unkeyed hash would let a caller holding one tag mint the tag of any other query and be
    // answered 304 for a query never decoded, validated or policy-checked — recorded, with the
    // disclosure audit on, as confirmed to a caller who never received it. The key is the cursor
    // key, so a farm that shares one shares its tags. The freshness token and the scope go in under
    // the signature only: neither is the caller's to read. What is on the host's list of trusted
    // queries goes in with them, where there is one: a tag from before the list changed would otherwise
    // go on confirming a query that was taken off it, which is never decoded to be looked up.
    internal static string Etag(byte[] key, string schemaStamp, string freshness, string query, string? scope, string? trusted = null)
    {
        var builder = new StringBuilder("scry-etag-v1");
        if (trusted is not null)
        {
            builder.Append("-trusted\n").Append(trusted);
        }

        builder
            .Append('\n')
            .Append(freshness).Append('\n')
            .Append(query).Append('\n');
        if (scope is not null)
        {
            builder.Append('+').Append(scope);
        }

        Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(builder.ToString()), mac);
        return $"\"{schemaStamp}-{Base64Url.EncodeToString(mac[..18])}\"";
    }
}
