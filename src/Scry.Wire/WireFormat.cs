namespace Scry;

/// <summary>Wire format version constants.</summary>
public static class WireFormat
{
    /// <summary>The current wire format version.</summary>
    public const int Version = 1;

    /// <summary>
    /// The HTTP response header carrying the server's schema stamp. A successful response also carries
    /// it in the body (<see cref="QueryResponse.Stamp"/>, the channel every non-HTTP transport uses);
    /// the header additionally covers error responses, where there is no body to read it from. Part of
    /// the wire contract.
    /// </summary>
    public const string SchemaStampHeader = "Scry-Schema-Stamp";

    /// <summary>
    /// The HTTP response header carrying the longest encoded query this server wants asked as a URL,
    /// as a decimal integer. Written on every response, so a client learns it from whatever it asked
    /// first and never has to be told out of band. Advisory: a request over the limit is still answered,
    /// because the ceiling being described belongs to the hops in between rather than to this server.
    /// Zero says this deployment maps no GET route at all. Part of the wire contract.
    /// </summary>
    public const string UrlLimitHeader = "Scry-Url-Limit";
}
