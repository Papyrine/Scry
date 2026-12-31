/// <summary>
/// The key every node holds in common. Scry seals a paging cursor with it and signs a cached answer's
/// tag with it, and the gateway sends a caller's next request to whichever node is free: a node with
/// a key of its own would refuse a cursor another node issued, and answer a tag it did not sign in full.
/// </summary>
static class SharedKey
{
    public const string Setting = "Brindle:CursorKey";

    // The length of key the sealing uses. A shorter secret would be hashed up to it, and be no
    // stronger for that.
    const int length = 32;

    // begin-snippet: brindleSharedKey
    public static byte[]? Read(IConfiguration configuration, IHostEnvironment environment)
    {
        if (configuration[Setting] is not {Length: > 0} text)
        {
            // One node on a developer's machine. Null leaves Scry to make a key for the process,
            // which is right for a process that is the whole deployment.
            if (environment.IsDevelopment())
            {
                return null;
            }

            throw new InvalidOperationException(
                $"{Setting} is not set. Every node needs the same {length} random bytes there, in base64: " +
                "a page's cursor is sealed with them, and a node holding other bytes refuses it.");
        }

        var key = new byte[length];
        if (!Convert.TryFromBase64String(text, key, out var written) ||
            written != length)
        {
            throw new InvalidOperationException($"{Setting} must be {length} bytes in base64. It is not.");
        }

        return key;
    }
    // end-snippet
}
