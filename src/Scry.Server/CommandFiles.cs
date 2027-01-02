using HttpMultipart;

/// <summary>
/// The files following a command in the request that sent it: handed to the command's handler one after
/// another, as they arrive, and held to what was said of them.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here reads ahead. A file is read when the handler reads it, through a buffer of
/// <see cref="BufferSize"/> bytes, so what a command carries is never in memory whole.
/// </para>
/// <para>
/// A file that was cut short, that is not the length it was said to be, or that is larger than its
/// property takes fails the command, whatever the handler does about it: the failure is kept here, and
/// <see cref="Finish"/> throws it before anything the handler did is saved.
/// </para>
/// </remarks>
sealed class CommandFiles(MultipartReader reader)
{
    /// <summary>How much of a request is buffered at a time.</summary>
    public const int BufferSize = 16 * 1024;

    /// <summary>The longest boundary a body may be framed by, which is what RFC 2046 allows one.</summary>
    public const int MaxBoundaryLength = 70;

    List<(CommandFileMeta Meta, ScryFile File)> files = [];
    Content? current;
    int reached = -1;
    bool over;
    Func<ScryCommandException>? failed;

    /// <summary>
    /// Holds a command and what follows it to each other: a command describing a file is followed by
    /// one, and nothing follows a command that describes none. So a command is sent in one form only,
    /// and a transport with no way to carry a file refuses one here rather than losing it.
    /// </summary>
    public static void Expect(CommandMeta meta, object command, CommandFiles? following)
    {
        var described = new List<(CommandFileMeta Meta, ScryFile File)>();
        foreach (var declared in meta.Files)
        {
            if (declared.Of(command) is { } file)
            {
                described.Add((declared, file));
            }
        }

        if (following is null)
        {
            if (described.Count > 0)
            {
                throw new ScryValidationException($"Command '{meta.Name}' describes the file '{described[0].Meta.Name}', which did not come with it. A command carrying a file is sent over HTTP, as multipart/mixed: the command first, and its files after it.");
            }

            return;
        }

        if (described.Count == 0)
        {
            throw new ScryValidationException($"Command '{meta.Name}' was sent as multipart/mixed and describes no file. A command carrying no file is sent as application/json.");
        }

        following.files = described;
    }

    /// <summary>Lets the command's handler open its files. Called once the command has been accepted.</summary>
    public void Attach()
    {
        for (var i = 0; i < files.Count; i++)
        {
            var index = i;
            files[i].File.ReadFrom(_ => Open(index, _));
        }
    }

    /// <summary>
    /// Reads whatever the handler did not, and throws where any of it is not what it was said to be.
    /// What makes a command that completed one whose files all arrived whole, read or not.
    /// </summary>
    public async Task Finish(Cancel cancel)
    {
        if (failed is null)
        {
            await Reach(files.Count - 1, cancel);
            await Drain(current!, cancel);
        }

        ThrowIfFailed();
    }

    /// <summary>Throws the failure of a file, where one failed: what the command is answered with.</summary>
    public void ThrowIfFailed()
    {
        if (failed is not null)
        {
            throw failed();
        }
    }

    /// <summary>
    /// Ends the reading: the request is about to be answered, and nothing may read it after. The
    /// reader is not disposed, which would hand its buffer to somebody else while a stream a handler
    /// left running could still be writing to it.
    /// </summary>
    public void End() =>
        over = true;

    async ValueTask<Stream> Open(int index, Cancel cancel)
    {
        var name = files[index].Meta.Property.Name;
        if (over)
        {
            throw new InvalidOperationException($"The file '{name}' cannot be opened once its command's handler has returned: it is read off the request, which is over.");
        }

        ThrowIfFailed();
        if (index <= reached)
        {
            throw new InvalidOperationException($"The file '{name}' has been opened, or passed over by opening one after it. A file is read as it arrives, so it is read once, and a command's files in the order of their properties' names. Copy what has to be read again.");
        }

        await Reach(index, cancel);
        return current!;
    }

    // Moves on to a file, reading to the end of every one before it: a part is reached only by reading
    // what comes before it, and one that was passed over is checked as one that was read is.
    async Task Reach(int index, Cancel cancel)
    {
        while (reached < index)
        {
            if (current is not null)
            {
                await Drain(current, cancel);
            }

            current = await Next(files[reached + 1], cancel);
            reached++;
        }
    }

