namespace Scry;

/// <summary>
/// The URL form of a request: the serialized <see cref="QueryRequest"/> base64url-encoded into one
/// query-string parameter, so a query can be asked with <c>GET</c> and answered by every cache between
/// the client and the server. Part of the wire contract.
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
/// <b>Why base64url rather than the JSON percent-encoded.</b> Length is the binding constraint here, and
/// percent-encoding JSON inflates it by about 1.84× where base64url costs 1.33×. base64url also has no
/// reserved characters to escape, so what the client writes is what the server reads.
/// </para>
/// <para>
/// <b>Length is bounded, so this form is not always available.</b> 8 KB is the usual server and proxy
/// limit on a whole request line, and what exceeds it is rejected by whichever hop is strictest — as a
/// 414 or a 400, varying by deployment, or as a 404 from IIS's request filtering, whose default for a
/// query string alone is 2048. The budget a client stays inside of is the server's, carried on every
/// response in <see cref="WireFormat.UrlLimitHeader"/>; <see cref="MaxLength"/> is what a sender uses
/// until it has heard one. A query that does not fit is asked with <c>POST</c>, whose body has no such
/// limit. A hop that refuses less than the server advertised answers without that header, which is how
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
    /// Whether <paramref name="encoded"/> is short enough to be asked as a URL under
    /// <paramref name="limit"/>. A limit of zero admits nothing, so a deployment that wants no URL form
    /// needs no special case here.
    /// </summary>
    public static bool WithinLimit(string encoded, int limit) =>
        encoded.Length <= limit;

    /// <summary>
    /// Whether a request of <paramref name="length"/> bytes could encode under <paramref name="limit"/>,
    /// asked before anything is encoded. Base64url spends four characters on every three bytes, so a
    /// request already past the budget is refused without the encoding — and the string it would
    /// have allocated, which on a browser's heap a large membership set makes worth not allocating.
    /// </summary>
    public static bool CouldFit(int length, int limit) =>
        Base64Url.GetEncodedLength(length) <= limit;

    /// <summary>Encodes a request into its <see cref="Parameter"/> value.</summary>
    public static string Encode(QueryRequest request) =>
        Encode(ScryJson.SerializeToUtf8(request));

    /// <summary>
    /// Encodes the serialized bytes of a request. Taken as bytes rather than as a request so a sender
    /// that already has them encodes exactly those, with no second serialization in between that could
    /// differ from what it meant to send.
    /// </summary>
    public static string Encode(ReadOnlySpan<byte> utf8) =>
        Base64Url.EncodeToString(utf8);

    /// <summary>
    /// Decodes a <see cref="Parameter"/> value a client sent. Fails closed, as the rest of the wire
    /// does: anything that is not base64url of a request this server can parse throws
    /// <see cref="ScryWireException"/> rather than producing a partial query.
    /// </summary>
    public static QueryRequest Decode(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded))
        {
            throw new ScryWireException($"The '{Parameter}' query parameter is required.");
        }

        byte[] utf8Json;
        try
        {
            utf8Json = Base64Url.DecodeFromChars(encoded);
        }
        catch (FormatException exception)
        {
            throw new ScryWireException($"The '{Parameter}' query parameter is not valid base64url.", exception);
        }

        return ScryJson.DeserializeRequest(utf8Json);
    }
}
