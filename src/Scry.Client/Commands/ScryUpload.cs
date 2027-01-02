using System.Text.Json.Serialization;

namespace Scry;

/// <summary>
/// A file to send with a command: what it is called, what it holds, and where its bytes are read from as
/// they are sent. Set on the property a generated command has where the server's has a <c>ScryFile</c>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is read until the command is sent, and it is then read a buffer at a time, so a file is never in
/// memory whole unless it was given as an array. A browser is the exception: its <see cref="HttpClient"/>
/// holds a request's body in memory, unless the host turns request streaming on.
/// </para>
/// <para>
/// A command carrying one is sent over HTTP. Any other transport refuses it.
/// </para>
/// </remarks>
[JsonConverter(typeof(UploadConverter))]
public sealed class ScryUpload
{
    Func<CancellationToken, ValueTask<Stream>>? open;
    bool owned;

    /// <summary>
    /// A file read through <paramref name="open"/>, which is called once each time it is sent. The stream
    /// it answers with is disposed once read.
    /// </summary>
    /// <param name="name">What the file is called: a name, with no folder in it.</param>
    /// <param name="contentType">
    /// What the file holds, as <c>type/subtype</c>. Parameters, as in <c>text/plain; charset=utf-8</c>,
    /// are left off, and an empty one is sent as <c>application/octet-stream</c>.
    /// </param>
    /// <param name="length">
    /// How many bytes the file has, or null where that is not known. The server fails a command whose
    /// file turns out to have any other number.
    /// </param>
    /// <param name="open">Opens the file's bytes.</param>
    public ScryUpload(string name, string contentType, long? length, Func<CancellationToken, ValueTask<Stream>> open) :
        this(name, contentType, length, open, owned: true)
    {
    }

    ScryUpload(string name, string contentType, long? length, Func<CancellationToken, ValueTask<Stream>>? open, bool owned)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(contentType);
        Name = name;
        ContentType = Bare(contentType);
        Length = length;
        this.open = open;
        this.owned = owned;
    }

    /// <summary>A file on disk, opened each time it is sent.</summary>
    /// <param name="path">Where the file is.</param>
    /// <param name="contentType">What the file holds, as <c>type/subtype</c>.</param>
    /// <param name="name">What to call the file. Its own name where this is null.</param>
    public static ScryUpload FromFile(string path, string contentType, string? name = null) =>
        new(
            name ?? Path.GetFileName(path),
            contentType,
            new FileInfo(path).Length,
            _ => new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan)));

    /// <summary>A file already in memory.</summary>
    public static ScryUpload FromBytes(string name, string contentType, byte[] content) =>
        new(name, contentType, content.Length, _ => new(new MemoryStream(content, writable: false)));

    /// <summary>
    /// A file read from a stream of the caller's, which is left open. A stream that can seek is read from
    /// where it stands now, each time it is sent; one that cannot can be sent once.
    /// </summary>
    /// <param name="name">What the file is called: a name, with no folder in it.</param>
    /// <param name="contentType">What the file holds, as <c>type/subtype</c>.</param>
    /// <param name="content">The file's bytes. Not read until the command is sent.</param>
    /// <param name="length">
    /// How many bytes there are, for a stream that cannot seek and so cannot say. Null where that is not
    /// known, and the file is then sent without saying how long it is.
    /// </param>
    /// <remarks>
    /// The stream is being read for as long as the command is being sent, so it is disposed after
    /// <see cref="ScryClient.SendCommandAsync{TCommand}"/> has answered, and not before.
    /// </remarks>
    public static ScryUpload FromStream(string name, string contentType, Stream content, long? length = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.CanSeek)
        {
            var start = content.Position;
            return new(
                name,
                contentType,
                content.Length - start,
                _ =>
                {
                    content.Position = start;
                    return new(content);
                },
                owned: false);
        }

        var opened = 0;
        return new(
            name,
            contentType,
            length,
            _ =>
            {
                if (Interlocked.Exchange(ref opened, 1) == 1)
                {
                    throw new InvalidOperationException($"'{name}' has been sent once already, and was given as a stream that cannot be read again. Give it as one that can seek, or from a file or an array.");
                }

                return new(content);
            },
            owned: false);
    }

    /// <summary>What the file is called. The server refuses a name that is not one segment of a path.</summary>
    public string Name { get; }

    /// <summary>What the file holds, as <c>type/subtype</c>.</summary>
    public string ContentType { get; }

    /// <summary>How many bytes the file has, or null where that is not known before it is sent.</summary>
    public long? Length { get; }

    internal static ScryUpload Described(string name, string contentType, long? length) =>
        new(name, contentType, length, open: null, owned: false);

    internal async Task WriteTo(Stream destination, CancellationToken cancel)
    {
        if (open is null)
        {
            throw new InvalidOperationException($"'{Name}' is the description of a file that was sent, read back with the command that carried it. Its bytes were not kept, so it cannot be sent again.");
        }

        var content = await open(cancel).ConfigureAwait(false);
        try
        {
            await content.CopyToAsync(destination, cancel).ConfigureAwait(false);
        }
        finally
        {
            if (owned)
            {
                await content.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // A browser's file often says more than its type, or nothing at all, and the server takes a type alone.
    static string Bare(string contentType)
    {
        var end = contentType.IndexOf(';');
        var bare = (end < 0 ? contentType : contentType[..end]).Trim();
        if (bare.Length == 0)
        {
            return "application/octet-stream";
        }

        return bare;
    }
}