    async Task<Content> Next((CommandFileMeta Meta, ScryFile File) file, Cancel cancel)
    {
        var (meta, described) = file;
        MultipartSection? section;
        try
        {
            section = await reader.ReadNextSectionAsync(cancel);
        }
        catch (Exception exception)
            when (exception is IOException or InvalidDataException)
        {
            throw Fail(meta, $"The file '{meta.Property.Name}' did not arrive.");
        }

        if (section is null)
        {
            throw Fail(meta, $"The file '{meta.Property.Name}' was not sent.");
        }

        if (section.ContentType != "application/octet-stream" ||
            section.Headers?.GetValueOrDefault(ScryCommandProtocol.FileHeader) != meta.Name)
        {
            throw Fail(meta, $"The file '{meta.Property.Name}' was expected, and something else was sent in its place.");
        }

        return new(this, meta, described.Length, section.Body);
    }

    static async Task Drain(Content content, Cancel cancel)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (await content.ReadAsync(buffer, cancel) > 0)
            {
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    async ValueTask<int> Read(Content content, Memory<byte> buffer, Cancel cancel)
    {
        ThrowIfFailed();
        if (over ||
            content != current)
        {
            throw new ObjectDisposedException(content.Meta.Property.Name, "A command's file is read until the one after it is opened, or its handler returns.");
        }

        if (content.Ended ||
            buffer.Length == 0)
        {
            return 0;
        }

        var (meta, name) = (content.Meta, content.Meta.Property.Name);
        int count;
        try
        {
            count = await content.Body.ReadAsync(buffer, cancel);
        }
        catch (Exception exception)
            when (exception is IOException or InvalidDataException)
        {
            throw Fail(meta, $"The file '{name}' was cut short.");
        }

        content.Arrived += count;
        if (content.Arrived > meta.MaxBytes)
        {
            throw Fail(meta, CommandFileRules.TooLarge(name, meta.MaxBytes));
        }

        if (content.Said is { } said &&
            (content.Arrived > said || (count == 0 && content.Arrived < said)))
        {
            throw Fail(meta, $"The file '{name}' is not the {said} bytes it was said to be.");
        }

        if (count > 0)
        {
            return count;
        }

        // Its end is what whoever reads it takes as having the whole of it, so the last file's is told
        // only once the body has been seen to end there too.
        if (reached == files.Count - 1)
        {
            await EndOfBody(meta, cancel);
        }

        content.Ended = true;
        return 0;
    }

    async Task EndOfBody(CommandFileMeta last, Cancel cancel)
    {
        MultipartSection? section;
        try
        {
            section = await reader.ReadNextSectionAsync(cancel);
        }
        catch (Exception exception)
            when (exception is IOException or InvalidDataException)
        {
            throw Fail(last, $"The file '{last.Property.Name}' was cut short.");
        }

        if (section is not null)
        {
            throw Fail(last, $"Something else was sent after the file '{last.Property.Name}', which is the last the command describes.");
        }
    }

    // Kept as what makes the exception rather than as one: it is thrown wherever a file is next read
    // and again once the handler has returned, and an exception thrown twice carries the first's trace.
    ScryCommandException Fail(CommandFileMeta meta, string message)
    {
        failed = () => new(
            message,
            [
                new(message)
                {
                    Member = meta.Property.Name
                }
            ]);
        return failed();
    }

    /// <summary>
    /// One file's bytes. Forward only, and asynchronously: a synchronous read of a request blocks a
    /// thread for as long as the sender takes.
    /// </summary>
    sealed class Content(CommandFiles files, CommandFileMeta meta, long? said, Stream body) :
        Stream
    {
        public CommandFileMeta Meta => meta;

        public Stream Body => body;

        /// <summary>How many bytes the sender said the file has, where it said.</summary>
        public long? Said => said;

        public long Arrived { get; set; }

        public bool Ended { get; set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length =>
            throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, Cancel cancellationToken = default) =>
            files.Read(this, buffer, cancellationToken);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, Cancel cancellationToken) =>
            files.Read(this, buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("A command's file is read asynchronously: with ReadAsync, or CopyToAsync.");

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override void Flush()
        {
        }
    }
}
