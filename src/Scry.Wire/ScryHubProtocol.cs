namespace Scry;

/// <summary>
/// What a hub transport calls: the method names the two ends of it agree on. Here, where both ends
/// can see them, because neither references the other.
/// </summary>
/// <remarks>
/// Every method takes the request as the JSON the HTTP endpoints take, and answers with the JSON they
/// answer with — as a string, so that it is this library's reader and writer that touch it and never
/// the hub's own. A failure is the one thing a hub has no status line to say, so it is answered as a
/// <see cref="ScryStream.Error"/> marker carrying its <see cref="ScryStreamMarker.Code"/>: a single
/// answer that is one, or the last item of a stream.
/// </remarks>
public static class ScryHubProtocol
{
    /// <summary>One query, one response.</summary>
    public const string Query = "Query";

    /// <summary>Several queries, one response.</summary>
    public const string Batch = "Batch";

    /// <summary>One query, streamed as the lines the stream endpoint writes — markers included.</summary>
    public const string Stream = "Stream";

    /// <summary>One query, answered again whenever its answer changes: a stream of responses.</summary>
    public const string Subscribe = "Subscribe";

    /// <summary>
    /// One command, answered with a stream of receipts: the final one alone where the command finished
    /// within the sync window, otherwise a pending one and then the final one.
    /// </summary>
    public const string Command = "Command";

    /// <summary>A command already sent, asked for again by its id: the same stream of receipts.</summary>
    public const string Receipt = "Receipt";

    /// <summary>The commands this caller may send, as the capabilities endpoint answers.</summary>
    public const string Capabilities = "Capabilities";

    /// <summary>The caller's command mailbox, as a stream of <see cref="CommandMailbox"/> documents.</summary>
    public const string Mailbox = "Mailbox";

    /// <summary>A <see cref="CommandAcknowledgement"/>, answered with nothing.</summary>
    public const string Acknowledge = "Acknowledge";
}
