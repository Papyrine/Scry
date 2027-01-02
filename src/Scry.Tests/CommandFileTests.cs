/// <summary>
/// Files carried by a command, as the server takes them: read off the request as they arrive and never
/// held, everything the command can be refused for settled with them unread, and a command whose files did
/// not arrive as they were described failed with nothing it did kept. Each body is made by hand, since a
/// client's own is always well made.
/// </summary>
public class CommandFileTests
{
    [Test]
    public async Task AFileArrivesAsItWasSent()
    {
        await using var host = await UploadHost.Start("FileArrives");
        var content = Encoding.UTF8.GetBytes("%PDF-1.7\r\n--scry-test\r\n--\r\n\0\u00ff");

        var answer = await host.Scan(UploadBody.Scan(UploadPart.Of("scan", content)));

        using (Assert.Multiple())
        {
            await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Document()).IsEquivalentTo(content, CollectionOrdering.Matching);
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Success);
        }
    }

    // What the handler is told of a file is what its sender said, and the files are read in the order of
    // their names: the cover first, though it is declared second.
    [Test]
    public async Task TheHandlerIsToldWhatTheSenderSaid()
    {
        await using var host = await UploadHost.Start("FileTold");
        List<string> told = [];
        host.Script.Reading = async (command, _, cancel) =>
        {
            foreach (var file in new[] {command.Cover!, command.Scan})
            {
                using var reader = new StreamReader(await file.OpenAsync(cancel));
                told.Add($"{file.Name} {file.ContentType} {file.Length}: {await reader.ReadToEndAsync(cancel)}");
            }
        };
        var body = new UploadBody(
            new JsonObject
            {
                ["contractId"] = 1,
                ["scan"] = UploadBody.File("lease \u05d7\u05d5\u05d6\u05d4.png", "image/png"),
                ["cover"] = UploadBody.File("cover.txt", "text/plain", 5)
            },
            UploadPart.Of("cover", "Cover"),
            UploadPart.Of("scan", "Scan"));

        var answer = await host.Scan(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(told)
                .IsEquivalentTo(
                    [
                        "cover.txt text/plain 5: Cover",
                        "lease \u05d7\u05d5\u05d6\u05d4.png image/png : Scan"
                    ],
                    CollectionOrdering.Matching);
        }
    }

    // Twenty million bytes through a server that never holds more of them than one buffer: what it has
    // read of the body is never further ahead than that of what the handler has been given.
    [Test]
    public async Task AFileIsNeverHeldWhole()
    {
        const long length = 20_000_000;
        await using var host = await UploadHost.Start("FileLarge");
        var body = UploadBody.Scan(UploadPart.Made("scan", length));
        long given = 0;
        long ahead = 0;
        var faithful = true;
        host.Script.Reading = async (command, _, cancel) =>
        {
            await using var scan = await command.Scan.OpenAsync(cancel);
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = await scan.ReadAsync(buffer, cancel)) > 0)
            {
                for (var i = 0; i < count; i++)
                {
                    faithful &= buffer[i] == UploadPart.At(given + i);
                }

                given += count;
                ahead = Math.Max(ahead, body.Taken - body.Head!.Value - given);
            }
        };

        var answer = await host.Scan(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(given).IsEqualTo(length);
            await Assert.That(faithful).IsTrue();
            await Assert.That(ahead).IsLessThanOrEqualTo(CommandFiles.BufferSize);
        }
    }

    // Each refusal, in the order the server comes to it, over a file it would take a while to read. The
    // most that is ever read of the file is what arrived in the buffer the command was read through.
    [Test]
    public async Task EveryRefusalLeavesTheFileUnread()
    {
        await using var host = await UploadHost.Start(
            "FileRefused",
            _ => _.AddCommandValidator<ScanContract, SignedOnly>());
        const long length = 5_000_000;
        var file = UploadPart.Made("scan", length);

        async Task Refused(JsonObject payload, int status, ScryErrorCode code, string message, string command = "ScanContract")
        {
            var body = new UploadBody(UploadBody.Json(payload, command: command), "application/json", [file]);
            await Unread(body, await host.Send(body), status, code, message);
        }

        async Task Unread(UploadBody body, UploadHost.Answer answer, int status, ScryErrorCode code, string message)
        {
            await Assert.That(answer.Status).IsEqualTo(status).Because($"{message}: {answer.Body}");
            await Assert.That(answer.Error.Code).IsEqualTo(code).Because(message);
            await Assert.That(answer.Error.Error).Contains(message);
            await Assert.That(body.Taken).IsLessThanOrEqualTo(body.Head!.Value + CommandFiles.BufferSize).Because(message);
        }

        JsonObject With(string key, JsonNode? value)
        {
            var payload = UploadBody.Described(file);
            payload[key] = value;
            return payload;
        }

        using (Assert.Multiple())
        {
            await Refused(UploadBody.Described(file), 400, ScryErrorCode.Validation, "'Scan'", "Scan");

            host.Switches.Frozen = "The rota is frozen.";
            await Refused(UploadBody.Described(file), 409, ScryErrorCode.ReadOnly, "The rota is frozen.");
            host.Switches.Frozen = null;

            host.Switches.Shut = true;
            await Refused(UploadBody.Described(file), 403, ScryErrorCode.Forbidden, "Not permitted.");
            host.Switches.Shut = false;

            await Refused(With("colour", "red"), 400, ScryErrorCode.Validation, "colour");
            await Refused(With("scan", null), 400, ScryErrorCode.Validation, "'$.scan'");
            await Refused(With("note", "Longer than twenty characters."), 400, ScryErrorCode.InvalidPayload, "The field Note");
            await Refused(With("scan", UploadBody.File(length: 20_000_001)), 400, ScryErrorCode.InvalidPayload, "The file 'Scan' may be at most 20000000 bytes.");
            await Refused(With("scan", UploadBody.File(contentType: "application/zip")), 400, ScryErrorCode.InvalidPayload, "The file 'Scan' has to be application/pdf or image/*.");
            await Refused(With("scan", UploadBody.File("../../lease.pdf")), 400, ScryErrorCode.InvalidPayload, "The name of the file 'Scan' is not one that can be taken.");
            await Refused(With("contractId", 999), 404, ScryErrorCode.NotFound, "The command's target was not found.");
            await Refused(With("contractId", UnsealedContractsPolicy.SealedId), 404, ScryErrorCode.NotFound, "The command's target was not found.");
            await Refused(With("scan", UploadBody.File("scan.pdf")), 403, ScryErrorCode.Forbidden, ScanContractPolicy.Unnumbered);
            await Refused(With("scan", UploadBody.File("unsigned.pdf")), 400, ScryErrorCode.InvalidPayload, SignedOnly.Message);

            // Framed as a command with a file is, and carrying none that the command describes.
            var renamed = new UploadBody(
                UploadBody.Json(
                    new()
                    {
                        ["id"] = 1,
                        ["name"] = "Night"
                    },
                    command: "RenameShift"),
                "application/json",
                [file]);
            await Unread(renamed, await host.Send(renamed), 400, ScryErrorCode.Validation, "describes no file");

            // Too large, said of the whole body, and a command too large for what a command may be.
            var declared = UploadBody.Scan(file);
            await Unread(declared, await host.Send(declared, length: 30_000_000), 413, ScryErrorCode.PayloadTooLarge, "A command and its files may be at most");
            await Assert.That(declared.Taken).IsEqualTo(0);

            var wordy = new UploadBody(With("note", new string('n', 70_000)), file);
            await Unread(wordy, await host.Send(wordy), 413, ScryErrorCode.PayloadTooLarge, "A command body may be at most 65536 bytes.");

            // Not a command at all: the file first, and a body that begins with something else.
            var backwards = new UploadBody("scan", "application/octet-stream", [file]);
            await Unread(backwards, await host.Send(backwards), 400, ScryErrorCode.WireFormat, "begins with the command");
        }

        using (Assert.Multiple())
        {
            await Assert.That(host.Script.Seen).IsEmpty();
            await Assert.That(host.Document()).IsNull();
        }
    }

    // A server with as many commands as it takes says so before it reads the file of another.
    [Test]
    public async Task AFullServerLeavesTheFileUnread()
    {
        await using var host = await UploadHost.Start(
            "FileFull",
            _ =>
            {
                _.MaxPendingCommands = 1;
                _.CommandSyncWindow = TimeSpan.FromMilliseconds(1);
            });
        var carried = UploadBody.Json(
            new()
            {
                ["id"] = 1,
                ["name"] = "Night"
            },
            command: "RenameShift");
        using var http = host.Http();
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/query/command")
        {
            Content = new StringContent(carried, Encoding.UTF8, "application/json")
        };
        using var pending = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead);
        var body = UploadBody.Scan(UploadPart.Made("scan", 5_000_000));

        var answer = await host.Scan(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status503ServiceUnavailable);
            await Assert.That(answer.Error.Code).IsEqualTo(ScryErrorCode.CommandLimit);
            await Assert.That(body.Taken).IsLessThanOrEqualTo(body.Head!.Value + CommandFiles.BufferSize);
        }
    }

    // A page on another site can post a form here with nobody asked, and can post neither of the two forms
    // a command is sent in: a browser asks the server first, which says nothing of other origins.
    [Test]
    public async Task AFormAnotherSiteCanPostIsRefused()
    {
        await using var host = await UploadHost.Start("FileForm");
        string[] contentTypes =
        [
            $"multipart/form-data; boundary={UploadBody.Boundary}",
            "application/x-www-form-urlencoded",
            "text/plain",
            $"multipart/related; boundary={UploadBody.Boundary}",
            // Framed by nothing that could be found in it.
            "multipart/mixed",
            "multipart/mixed; boundary=\"\"",
            $"multipart/mixed; boundary={new string('b', CommandFiles.MaxBoundaryLength + 1)}"
        ];

        using (Assert.Multiple())
        {
            foreach (var contentType in contentTypes)
            {
                var body = UploadBody.Scan(UploadPart.Of("scan", "Scan"));
                var answer = await host.Send(body, contentType);

                await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status415UnsupportedMediaType).Because(contentType);
                await Assert.That(answer.Error.Code).IsEqualTo(ScryErrorCode.UnsupportedMedia);
                await Assert.That(answer.Error.Error).Contains("multipart/mixed where files follow it");
                await Assert.That(body.Taken).IsEqualTo(0);
            }

            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // A command is sent in one form: described as carrying a file, it is followed by one.
    [Test]
    public async Task AFileDescribedAndNotSentIsRefused()
    {
        await using var host = await UploadHost.Start("FileJsonOnly");
        var json = UploadBody.Json(UploadBody.Described(UploadPart.Of("scan", "Scan")));
        using var body = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var answer = await host.Send(body, "application/json");

        using (Assert.Multiple())
        {
            await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status400BadRequest);
            await Assert.That(answer.Error.Error).IsEqualTo("Command 'ScanContract' describes the file 'scan', which did not come with it. A command carrying a file is sent over HTTP, as multipart/mixed: the command first, and its files after it.");
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // What any other transport calls, which has no way to hand a file on.
    [Test]
    public async Task ATransportWithNoFilesRefusesACommandWithOne()
    {
        await using var host = await CommandHost.Start("FileOtherTransport");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send(
            "ScanContract",
            new
            {
                contractId = 1,
                scan = new
                {
                    name = "lease.pdf",
                    contentType = "application/pdf"
                }
            }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).Contains("did not come with it");
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // Everything that can be wrong with what follows a command: each fails it, names the property, and
    // leaves nothing behind, though the handler had kept the scan as it read it.
    [Test]
    public async Task AFileThatIsNotWhatWasSaidFailsTheCommand()
    {
        await using var host = await UploadHost.Start("FileBroken");
        var cover = UploadPart.Of("cover", "Cover");
        var scan = UploadPart.Of("scan", "Scan");

        async Task Failed(UploadBody body, string member, string message)
        {
            var receipt = (await host.Scan(body)).Receipt;
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed).Because(message);
            await Assert.That(receipt.Error).IsEqualTo(message);
            await Assert.That(receipt.Errors!.Select(_ => (_.Member, _.Message))).IsEquivalentTo([((string?) member, message)]);
        }

        UploadBody Said(long? length, params UploadPart[] parts)
        {
            var payload = UploadBody.Described(parts);
            payload["scan"] = UploadBody.File(length: length);
            return new(payload, parts);
        }

        var whole = UploadBody.Scan(scan);
        var closing = $"\r\n--{UploadBody.Boundary}--\r\n".Length;
        using (Assert.Multiple())
        {
            // Longer than it was said to be, and shorter.
            await Failed(Said(3, scan), "Scan", "The file 'Scan' is not the 3 bytes it was said to be.");
            await Failed(Said(5, scan), "Scan", "The file 'Scan' is not the 5 bytes it was said to be.");

            // Cut short: in the middle of it, tidily and not, and with every byte of it there but nothing
            // to say that it ended.
            await Failed(
                new(UploadBody.Described(scan), scan)
                {
                    EndAt = whole.Head + 2
                },
                "Scan",
                "The file 'Scan' was cut short.");
            await Failed(
                new(UploadBody.Described(scan), scan)
                {
                    BreakAt = whole.Head + 2
                },
                "Scan",
                "The file 'Scan' was cut short.");
            await Failed(
                new(UploadBody.Described(scan), scan)
                {
                    EndAt = whole.Total - closing
                },
                "Scan",
                "The file 'Scan' was cut short.");

            // None at all, the last of two missing, and a connection gone before it began.
            await Failed(new(UploadBody.Described(scan)), "Scan", "The file 'Scan' was not sent.");
            await Failed(new(UploadBody.Described(cover, scan), cover), "Scan", "The file 'Scan' was not sent.");
            await Failed(
                new(UploadBody.Described(scan), scan)
                {
                    BreakAt = whole.Head - 10
                },
                "Scan",
                "The file 'Scan' did not arrive.");

            // Sent twice, in the wrong order, in place of another, and with one nobody described.
            await Failed(new(UploadBody.Described(scan), scan, scan), "Scan", "Something else was sent after the file 'Scan', which is the last the command describes.");
            await Failed(new(UploadBody.Described(cover, scan), cover, cover), "Scan", "The file 'Scan' was expected, and something else was sent in its place.");
            await Failed(new(UploadBody.Described(cover, scan), scan, cover), "Cover", "The file 'Cover' was expected, and something else was sent in its place.");
            await Failed(new(UploadBody.Described(scan), cover), "Scan", "The file 'Scan' was expected, and something else was sent in its place.");
            await Failed(new(UploadBody.Described(scan), scan, cover), "Scan", "Something else was sent after the file 'Scan', which is the last the command describes.");

            // Framed as no client frames one: a type of its own, and no name.
            await Failed(new(UploadBody.Described(scan), new UploadPart("Content-Type: application/pdf\r\nScry-File: scan", 4, "Scan"u8.ToArray())), "Scan", "The file 'Scan' was expected, and something else was sent in its place.");
            await Failed(new(UploadBody.Described(scan), new UploadPart("Content-Type: application/octet-stream", 4, "Scan"u8.ToArray())), "Scan", "The file 'Scan' was expected, and something else was sent in its place.");
        }

        using (Assert.Multiple())
        {
            await Assert.That(host.Document()).IsNull();
            await Assert.That(host.Audited.Select(_ => _.Outcome).Distinct()).IsEquivalentTo([ScryQueryOutcome.Failed]);
        }
    }

    // A file that says nothing of its length is held to the largest its property takes as it arrives, and
    // the reading stops there, however much more was coming.
    [Test]
    public async Task ALargeFileIsStoppedWhereItPassesTheLimit()
    {
        await using var host = await UploadHost.Start("FileLying");
        host.Script.Reading = async (command, _, cancel) =>
        {
            await using var cover = await command.Cover!.OpenAsync(cancel);
            await cover.CopyToAsync(Stream.Null, cancel);
        };
        var cover = UploadPart.Made("cover", 15_000_000);
        var scan = UploadPart.Of("scan", "Scan");
        var payload = UploadBody.Described(scan);
        payload["cover"] = UploadBody.File("cover.txt", "text/plain");
        var body = new UploadBody(payload, cover, scan);

        var receipt = (await host.Scan(body)).Receipt;

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("The file 'Cover' may be at most 100000 bytes.");
            await Assert.That(receipt.Errors!.Single().Member).IsEqualTo("Cover");
            await Assert.That(body.Taken).IsLessThanOrEqualTo(body.Head!.Value + 100_000 + (2 * CommandFiles.BufferSize));
        }
    }

    // A handler with no use for a file need not read it, and the command is still one whose files all
    // arrived: the server reads them, and fails it where one did not.
    [Test]
    public async Task AFileTheHandlerDoesNotReadIsReadForIt()
    {
        await using var host = await UploadHost.Start("FileUnread");
        host.Script.Reading = (_, context, _) =>
        {
            context.Db.Set<Contract>().Single(_ => _.Id == 1).Name = "Filed";
            return Task.CompletedTask;
        };
        var file = UploadPart.Made("scan", 1_000_000);

        var body = UploadBody.Scan(file);
        var cut = new UploadBody(UploadBody.Described(file), file)
        {
            EndAt = 900_000
        };
        var failed = (await host.Scan(cut)).Receipt;
        var unfiled = host.ContractName();
        var completed = (await host.Scan(body)).Receipt;

        using (Assert.Multiple())
        {
            await Assert.That(failed.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(failed.Error).IsEqualTo("The file 'Scan' was cut short.");
            await Assert.That(unfiled).IsEqualTo("Lease");
            await Assert.That(completed.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ContractName()).IsEqualTo("Filed");
            await Assert.That(body.Taken).IsEqualTo(body.Total);
        }
    }

    // The failure is the command's whatever the handler makes of it: one that carried on, and one that
    // threw something of its own instead, are both answered with what was wrong with the file.
    [Test]
    public async Task AFailureTheHandlerHidesStillFailsTheCommand()
    {
        await using var host = await UploadHost.Start("FileHidden");
        var file = UploadPart.Of("scan", "Scan");
        var cut = UploadBody.Scan(file).Head + 2;
        Exception? thrown = null;
        host.Script.Reading = async (command, context, cancel) =>
        {
            try
            {
                await using var scan = await command.Scan.OpenAsync(cancel);
                await scan.CopyToAsync(Stream.Null, cancel);
            }
            catch (ScryCommandException)
            {
            }

            context.Db.Set<Contract>().Single(_ => _.Id == 1).Name = "Filed";
            if (thrown is not null)
            {
                throw thrown;
            }
        };

        var swallowed = (await host.Scan(
            new(UploadBody.Described(file), file)
            {
                EndAt = cut
            })).Receipt;
        thrown = new InvalidDataException("Not a PDF.");
        var replaced = (await host.Scan(
            new(UploadBody.Described(file), file)
            {
                EndAt = cut
            })).Receipt;

        using (Assert.Multiple())
        {
            await Assert.That(swallowed.Error).IsEqualTo("The file 'Scan' was cut short.");
            await Assert.That(replaced.Error).IsEqualTo("The file 'Scan' was cut short.");
            await Assert.That(host.ContractName()).IsEqualTo("Lease");
        }
    }

    [Test]
    public async Task AFileIsOpenedOnceAndInOrder()
    {
        await using var host = await UploadHost.Start("FileTwice");
        var cover = UploadPart.Of("cover", "Cover");
        var scan = UploadPart.Of("scan", "Scan");
        List<string> refused = [];
        Stream? kept = null;
        ScryFile? file = null;
        host.Script.Reading = async (command, _, cancel) =>
        {
            async Task Refused(Func<Task> open)
            {
                var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(open);
                refused.Add(exception!.Message);
            }

            await using var opened = await command.Scan.OpenAsync(cancel);
            await Refused(async () => await command.Scan.OpenAsync(cancel));
            // Passed over by opening the one after it.
            await Refused(async () => await command.Cover!.OpenAsync(cancel));
            Assert.Throws<NotSupportedException>(() => opened.ReadByte());
            kept = opened;
            file = command.Scan;
        };

        var answer = await host.Scan(new(UploadBody.Described(cover, scan), cover, scan));

        using (Assert.Multiple())
        {
            await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(refused[0]).StartsWith("The file 'Scan' has been opened, or passed over by opening one after it.");
            await Assert.That(refused[1]).StartsWith("The file 'Cover' has been opened, or passed over by opening one after it.");
            await Assert.That(async () => await kept!.ReadAsync(new byte[1])).ThrowsExactly<ObjectDisposedException>();
            await Assert.That(async () => await file!.OpenAsync()).ThrowsExactly<InvalidOperationException>();
        }
    }

    // A handler that lets a second opening of its file go is failed as any that throws is: the sender is
    // told nothing of it, and the host's own record has it.
    [Test]
    public async Task OpeningAFileTwiceFailsTheCommand()
    {
        await using var host = await UploadHost.Start("FileTwiceFails");
        host.Script.Reading = async (command, _, cancel) =>
        {
            await command.Scan.OpenAsync(cancel);
            await command.Scan.OpenAsync(cancel);
        };

        var receipt = (await host.Scan(UploadBody.Scan(UploadPart.Of("scan", "Scan")))).Receipt;

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("Command execution failed.");
            await Assert.That(host.Audited.Single().Error).Contains("A file is read as it arrives, so it is read once");
        }
    }

    // A validator that could read a file would be one that reads it before the command is taken.
    [Test]
    public async Task AValidatorCannotOpenAFile()
    {
        await using var host = await UploadHost.Start("FileValidator", _ => _.AddCommandValidator<ScanContract, Reads>());
        var body = UploadBody.Scan(UploadPart.Made("scan", 5_000_000));

        var answer = await host.Scan(body);

        using (Assert.Multiple())
        {
            await Assert.That(answer.Status).IsEqualTo(StatusCodes.Status500InternalServerError);
            await Assert.That(host.Audited.Single().Error).Contains("A command's files are read by its handler, once the command has been accepted");
            await Assert.That(body.Taken).IsLessThanOrEqualTo(body.Head!.Value + CommandFiles.BufferSize);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    [Test]
    public async Task ACommandWhoseFileIsCutShortIsNotCommitted()
    {
        await using var host = await UploadHost.Start("FileUncommitted", _ => _.UseCommandTransaction<RecordingTransaction>());
        var file = UploadPart.Of("scan", "Scan");

        await host.Scan(
            new(UploadBody.Described(file), file)
            {
                EndAt = UploadBody.Scan(file).Head + 2
            });
        var cut = host.Script.Steps.ToList();
        host.Script.Steps.Clear();
        await host.Scan(UploadBody.Scan(file));

        using (Assert.Multiple())
        {
            await Assert.That(cut).IsEquivalentTo(["begin", "handle", "dispose"], CollectionOrdering.Matching);
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "handle", "commit", "dispose"], CollectionOrdering.Matching);
        }
    }

    // What a handler saves for itself before it has the whole file is undone with the host's transaction,
    // and is kept without one: nothing else could undo it.
    [Test]
    [Arguments(true, "Lease")]
    [Arguments(false, "Filed")]
    public async Task WhatWasSavedBeforeTheFileWasCutShortIsUndoneWithATransaction(bool transacted, string name)
    {
        await using var host = await UploadHost.Start(
            $"FileSaved{transacted}",
            _ =>
            {
                if (transacted)
                {
                    _.UseCommandTransaction<ContextTransaction>();
                }
            });
        host.Script.Reading = async (command, context, cancel) =>
        {
            context.Db.Set<Contract>().Single(_ => _.Id == 1).Name = "Filed";
            await context.Db.SaveChangesAsync(cancel);
            await using var scan = await command.Scan.OpenAsync(cancel);
            await scan.CopyToAsync(Stream.Null, cancel);
        };
        var file = UploadPart.Of("scan", "Scan");

        var receipt = (await host.Scan(
            new(UploadBody.Described(file), file)
            {
                EndAt = UploadBody.Scan(file).Head + 2
            })).Receipt;

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Error).IsEqualTo("The file 'Scan' was cut short.");
            await Assert.That(host.ContractName()).IsEqualTo(name);
        }
    }

    // What is kept of a command is what was said of its file. The bytes are in the handler's hands and
    // nowhere else: not the mailbox, which keeps a command's payload, nor the audit, nor a log.
    [Test]
    public async Task TheBytesAreKeptNowhere()
    {
        const string bytes = "the-bytes-of-the-file";
        var store = new ScryMemoryCommandStore();
        await using var host = await UploadHost.Start(
            "FileKept",
            _ =>
            {
                _.Caller = _ => "ann";
                _.UseCommandMailbox(store, mailbox => mailbox.Keep<ScanContract>());
            });
        var id = Guid.NewGuid();
        var file = UploadPart.Of("scan", bytes);

        var completed = (await host.Send(new UploadBody(UploadBody.Json(UploadBody.Described(file), id), "application/json", [file]))).Receipt;
        var failed = (await host.Scan(
            new(UploadBody.Described(file), file)
            {
                EndAt = UploadBody.Scan(file).Head + 15
            })).Receipt;

        var kept = (await store.Find(id, "ann", Cancel.None))!;
        var detail = Encoding.UTF8.GetString(kept.Detail.Span);
        var outcome = Encoding.UTF8.GetString(kept.Outcome!.Value.Span);
        using (Assert.Multiple())
        {
            await Assert.That(completed.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(failed.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(detail).Contains("lease.pdf");
            await Assert.That(detail).DoesNotContain("the-bytes");
            await Assert.That(outcome).DoesNotContain("the-bytes");
            await Assert.That(host.Audited.Count).IsEqualTo(2);
            await Assert.That(string.Join('\n', host.Audited.Select(_ => $"{_} {_.Command?.Payload}"))).DoesNotContain("the-bytes");
            await Assert.That(host.Logged).IsNotEmpty();
            await Assert.That(string.Join('\n', host.Logged)).DoesNotContain("the-bytes");
        }
    }

    // What is kept of what a client version sends has that it sent a file, and nothing of the file: not
    // what it was called, which can name somebody, nor its type or its length.
    [Test]
    public async Task ARecordOfWhatAClientSendsHasTheFilesPropertyAlone()
    {
        var store = new ScryMemoryUsageStore();
        await using var host = await UploadHost.Start(
            "FileUsage",
            _ => _.UseClientUsage(store, usage => usage.Release = "2027.1"));
        var file = UploadPart.Of("scan", "Scan");
        var command = CommandRequest.Create(
            "ScanContract",
            Guid.NewGuid(),
            JsonSerializer.SerializeToElement(UploadBody.Described(file)),
            SharedProcessor.Instance.SchemaStamp);

        var answer = await host.Send(new UploadBody(ScryJson.Serialize(command), "application/json", [file]));

        var kept = store.Read().Clients.Single().Shapes.Single();
        using (Assert.Multiple())
        {
            await Assert.That(answer.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(kept.Shape).IsEqualTo("""{"command":"ScanContract","properties":["contractId","scan"]}""");
            await Assert.That(kept.Conditions).IsEmpty();
            await Assert.That(kept.Seen.Count).IsEqualTo(1);
        }
    }

    // The web server's own limit is set for bodies read whole, and is one number for every route.
    [Test]
    public async Task TheWebServersLimitIsRaisedForThisRequestAlone()
    {
        await using var host = await UploadHost.Start("FileLimit");
        var limit = new BodyLimit {MaxRequestBodySize = 30_000_000};
        var json = new BodyLimit {MaxRequestBodySize = 30_000_000};

        await host.Send(
            UploadBody.Scan(UploadPart.Of("scan", "Scan")),
            configure: _ => _.Features.Set<IHttpMaxRequestBodySizeFeature>(limit));
        using var plain = new MemoryStream(Encoding.UTF8.GetBytes("{}"));
        await host.Send(plain, "application/json", configure: _ => _.Features.Set<IHttpMaxRequestBodySizeFeature>(json));

        using (Assert.Multiple())
        {
            // The scan and the cover at their largest, the command, and what frames them.
            await Assert.That(limit.MaxRequestBodySize).IsEqualTo(20_000_000 + 100_000 + (64 * 1024) + (64 * 1024));
            await Assert.That(json.MaxRequestBodySize).IsEqualTo(30_000_000);
        }
    }

    // A limit of the host's own on Scry's endpoints is one it chose for them, so it is never raised: a
    // body past it is refused unread, and one that does not say how long it is is held to it.
    [Test]
    public async Task ALimitTheHostPutOnTheEndpointsStands()
    {
        await using var host = await UploadHost.Start(
            "FileHostLimit",
            map: _ => _.WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1_000)));
        var limit = new BodyLimit {MaxRequestBodySize = 1_000};
        var refused = UploadBody.Scan(UploadPart.Made("scan", 2_000));

        var tooLarge = await host.Send(refused, length: refused.Total);
        var taken = await host.Send(
            UploadBody.Scan(UploadPart.Of("scan", "Scan")),
            configure: _ => _.Features.Set<IHttpMaxRequestBodySizeFeature>(limit));

        using (Assert.Multiple())
        {
            await Assert.That(tooLarge.Status).IsEqualTo(StatusCodes.Status413PayloadTooLarge);
            await Assert.That(tooLarge.Error.Code).IsEqualTo(ScryErrorCode.PayloadTooLarge);
            await Assert.That(tooLarge.Error.Error).IsEqualTo("A command and its files may be at most 1000 bytes.");
            await Assert.That(refused.Taken).IsEqualTo(0);
            await Assert.That(taken.Receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(limit.MaxRequestBodySize).IsEqualTo(1_000);
        }
    }

    [Test]
    public async Task ADispatcherCannotClaimACommandWithAFile()
    {
        await using var host = await CommandHost.Start(
            "FileClaimed",
            _ => _.AddDispatcher<ClaimsTheScan>(),
            _ => _.AddSingleton<ClaimsTheScan>());

        var exception = Assert.ThrowsExactly<Exception>(() => host.Processor.EnsureCommandsDispatchable(host.Services));

        await Assert.That(exception.Message).IsEqualTo("Command 'ScanContract' carries the file 'Cover' and is claimed by ClaimsTheScan, which has no way to carry one: a file is read off the request that sends it, which is over by the time a worker runs. Tell the dispatcher to leave the command, and register an ICommandHandler<ScanContract> to handle it in the request.");
    }

    [Test]
    public async Task AModelTakingMoreThanTheHostDoesIsRefusedAtStartup()
    {
        ScryProcessor Create(long most, int pending) =>
            ScryProcessor.Create<TestContext>(options =>
            {
                options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                options.AllowIgnoringQueryFilters();
                options.MaxPendingCommands = pending;
                options.MaxCommandFileBytes = most;
            });

        // The scan alone fits, and the cover with it does not.
        var exception = Assert.ThrowsExactly<Exception>(() => Create(20_000_000, 10));

        using (Assert.Multiple())
        {
            await Assert.That(exception.Message).IsEqualTo("'ScanContract' takes files of more than the 20000000 bytes this host takes with one command. Raise ScryOptions.MaxCommandFileBytes, or lower what its [CommandFile] allows.");
            await Assert.That(() => Create(20_100_000, 10)).ThrowsNothing();
            // Serving no commands, it takes none of their files either.
            await Assert.That(() => Create(1, 0)).ThrowsNothing();
        }
    }

    sealed class SignedOnly :
        ICommandValidator<ScanContract>
    {
        public const string Message = "Only a signed contract is filed.";

        public ValueTask Validate(ScanContract command, ScryCommandErrors<ScanContract> errors, ScryPolicyContext context, Cancel cancel)
        {
            if (command.Scan.Name == "unsigned.pdf")
            {
                errors.Add(_ => _.Scan, Message);
            }

            return ValueTask.CompletedTask;
        }
    }

    sealed class Reads :
        ICommandValidator<ScanContract>
    {
        public async ValueTask Validate(ScanContract command, ScryCommandErrors<ScanContract> errors, ScryPolicyContext context, Cancel cancel) =>
            await command.Scan.OpenAsync(cancel);
    }

    sealed class ClaimsTheScan :
        ICommandDispatcher
    {
        public bool CanDispatch(Type commandType) =>
            commandType == typeof(ScanContract);

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
            Task.CompletedTask;
    }

    sealed class BodyLimit :
        IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => false;

        public long? MaxRequestBodySize { get; set; }
    }
}
