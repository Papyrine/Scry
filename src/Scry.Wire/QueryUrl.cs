namespace Scry;

/// <summary>
/// The URL form of a request: the serialized <see cref="QueryRequest"/>, or a whole
/// <see cref="QueryBatchRequest"/>, deflated and base64url-encoded into one query-string parameter, so
/// it can be asked with <c>GET</c> and answered by every cache between the client and the server. Part
/// of the wire contract.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the URL rather than content on the GET.</b> A body would carry any query at any size, and it
/// cannot be used. A browser refuses to send one at all — the Fetch standard forbids content on
/// <c>GET</c>, which rules it out for a WASM client and for the explorer. And an intermediary is
/// permitted to drop the content of a <c>GET</c>: what then reaches the server is still a well-formed
/// request — same method, same URL — carrying nothing to execute, so the server answers 400 and the
/// client that sent a complete request has no way to tell that from a rejection it caused itself. The
/// failure is silent, depends on infrastructure the client cannot see, and does not reproduce locally.
/// A URL survives every hop by construction.
/// </para>
/// <para>
/// <b>Why deflated, then base64url.</b> Length is the binding constraint here, and a request is JSON that
/// says the same few names over and over: a page's whole batch deflates to about a tenth of its length,
/// where percent-encoding the JSON would add to it by about 1.84×. base64url has no reserved characters
/// to escape, so what the client writes is what the server reads. The deflated bytes are the sender's
/// own: two clients may spell one request as two URLs, and each has only to spell it the same way every
/// time, since the cache a URL is looked up in is that client's.
/// </para>
/// <para>
/// <b>Length is bounded, so this form is not always available.</b> 8 KB is the usual server and proxy
/// limit on a whole request line, and what exceeds it is rejected by whichever hop is strictest — as a
/// 414 or a 400, varying by deployment, or as a 404 from IIS's request filtering, whose default for a
/// query string alone is 2048. The budget a client stays inside of is the server's, carried on every
/// response in <see cref="WireFormat.UrlLimitHeader"/>; <see cref="MaxLength"/> is what a sender uses
/// until it has heard one. A query that does not fit is asked with <c>POST</c>, whose body has no such
/// limit. Nor is one past <see cref="MaxRequestLength"/> before it is deflated, which is where a server
/// stops inflating. A hop that refuses less than the server advertised answers without that header, which is how
/// a sender tells its refusal from the server's: the query is then re-asked with <c>POST</c>, and
/// nothing as long is asked as a URL again.
/// </para>
/// <para>
/// <b>What a URL exposes.</b> Everything in the request — including the constants a filter compares
/// against — lands in the access log of every hop, and in the <c>Referer</c> of whatever the page does
/// next. A query whose constants are sensitive on their own (an account number, a person's id) is one
/// to ask with <c>POST</c> regardless of length.
/// </para>
/// </remarks>
public static class QueryUrl
{
    /// <summary>The query-string parameter carrying the encoded request. Part of the wire contract.</summary>
    public const string Parameter = "q";

    /// <summary>
    /// The budget a sender uses before a server has told it one, and the default a server advertises.
    /// Deliberately well under the 8 KB request line that servers and proxies commonly cap: a URL
    /// carries more than the parameter, the limit is on the whole line, and the hop that enforces it is
    /// not the one being written against here.
    /// </summary>
    public const int MaxLength = 4096;

    /// <summary>
    /// The most bytes a request may be, before it is deflated, and still be asked as a URL. A short URL
    /// can inflate to a thousand times its length, so what a server will inflate has to have an end that
    /// does not depend on the URL's: a sender asks anything longer with <c>POST</c>, and a server
    /// refuses a URL that inflates past it.
    /// </summary>
    public const int MaxRequestLength = 64 * 1024;

    /// <summary>
    /// Whether <paramref name="encoded"/> is short enough to be asked as a URL under
    /// <paramref name="limit"/>. A limit of zero admits nothing, so a deployment that wants no URL form
    /// needs no special case here.
    /// </summary>
    public static bool WithinLimit(string encoded, int limit) =>
        encoded.Length <= limit;

    /// <summary>
    /// Whether a request of <paramref name="length"/> bytes could be asked as a URL under
    /// <paramref name="limit"/>, asked before anything is encoded. How short a request deflates is known
    /// only once it has been, so this answers for the two that need no trying: one past
    /// <see cref="MaxRequestLength"/>, and any at all where the limit admits nothing.
    /// </summary>
    public static bool CouldFit(int length, int limit) =>
        limit > 0 &&
        length <= MaxRequestLength;

    /// <summary>Encodes a request into its <see cref="Parameter"/> value.</summary>
    public static string Encode(QueryRequest request) =>
        Encode(ScryJson.SerializeToUtf8(request));

    /// <summary>Encodes a batch into its <see cref="Parameter"/> value.</summary>
    public static string Encode(QueryBatchRequest request) =>
        Encode(ScryJson.SerializeToUtf8(request));

    /// <summary>
    /// Encodes the serialized bytes of a request. Taken as bytes rather than as a request so a sender
    /// that already has them encodes exactly those, with no second serialization in between that could
    /// differ from what it meant to send.
    /// </summary>
    public static string Encode(ReadOnlySpan<byte> utf8)
    {
        using var deflated = new MemoryStream();

        // The smallest it can be made: a request is a few kilobytes at most, so the effort is nothing
        // beside a round trip, and the length is what decides whether it can be a URL.
        using (var deflate = new DeflateStream(deflated, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(utf8);
        }

        return Base64Url.EncodeToString(deflated.GetBuffer().AsSpan(0, (int) deflated.Length));
    }

    /// <summary>
    /// Decodes a <see cref="Parameter"/> value a client sent. Fails closed, as the rest of the wire
    /// does: anything that is not the encoding of a request this server can parse throws
    /// <see cref="ScryWireException"/> rather than producing a partial query.
    /// </summary>
    public static QueryRequest Decode(string? encoded) =>
        ScryJson.DeserializeRequest(Inflate(encoded));

    /// <summary>Decodes a <see cref="Parameter"/> value carrying a batch, as <see cref="Decode"/> does one carrying a query.</summary>
    public static QueryBatchRequest DecodeBatch(string? encoded) =>
        ScryJson.DeserializeBatchRequest(Inflate(encoded));

    [ReturnSyntax(Syntax.Json)]
    static byte[] Inflate(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded))
        {
            throw new ScryWireException($"The '{Parameter}' query parameter is required.");
        }

        // One byte past the most a request may be, so that reading the last of it says it is too long.
        var buffer = ArrayPool<byte>.Shared.Rent(MaxRequestLength + 1);
        try
        {
            using var inflate = new DeflateStream(new MemoryStream(Base64Url.DecodeFromChars(encoded)), CompressionMode.Decompress);
            var length = inflate.ReadAtLeast(buffer.AsSpan(0, MaxRequestLength + 1), MaxRequestLength + 1, throwOnEndOfStream: false);
            if (length > MaxRequestLength)
            {
                throw new ScryWireException($"The '{Parameter}' query parameter inflates past the {MaxRequestLength} bytes a request in a URL may be. Send it as a request body.");
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        catch (FormatException exception)
        {
            throw new ScryWireException($"The '{Parameter}' query parameter is not valid base64url.", exception);
        }
        catch (InvalidDataException exception)
        {
            throw new ScryWireException($"The '{Parameter}' query parameter is not a deflated request.", exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
