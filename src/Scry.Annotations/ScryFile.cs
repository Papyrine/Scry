namespace Scry;

/// <summary>
/// A file a command carries: what its sender says of it, and its bytes as a stream. Declared as a
/// property of a <c>[Command]</c> class, with <see cref="CommandFileAttribute"/> saying what it takes.
/// </summary>
/// <remarks>
/// <para>
/// Unlike a <c>byte[]</c> property, which is sent inside the command's JSON and held whole, a file follows
/// the JSON as raw bytes and is read as it arrives. So everything the command can be refused for is
/// decided before any of it is read, and it is never in memory whole.
/// </para>
/// <para>
/// <see cref="Name"/>, <see cref="ContentType"/> and <see cref="Length"/> are claims by the sender. They
/// are all that is ever kept of a file: the command mailbox and the audit trail have them, and not the
/// bytes.
/// </para>
/// </remarks>
public sealed class ScryFile
{
    Func<CancellationToken, ValueTask<Stream>>? open;

    /// <summary>
    /// A file read through <paramref name="open"/>: for a handler's own test, and for whatever carries a
    /// command to be handled somewhere other than the request that sent it.
    /// </summary>
    public ScryFile(string name, string contentType, long? length, Func<CancellationToken, ValueTask<Stream>> open) :
        this(name, contentType, length) =>
        this.open = open;

    internal ScryFile(string name, string contentType, long? length)
    {
        Name = name;
        ContentType = contentType;
        Length = length;
    }

    /// <summary>
    /// What the sender says the file is called. Held to one segment of a path with no character that hides
    /// what it says, so it is safe to show. It is not safe to store a file under: use a name of the
    /// server's own making.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// What the sender says the file holds, as <c>type/subtype</c>: one of the types the property takes,
    /// where it names any. Says nothing about what the bytes are.
    /// </summary>
    public string ContentType { get; }

    /// <summary>
    /// How many bytes the sender says the file has, or null where it did not say. A file that turns out to
    /// have any other number fails the command.
    /// </summary>
    public long? Length { get; }

    /// <summary>
    /// The file's bytes, as they arrive: a stream read forward, once, and asynchronously. It ends only
    /// where the file did, and throws where what was sent stopped short, so whoever reads to its end has
    /// the whole file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the command's handler can open a file. Before it runs, in a policy, a validator or a rule of
    /// the command's own class, this throws: whether a command is taken is settled before its files are read.
    /// </para>
    /// <para>
    /// A file is read off the request itself, so it is opened once, and a command with several is read in
    /// the order of its properties' names: opening one passes over those before it.
    /// </para>
    /// </remarks>
    public ValueTask<Stream> OpenAsync(CancellationToken cancel = default)
    {
        if (open is null)
        {
            throw new InvalidOperationException($"'{Name}' cannot be opened here. A command's files are read by its handler, once the command has been accepted: a policy, a validator and a rule on the command's class decide by what is said of a file, and not by what is in it.");
        }

        return open(cancel);
    }

    // What the server reads the file off once the command has been accepted.
    internal void ReadFrom(Func<CancellationToken, ValueTask<Stream>> content) =>
        open = content;
}
