namespace Scry;

/// <summary>
/// Reports that the server has moved on from this client: its queryable surface no longer matches the
/// one the client was generated against, or it is on a newer wire format than the client writes.
/// Raised by <see cref="ScryClient.SchemaStaleDetected"/>.
/// </summary>
/// <param name="ClientStamp">
/// The schema stamp the client was generated with. The same as <paramref name="ServerStamp"/> where
/// only the wire format has moved, and empty for a client that was given none.
/// </param>
/// <param name="ServerStamp">
/// The schema stamp the server advertised. Empty where no response has carried one.
/// </param>
public sealed record SchemaDrift(string ClientStamp, string ServerStamp)
{
    /// <summary>
    /// The wire format version the server advertised, which is a newer one than the client's where it
    /// is greater than <see cref="WireFormat.Version"/>.
    /// </summary>
    public int ServerWireVersion { get; init; } = 1;
}
