namespace Scry;

/// <summary>What a captured exchange was, decided from the request's shape and path.</summary>
public enum ScrySidecarKind
{
    /// <summary>A single query — GET with the encoded request in the URL, or POST with a JSON body.</summary>
    Query,

    /// <summary>A batch of queries POSTed to the batch endpoint.</summary>
    Batch,

    /// <summary>A streamed query. Its rows are never buffered, so only headers are recorded.</summary>
    Stream,

    /// <summary>An attachment fetch. Its bytes are never buffered, so only headers are recorded.</summary>
    Attachment,

    /// <summary>
    /// A live query. Its response never ends, so buffering it would hold the first answer back for
    /// ever; the request and the response headers are recorded, and the answers are not.
    /// </summary>
    Subscription,

    /// <summary>
    /// A command sent or asked for again by its id, or the commands this caller may send. A command
    /// answered at once is recorded whole; one answered as a stream of receipts is recorded to its
    /// headers, since the stream is read by the client above.
    /// </summary>
    Command,

    /// <summary>Traffic on the same HttpClient that is not a Scry exchange. Metadata only.</summary>
    Other,

    /// <summary>
    /// The caller's command mailbox being read, or outcomes being acknowledged. The mailbox's response
    /// never ends, so neither is buffered: the request and the response headers are recorded. What it
    /// told the client shows as the commands it listed, which the client reports.
    /// </summary>
    Mailbox
}
