/// <summary>
/// The body of a command carrying files: the command's JSON, and then each file's bytes as they are read,
/// framed as <c>multipart/mixed</c>. Mirrored by the TypeScript client's <c>upload.ts</c>.
/// </summary>
/// <remarks>
/// The JSON is first so that the server decides everything it can refuse the command for before it reads a
/// file. Written here rather than with <see cref="MultipartContent"/>, which reads the length of every
/// part before it sends one and has no way to say when the last has gone.
/// </remarks>
sealed class UploadContent :
    HttpContent
{
    IReadOnlyList<CommandUploads.Upload> uploads;
    byte[] head;
    List<byte[]> parts;
    byte[] end;
    TaskCompletionSource sent = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The command's own JSON: what a debug log shows of the body, having no use for the rest.</summary>
    [Json]
    public byte[] Command { get; }

    /// <summary>Completes once every file has been read and handed to the connection. Never faults.</summary>
    public Task Sent => sent.Task;

    public UploadContent([Json] byte[] command, IReadOnlyList<CommandUploads.Upload> uploads)
    {
        this.uploads = uploads;
        Command = command;

        // Random and long, so nothing in a file can be mistaken for it, by accident or by design.
        var boundary = $"{ScryBinary.BoundaryPrefix}{Guid.NewGuid():N}";
        head = [.. Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Type: application/json\r\n\r\n"), .. command];
        parts =
        [
            .. uploads.Select(_ => Encoding.UTF8.GetBytes($"\r\n--{boundary}\r\nContent-Type: {ScryBinary.PartContentType}\r\n{ScryCommandProtocol.FileHeader}: {_.Key}\r\n\r\n"))
        ];
        end = Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n");
        Headers.ContentType = new(ScryBinary.ContentType)
        {
            Parameters =
            {
                new("boundary", boundary)
            }
        };
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, Cancel.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, Cancel cancellationToken)
    {
        await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < uploads.Count; i++)
        {
            await stream.WriteAsync(parts[i], cancellationToken).ConfigureAwait(false);
            await uploads[i].File.WriteTo(stream, cancellationToken).ConfigureAwait(false);
        }

        await stream.WriteAsync(end, cancellationToken).ConfigureAwait(false);
        sent.TrySetResult();
    }

    // Said where every file's length is, and sent in chunks where one is not.
    protected override bool TryComputeLength(out long length)
    {
        length = head.Length + end.Length;
        for (var i = 0; i < uploads.Count; i++)
        {
            if (uploads[i].File.Length is not { } file)
            {
                length = 0;
                return false;
            }

            length += parts[i].Length + file;
        }

        return true;
    }
}
