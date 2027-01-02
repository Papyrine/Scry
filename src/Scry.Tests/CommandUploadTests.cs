/// <summary>
/// Files sent with a command by the C# client, to a server that takes them: what leaves the client, when
/// it is read, what is refused before anything is sent, and what becomes of a send that stops part-way.
/// </summary>
public class CommandUploadTests
{
    [Test]
    public async Task ACommandSendsItsFiles()
    {
        await using var host = await UploadHost.Start("UploadSent");
        Dictionary<string, string> arrived = [];
        host.Script.Reading = async (command, _, cancel) =>
        {
            foreach (var file in new[] {command.Cover!, command.Scan})
            {
                using var reader = new StreamReader(await file.OpenAsync(cancel));
                arrived[$"{file.Name} {file.ContentType} {file.Length}"] = await reader.ReadToEndAsync(cancel);
            }
        };
        var client = Client(host);

        var outcome = await client.SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = ScryUpload.FromBytes("lease.pdf", "application/pdf", "%PDF-1.7"u8.ToArray()),
                Cover = ScryUpload.FromStream("cover.txt", "text/plain; charset=utf-8", new OneWay("Cover"u8.ToArray()))
            });

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(client.PendingWork.Items).IsEmpty();
            await Assert.That(arrived["cover.txt text/plain "]).IsEqualTo("Cover");
            await Assert.That(arrived["lease.pdf application/pdf 8"]).IsEqualTo("%PDF-1.7");
        }
    }

    // The bytes are read from their source no faster than the server takes them: with the handler holding
    // still, the source has given what the buffers between them hold and no more.
    [Test]
    public async Task AFileIsReadAsItIsSent()
    {
        const long length = 20_000_000;
        await using var host = await UploadHost.Start("UploadStreamed");
        var source = new MadeFile(length);
        long received = 0;
        long ahead = 0;
        host.Script.Reading = async (command, _, cancel) =>
        {
            await using var scan = await command.Scan.OpenAsync(cancel);
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await scan.ReadAsync(buffer, cancel)) > 0)
            {
                received += count;
                ahead = Math.Max(ahead, source.Given - received);
            }
        };

        var outcome = await Client(host).SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new("lease.pdf", "application/pdf", length, _ => new(source))
            });

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(received).IsEqualTo(length);
            await Assert.That(ahead).IsLessThan(1_000_000);
            await Assert.That(source.Disposed).IsTrue();
        }
    }

    // What the server would refuse by what is said of the files is refused before one is opened, in the
    // server's words and as the outcome it would have been.
    [Test]
    public async Task AFileTheServerWouldNotTakeIsNotSent()
    {
        var opened = false;
        var stub = new CommandStub();
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new(
                    "lease.pdf",
                    "application/pdf",
                    20_000_001,
                    _ =>
                    {
                        opened = true;
                        return new(Stream.Null);
                    }),
                Cover = ScryUpload.FromBytes("../cover.txt", "text/plain", [])
            });

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Errors!.Select(_ => (_.Member, _.Message)))
                .IsEquivalentTo(
                    [
                        ((string?) "Cover", "The name of the file 'Cover' is not one that can be taken. A name is at most 255 characters, and holds no slash and no control character."),
                        ("Scan", "The file 'Scan' may be at most 20000000 bytes.")
                    ],
                    CollectionOrdering.Matching);
            await Assert.That(outcome.Error).IsEqualTo("The payload of command 'ScanContract' is not valid: The name of the file 'Cover' is not one that can be taken. A name is at most 255 characters, and holds no slash and no control character. The file 'Scan' may be at most 20000000 bytes.");
            await Assert.That(opened).IsFalse();
            await Assert.That(stub.Requests).IsEmpty();
            await Assert.That(client.PendingWork.Items).IsEmpty();
        }
    }

    // The same refusal, from a server asked by a client with no limits to go by: one outcome either way.
    [Test]
    public async Task AServersRefusalOfAFileIsTheSameOutcome()
    {
        await using var host = await UploadHost.Start("UploadRefused");

        var outcome = await Client(host).SendCommandAsync(
            new SendUnlimitedScan
            {
                ContractId = 1,
                Scan = ScryUpload.FromBytes("lease.zip", "application/zip", "zip"u8.ToArray())
            });

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Errors!.Single().Member).IsEqualTo("Scan");
            await Assert.That(outcome.Error).IsEqualTo("The payload of command 'ScanContract' is not valid: The file 'Scan' has to be application/pdf or image/*.");
        }
    }

    // The wait is for the server to do its work, so it begins once the server has the whole of it: a slow
    // line is not a slow command.
    [Test]
    public async Task TheWaitBeginsOnceTheFilesAreSent()
    {
        await using var host = await UploadHost.Start("UploadSlow");
        var client = Client(host);
        client.CommandWait = TimeSpan.FromMilliseconds(50);
        var source = new HeldFile("Scan"u8.ToArray());

        var sending = client.SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new("lease.pdf", "application/pdf", 4, _ => new(source))
            });
        await source.Reached.WaitAsync(patience);
        await Task.Delay(300);
        var early = sending.IsCompleted;
        var listed = client.PendingWork.Items.Count;
        source.Release();
        var outcome = await sending.WaitAsync(patience);
        var final = await outcome.Completion.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(early).IsFalse();
            await Assert.That(listed).IsEqualTo(0);
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(host.Document()).IsEquivalentTo("Scan"u8.ToArray(), CollectionOrdering.Matching);
        }
    }

    // Refused while most of the file is still to come, over a real connection: the server has answered and
    // reads no more, and the client hears why rather than that its connection broke.
    [Test]
    public async Task ARefusalIsHeardWhileTheFileIsStillBeingSent()
    {
        await using var host = await UploadHost.Start("UploadRefusedEarly", socket: true);
        host.Switches.Shut = true;
        var source = new MadeFile(20_000_000);

        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => Client(host).SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new("lease.pdf", "application/pdf", 20_000_000, _ => new(source))
            }));
    }

    // A caller stopping while its files are being sent is handed back what they were being read from, and
    // the command it half sent is one the server fails. Over a socket, since a test server in memory does
    // not tell what it is copying that the request was stopped.
    [Test]
    public async Task ASendStoppedPartWaySendsNoCommand()
    {
        await using var host = await UploadHost.Start("UploadStopped", socket: true);
        var client = Client(host);
        using var stopping = new CancelSource();
        // Enough of the file, before it holds, that the client has sent the command and some of it.
        var source = new HeldFile("Scan"u8.ToArray(), first: new byte[200_000]);

        var sending = client.SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new("lease.pdf", "application/pdf", 200_004, _ => new(source))
            },
            stopping.Token);
        await source.Reached.WaitAsync(patience);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        await stopping.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));
        var disposed = source.Disposed;
        await WaitFor(() => host.Audited.Count == 1);

        using (Assert.Multiple())
        {
            await Assert.That(disposed).IsTrue();
            await Assert.That(client.PendingWork.Items).IsEmpty();
            await Assert.That(host.Audited.Single().Outcome).IsNotEqualTo(ScryQueryOutcome.Success);
            await Assert.That(host.Document()).IsNull();
        }
    }

    // A source that fails is the send failing, and the command with it: the server was sent part of a file.
    [Test]
    public async Task AFileThatCannotBeReadFailsTheSend()
    {
        await using var host = await UploadHost.Start("UploadUnreadable");

        var exception = await Assert.ThrowsAsync<Exception>(() => Client(host).SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = new("lease.pdf", "application/pdf", 4, _ => throw new UnauthorizedAccessException("The file is locked."))
            }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.ToString()).Contains("The file is locked.");
            await Assert.That(host.Document()).IsNull();
        }
    }

    [Test]
    public async Task ATransportOtherThanHttpRefusesAFile()
    {
        var sent = false;
        var client = new ScryClient(
            (_, _) => throw new("Not asked."),
            commandTransport: (_, _) =>
            {
                sent = true;
                return AsyncEnumerable.Empty<CommandReceipt>();
            });

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => client.SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = ScryUpload.FromBytes("lease.pdf", "application/pdf", [1])
            }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).Contains("'ScanContract' carries a file, which this client's transport does not send.");
            await Assert.That(sent).IsFalse();
        }
    }

    // A command with its file left out is as any other is, and sent as one.
    [Test]
    public async Task ACommandWithNoFileIsSentAsJson()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed));

        await stub.Client().SendCommandAsync(
            new SendUnlimitedScan
            {
                ContractId = 1
            });

        await Assert.That(stub.Sent.Single().Payload.GetRawText()).IsEqualTo("""{"contractId":1}""");
    }

    [Test]
    public async Task AStreamThatCannotSeekIsSentOnce()
    {
        await using var host = await UploadHost.Start("UploadOnce");
        var client = Client(host);
        var command = new SendScan
        {
            ContractId = 1,
            Scan = ScryUpload.FromStream("lease.pdf", "application/pdf", new OneWay("Scan"u8.ToArray()), 4)
        };
        var content = new MemoryStream("xxScan"u8.ToArray())
        {
            Position = 2
        };
        var again = new SendScan
        {
            ContractId = 1,
            Scan = ScryUpload.FromStream("lease.pdf", "application/pdf", content)
        };

        await client.SendCommandAsync(command);
        var exception = await Assert.ThrowsAsync<Exception>(() => client.SendCommandAsync(command));
        // One that can is read again from where it stood, and is the caller's to dispose.
        await client.SendCommandAsync(again);
        await client.SendCommandAsync(again);

        using (Assert.Multiple())
        {
            await Assert.That(exception!.ToString()).Contains("'lease.pdf' has been sent once already");
            await Assert.That(host.Document()).IsEquivalentTo("Scan"u8.ToArray(), CollectionOrdering.Matching);
            await Assert.That(content.CanRead).IsTrue();
        }
    }

    [Test]
    public async Task AFileOnDiskIsSentUnderItsOwnName()
    {
        await using var host = await UploadHost.Start("UploadDisk");
        using var directory = new TempDirectory();
        var path = Path.Combine(directory, "lease.pdf");
        await File.WriteAllTextAsync(path, "On disk");

        var upload = ScryUpload.FromFile(path, "application/pdf");
        await Client(host).SendCommandAsync(
            new SendScan
            {
                ContractId = 1,
                Scan = upload
            });

        using (Assert.Multiple())
        {
            await Assert.That(upload.Name).IsEqualTo("lease.pdf");
            await Assert.That(upload.Length).IsEqualTo(7);
            await Assert.That(ScryUpload.FromFile(path, "", "renamed.pdf").Name).IsEqualTo("renamed.pdf");
            await Assert.That(ScryUpload.FromFile(path, "").ContentType).IsEqualTo("application/octet-stream");
            await Assert.That(host.Document()).IsEquivalentTo("On disk"u8.ToArray(), CollectionOrdering.Matching);
        }
    }

    // What the mailbox keeps of a command says what its file was called, for a label to show, and has
    // none of the file to send again.
    [Test]
    public async Task AFileReadBackIsItsDescriptionAlone()
    {
        var sent = new SendScan
        {
            ContractId = 1,
            Scan = ScryUpload.FromBytes("lease.pdf", "application/pdf", "Scan"u8.ToArray())
        };

        var json = JsonSerializer.Serialize(sent, ScryJson.Options);
        var read = JsonSerializer.Deserialize<SendScan>(json, ScryJson.Options)!;

        using (Assert.Multiple())
        {
            await Assert.That(json).IsEqualTo("""{"contractId":1,"scan":{"name":"lease.pdf","contentType":"application/pdf","length":4}}""");
            await Assert.That(read.Scan.Name).IsEqualTo("lease.pdf");
            await Assert.That(read.Scan.Length).IsEqualTo(4);
            await Assert.That(async () => await read.Scan.WriteTo(Stream.Null, Cancel.None)).ThrowsExactly<InvalidOperationException>();
        }
    }

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static ScryClient Client(UploadHost host)
    {
        var client = ScryClient.ForHttp(host.Http(), "/api/query");
        client.CommandWait = patience;
        return client;
    }

    static async Task WaitFor(Func<bool> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(patience);
            await Task.Delay(10);
        }
    }

    /// <summary>A stream read forward alone, as what comes off a socket is.</summary>
    class OneWay(byte[] content) :
        MemoryStream(content, writable: false)
    {
        public override bool CanSeek => false;

        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    /// <summary>A file that gives its first bytes, and then waits to be let go or to be stopped.</summary>
    sealed class HeldFile(byte[] content, byte[]? first = null) :
        OneWay(content)
    {
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reached => reached.Task;

        public void Release() =>
            released.TrySetResult();

        public override async Task CopyToAsync(Stream destination, int bufferSize, Cancel cancellationToken)
        {
            await destination.WriteAsync(first ?? [], cancellationToken);
            reached.TrySetResult();
            await released.Task.WaitAsync(cancellationToken);
            await base.CopyToAsync(destination, bufferSize, cancellationToken);
        }
    }

    /// <summary>A file of any size that is in memory nowhere, and says how much of it has been read.</summary>
    sealed class MadeFile(long length) :
        Stream
    {
        long given;

        public long Given => Interlocked.Read(ref given);

        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, Cancel cancellationToken = default)
        {
            var count = (int) Math.Min(buffer.Length, length - given);
            buffer.Span[..count].Fill(7);
            Interlocked.Add(ref given, count);
            return new(count);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}

/// <summary>The command as the generator writes it for a client.</summary>
[ScryCommand("ScanContract", Target = "Contract", Keys = ["ContractId"])]
public sealed class SendScan
{
    public int ContractId { get; init; }

    [ScryUploadLimit(100_000L)]
    public ScryUpload? Cover { get; init; }

    [ScryUploadLimit(20_000_000L, "application/pdf", "image/*")]
    public ScryUpload Scan { get; init; } = null!;
}

/// <summary>The same with nothing said of what the server takes, as a class written by hand may be.</summary>
[ScryCommand("ScanContract", Target = "Contract", Keys = ["ContractId"])]
public sealed class SendUnlimitedScan
{
    public int ContractId { get; init; }

    public ScryUpload? Scan { get; init; }
}
