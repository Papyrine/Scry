namespace Scry;

/// <summary>
/// Thrown when a query request or response cannot be parsed. The (de)serializer fails closed:
/// unknown type discriminators and malformed payloads never produce a partial query.
/// </summary>
public sealed class ScryWireException :
    Exception
{
    /// <summary>
    /// The most of a message that is kept. A parse failure often quotes the request's own text — an
    /// enum name, a property name — so an unbounded message would hand a client a way to have its own
    /// megabytes echoed into the response body, the audit trail, and the trace.
    /// </summary>
    public const int MaxMessageLength = 1024;

    public ScryWireException(string message) :
        base(Bounded(message))
    {
    }

    public ScryWireException(string message, Exception inner) :
        base(Bounded(message), inner)
    {
    }

    static string Bounded(string message)
    {
        if (message.Length <= MaxMessageLength)
        {
            return message;
        }

        return string.Concat(message.AsSpan(0, MaxMessageLength), "…");
    }
}
