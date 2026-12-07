/// <summary>
/// What the client makes of a command's answers: which are outcomes and which are refusals, when it
/// stops waiting and lists the command as pending, how it asks again for one whose connection ended,
/// and what it calls a command it lost track of. Driven by scripted answers, so that what is pinned is
/// the client and not a server.
/// </summary>
public class CommandClientTests
{
    static RenameThing Rename => new()
    {
        Id = 5,
        Name = "Renamed"
    };

    [Test]
    public async Task ACommandDecidedWithinTheWindowIsItsOutcome()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(outcome.Command).IsEqualTo("RenameThing");
            await Assert.That(outcome.Id).IsEqualTo(stub.LastId);
            await Assert.That(outcome.Completion.IsCompletedSuccessfully).IsTrue();
            await Assert.That(outcome.Pending).IsNull();
            await Assert.That(client.PendingWork.Items).IsEmpty();
            await Assert.That(stub.Requests).IsEquivalentTo(["POST /api/query/command"], CollectionOrdering.Matching);
        }
    }

    // Camel-cased, as the server binds it, and the command named by its [ScryCommand] rather than its
    // class — which a hand-written class could name however it liked.
    [Test]
    public async Task TheCommandIsSentAsTheServerReadsIt()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();
        client.SchemaStamp = "client-stamp";

        await client.SendCommandAsync(Rename);

        var sent = stub.Sent.Single();
        using (Assert.Multiple())
        {
            await Assert.That(sent.Command).IsEqualTo("RenameThing");
            await Assert.That(sent.Version).IsEqualTo(CommandRequest.CurrentVersion);
            await Assert.That(sent.Stamp).IsEqualTo("client-stamp");
            await Assert.That(sent.Payload.GetRawText()).IsEqualTo("""{"id":5,"name":"Renamed"}""");
        }
    }

    [Test]
    public async Task AResultIsTyped()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed, new {id = 7}));
        var client = stub.Client();

        var outcome = await client
            .SendCommandAsync<CreateThing, ThingCreated>(
                new()
                {
                    Name = "New"
                });

        await Assert.That(outcome.Value.Id).IsEqualTo(7);
        await Assert.That((await outcome.Completion).Value.Id).IsEqualTo(7);
    }

    [Test]
    public async Task AFailedCommandIsAnOutcomeWithItsReason()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Failed, error: "The manager still has reports."));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("The manager still has reports.");
        }
        var exception = Assert.ThrowsExactly<ScryCommandFailedException>(() => outcome.EnsureCompleted());
        await Assert.That(exception.Message).Contains("The manager still has reports.");
    }

    // Past the wait the command is the pending-work store's, and its outcome follows on the same stream.
    [Test]
    public async Task ACommandStillRunningPastTheWaitIsPendingAndFinishesLater()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: TimeSpan.FromMilliseconds(100));
        client.PendingWork.CompletedLinger = TimeSpan.FromMinutes(1);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        var outcome = await sending;

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(outcome.Pending).IsNotNull();
            await Assert.That(client.PendingWork.PendingCount).IsEqualTo(1);
            await Assert.That(client.PendingWork.Items.Single().Keys)
                .IsEquivalentTo<IReadOnlyList<string?>, string?>(["5"], CollectionOrdering.Matching);
            await Assert.That(client.PendingWork.Items.Single().Target).IsEqualTo("Thing");
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => outcome.EnsureCompleted());

        await held.Send(CommandStub.Result(CommandStatus.Completed));
        var final = await outcome.Completion.WaitAsync(patience);

        await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Until(() => client.PendingWork.PendingCount == 0);
        await Assert.That(client.PendingWork.Items.Single().Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    // The wait is counted from the send, whoever is slow. A server handling the command in its request
    // answers nothing until the handler returns, and the sender is not held past the wait for that.
    [Test]
    public async Task ACommandTheServerHasNotAnsweredWithinTheWaitIsPending()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: TimeSpan.FromMilliseconds(100));
        client.PendingWork.CompletedLinger = TimeSpan.FromMinutes(1);

        var outcome = await client.SendCommandAsync(Rename).WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);
            await Assert.That(client.PendingWork.PendingCount).IsEqualTo(1);
        }

        // The server's first answer, and its only one: the outcome.
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Completed));
        var final = await outcome.Completion.WaitAsync(patience);

        await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Until(() => client.PendingWork.PendingCount == 0);
        await Assert.That(stub.Requests).Count().IsEqualTo(1);
    }

    // A refusal that comes after the wait finds the command already answered as pending. It never ran,
    // and nobody is waiting to be thrown it: the listed command ends failed, with the server's reason.
    [Test]
    public async Task ARefusalAfterTheWaitEndsThePendingCommandFailed()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: TimeSpan.Zero);

        var outcome = await client.SendCommandAsync(Rename).WaitAsync(patience);
        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Pending);

        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Error(ScryErrorCode.CommandLimit, "Too many commands."));
        var final = await outcome.Completion.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(final.Error).IsEqualTo("Too many commands.");
        }
    }

    // Waiting for ever is waiting for the first answer for ever, too.
    [Test]
    public async Task AnInfiniteWaitIsHeldUntilTheServerAnswers()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: Timeout.InfiniteTimeSpan);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await Task.Delay(100);
        await Assert.That(sending.IsCompleted).IsFalse();

        await held.Send(CommandStub.Result(CommandStatus.Completed));
        var outcome = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(client.PendingWork.Items).IsEmpty();
        }
    }

    // Within the wait, a pending answer followed by the outcome is just the outcome.
    [Test]
    public async Task APendingAnswerFollowedByTheOutcomeWithinTheWaitIsTheOutcome()
    {
        var stub = new CommandStub(CommandStub.Events(CommandStub.Result(CommandStatus.Pending), CommandStub.Ping(), CommandStub.Result(CommandStatus.Completed)));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(client.PendingWork.Items).IsEmpty();
        }
    }

    // A stream that stops before the outcome was cut: the command is asked for by its id.
    [Test]
    public async Task ACutStreamIsAskedForAgainByTheCommandsId()
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending)),
            CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
            await Assert.That(stub.Requests).IsEquivalentTo(["POST /api/query/command", $"GET /api/query/command/{outcome.Id:D}"], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task AStreamTheServerEndedIsAskedForAgain()
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending), CommandStub.End()),
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending), CommandStub.Result(CommandStatus.Completed)));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(stub.Requests).Count().IsEqualTo(2);
    }

    // Asked for again and not found: pruned, or asked of a node that never held it. It may have run.
    [Test]
    public async Task ACommandNotFoundWhenAskedForAgainIsUnknown()
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending)),
            CommandStub.Refusal(HttpStatusCode.NotFound, ScryErrorCode.NotFound, "The command is not one this server holds."));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Unknown);
            await Assert.That(outcome.Error).Contains("may have run");
        }
        Assert.ThrowsExactly<ScryCommandFailedException>(() => outcome.EnsureCompleted());
    }

    // Asked for again and refused — an expired token's 401 from a gateway, a denial — the server has
    // said nothing about a command it had already accepted: that is not knowing, not a failure of the
    // handler, and a gateway's HTML page is not the reason shown for it.
    [Test]
    [Arguments(HttpStatusCode.Unauthorized, null)]
    [Arguments(HttpStatusCode.Forbidden, ScryErrorCode.Forbidden)]
    [Arguments(HttpStatusCode.BadRequest, ScryErrorCode.Validation)]
    public async Task ACommandRefusedWhenAskedForAgainIsUnknown(HttpStatusCode status, ScryErrorCode? code)
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending)),
            CommandStub.Refusal(status, code));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Unknown);
            await Assert.That(outcome.Error).Contains("may have run");
            await Assert.That(outcome.Error).DoesNotContain("<html>");
            await Assert.That(stub.Requests).Count().IsEqualTo(2);
        }
    }

    // A busy or failing server is asked again, as a live query's is.
    [Test]
    public async Task ABusyServerIsAskedAgain()
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending)),
            CommandStub.Refusal(HttpStatusCode.BadGateway, code: null),
            CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
        await Assert.That(stub.Requests).Count().IsEqualTo(3);
    }

    [Test]
    public async Task ARetryPolicyThatGivesUpLeavesTheCommandUnknown()
    {
        var stub = new CommandStub(CommandStub.Events(CommandStub.Result(CommandStatus.Pending)));
        var client = stub.Client();
        client.Reconnect = new GivesUp();

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Unknown);
        await Assert.That(stub.Requests).Count().IsEqualTo(1);
    }

    // A target that was gone by the time the command arrived is a race lost, not a mistake.
    [Test]
    public async Task AMissingTargetIsAFailedOutcome()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.NotFound, ScryErrorCode.NotFound, "The command's target was not found."));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("The command's target was not found.");
        }
    }

    // A row the caller could read, refused with a reason: the screen enabled the button from an answer
    // that has since moved, so it is a race lost too, and the outcome carries the policy's reason.
    [Test]
    public async Task ARowRefusedWithAReasonIsAFailedOutcome()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.Conflict, ScryErrorCode.Refused, "It runs past midnight."));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("It runs past midnight.");
        }
    }

    // The server went read-only after the screen enabled the button: a race lost to whoever flipped the
    // switch, so an outcome carrying the reason, and what every command reads as is asked again.
    [Test]
    public async Task AServerGoneReadOnlyIsAFailedOutcomeAndIsAskedAgain()
    {
        const string frozen = "The rota is frozen while it is published.";
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.Conflict, ScryErrorCode.ReadOnly, frozen))
        {
            Capabilities = () => CommandStub.CapabilitiesOf([], [new("RenameThing", frozen)], frozen)
        };
        var client = stub.Client();
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.CapabilitiesChanged += () => changed.TrySetResult();

        var outcome = await client.SendCommandAsync(Rename);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo(frozen);
            await Assert.That(client.ReadOnly).IsEqualTo(frozen);
            await Assert.That(client.WhyNot("RenameThing")).IsEqualTo(frozen);
        }
    }

    // What a person typed broke the command's rules: an outcome to show beside the form's fields, not a
    // refusal for a developer, and nothing ran.
    [Test]
    public async Task AnInvalidPayloadIsAFailedOutcomeCarryingItsErrors()
    {
        CommandError[] errors =
        [
            new("Too long.")
            {
                Member = "Name"
            },
            new("Pick one.")
        ];
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.BadRequest, ScryErrorCode.InvalidPayload, "The payload of command 'RenameThing' is not valid: Too long. Pick one.", errors));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(outcome.Error).IsEqualTo("The payload of command 'RenameThing' is not valid: Too long. Pick one.");
            await Assert.That(outcome.Errors).IsEquivalentTo(errors, CollectionOrdering.Matching);
            await Assert.That(client.PendingWork.Items).IsEmpty();
        }
    }

    [Test]
    public async Task AFailedCommandCarriesItsHandlersErrors()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Failed, error: "Not renamed.", errors: [new("Taken.") {Member = "Name"}]));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Error).IsEqualTo("Not renamed.");
            await Assert.That(outcome.Errors.Single()).IsEqualTo(new("Taken.") {Member = "Name"});
        }
    }

    [Test]
    public async Task ACompletedCommandHasNoErrors()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Errors).IsEmpty();
    }

    // A caller-wide refusal still throws, and the policy's reason is the exception's message.
    [Test]
    public async Task ADenialWithAReasonCarriesIt()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.Forbidden, ScryErrorCode.Forbidden, "Shifts are closed by the rota today."));

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => stub.Client().SendCommandAsync(Rename));

        await Assert.That(exception!.Message).IsEqualTo("Shifts are closed by the rota today.");
    }

    // Why not is read with what may be sent, and moves with it: null for a command the caller may send,
    // and for one the server has not answered about yet.
    [Test]
    public async Task WhyNotIsReadWithTheCapabilities()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.Forbidden, ScryErrorCode.Forbidden))
        {
            Capabilities = () => CommandStub.CapabilitiesOf(["RenameThing"], [new("DeleteThing", "Only the owner may delete it.")])
        };
        var client = stub.Client();
        await client.Ready;

        using (Assert.Multiple())
        {
            await Assert.That(client.WhyNot("RenameThing")).IsNull();
            await Assert.That(client.WhyNot("DeleteThing")).IsEqualTo("Only the owner may delete it.");
            await Assert.That(client.WhyNot("NoSuchThing")).IsNull();
        }

        stub.Capabilities = () => CommandStub.CapabilitiesOf([], [new("RenameThing", "Locked."), new("DeleteThing", "Only the owner may delete it.")]);
        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => client.SendCommandAsync(Rename));

        await Until(() => client.WhyNot("RenameThing") == "Locked.");
    }

    [Test]
    [Arguments(HttpStatusCode.BadRequest, ScryErrorCode.Validation)]
    [Arguments(HttpStatusCode.BadRequest, ScryErrorCode.WireFormat)]
    [Arguments(HttpStatusCode.RequestEntityTooLarge, ScryErrorCode.PayloadTooLarge)]
    [Arguments(HttpStatusCode.ServiceUnavailable, ScryErrorCode.CommandLimit)]
    [Arguments(HttpStatusCode.TooManyRequests, ScryErrorCode.CommandLimit)]
    [Arguments(HttpStatusCode.InternalServerError, ScryErrorCode.ExecutionFailed)]
    public async Task ARefusalThrows(HttpStatusCode status, ScryErrorCode code)
    {
        var stub = new CommandStub(CommandStub.Refusal(status, code));
        var client = stub.Client();

        var exception = await Assert.ThrowsExactlyAsync<ScryRequestException>(() => client.SendCommandAsync(Rename));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Code).IsEqualTo(code);
            await Assert.That(exception.StatusCode).IsEqualTo(status);
            await Assert.That(client.PendingWork.Items).IsEmpty();
        }
    }

    [Test]
    public async Task AStaleClientIsToldSo()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.BadRequest, ScryErrorCode.StaleClient));

        await Assert.ThrowsExactlyAsync<ScryStaleClientException>(() => stub.Client().SendCommandAsync(Rename));
    }

    // Denied: what this caller may do moved since it was read, so it is read again.
    [Test]
    public async Task ADenialThrowsAndRereadsTheCapabilities()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.Forbidden, ScryErrorCode.Forbidden))
        {
            Capabilities = () => CommandStub.CapabilitiesOf("RenameThing")
        };
        var client = stub.Client();
        await client.Ready;
        await Assert.That(client.Can("RenameThing")).IsTrue();
        stub.Capabilities = () => CommandStub.CapabilitiesOf();

        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => client.SendCommandAsync(Rename));

        await Until(() => !client.Can("RenameThing"));
        await Assert.That(stub.CapabilityReads).IsEqualTo(2);
    }

    [Test]
    public async Task AServerNotServingCommandsIsSaidToBeOne()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.NotFound, code: null));

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => stub.Client().SendCommandAsync(Rename));

        await Assert.That(exception!.Message).Contains(nameof(ScryOptions.MaxPendingCommands));
    }

    // A single-page app's fallback route answers anything it does not know with its index page.
    [Test]
    public async Task SomebodyElsesAnswerIsNotACommandsAnswer()
    {
        var stub = new CommandStub(
            _ => new(HttpStatusCode.OK)
            {
                Content = new StringContent("<html></html>", Encoding.UTF8, "text/html")
            });

        await Assert.ThrowsExactlyAsync<NotSupportedException>(() => stub.Client().SendCommandAsync(Rename));
    }

    [Test]
    public async Task AClassThatNamesNoCommandIsRefusedBeforeAnythingIsSent()
    {
        var stub = new CommandStub();

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => stub.Client().SendCommandAsync(new ThingCreated()));

        await Assert.That(exception!.Message).Contains("[ScryCommand]");
        await Assert.That(stub.Requests).IsEmpty();
    }

    // Before the server has answered, stopping stops the waiting and nothing else, as it does after: the
    // server accepts a command before it answers, so the answer is still read and the command followed
    // where anyone can see.
    [Test]
    public async Task StoppingBeforeTheAnswerLeavesTheCommandInPendingWork()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client();
        // The token is the sender's, and ends with the sending: nothing after the cancel can use it.
        using (var stopping = new CancelSource())
        {
            var sending = client.SendCommandAsync(Rename, stopping.Token);
            await Until(() => stub.Requests.Count == 1);
            await stopping.CancelAsync();

            var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => sending);
            await Assert.That(exception!.CancellationToken).IsEqualTo(stopping.Token);
        }

        var listed = client.PendingWork.Items.Single();

        await held.Send(CommandStub.Result(CommandStatus.Completed));

        await Assert.That((await listed.Completion.WaitAsync(patience)).Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    // A refusal that arrives after the sender stopped means the command never ran, and nobody was there
    // to be thrown it: the listed command ends failed, with the server's reason.
    [Test]
    public async Task ARefusalAfterTheSenderStoppedEndsTheListedCommandFailed()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client();
        // The token is the sender's, and ends with the sending: nothing after the cancel can use it.
        using (var stopping = new CancelSource())
        {
            var sending = client.SendCommandAsync(Rename, stopping.Token);
            await Until(() => stub.Requests.Count == 1);
            await stopping.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => sending);
        }

        var listed = client.PendingWork.Items.Single();

        await held.Send(CommandStub.Error(ScryErrorCode.CommandLimit, "Too many commands."));

        var final = await listed.Completion.WaitAsync(patience);
        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Failed);
            await Assert.That(final.Error).IsEqualTo("Too many commands.");
        }
    }

    // A connection cut before any answer leaves it unknown whether the server accepted the command.
    [Test]
    public async Task ACutAfterTheSenderStoppedLeavesTheOutcomeUnknown()
    {
        var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client();
        // The token is the sender's, and ends with the sending: nothing after the cancel can use it.
        using (var stopping = new CancelSource())
        {
            var sending = client.SendCommandAsync(Rename, stopping.Token);
            await Until(() => stub.Requests.Count == 1);
            await stopping.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => sending);
        }

        var listed = client.PendingWork.Items.Single();

        await held.DisposeAsync();

        var final = await listed.Completion.WaitAsync(patience);
        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Unknown);
            await Assert.That(final.Error).IsEqualTo("The command's connection ended before the server answered it, so whether it was accepted is unknown.");
        }
    }

    [Test]
    public async Task AlreadyStoppedSendsNothing()
    {
        var stub = new CommandStub();
        using var stopping = new CancelSource();
        await stopping.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => stub.Client().SendCommandAsync(Rename, stopping.Token));

        await Assert.That(stub.Requests).IsEmpty();
    }

    // After it, stopping stops the waiting and nothing else: the command is followed where anyone can see.
    [Test]
    public async Task StoppingAfterThePendingAnswerLeavesTheCommandInPendingWork()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: Timeout.InfiniteTimeSpan);
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.CommandActivity += _ =>
        {
            if (_.Kind == ScryCommandActivityKind.Pending)
            {
                accepted.TrySetResult();
            }
        };
        // The token is the sender's, and ends with the sending: nothing after the cancel can use it.
        Task<ScryCommandOutcome> sending;
        using (var stopping = new CancelSource())
        {
            sending = client.SendCommandAsync(Rename, stopping.Token);
            await Until(() => stub.Requests.Count == 1);
            await held.Send(CommandStub.Result(CommandStatus.Pending));
            await accepted.Task.WaitAsync(patience, stopping.Token);
            await stopping.CancelAsync();
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => sending);
        var listed = client.PendingWork.Items.Single();
        await held.Send(CommandStub.Result(CommandStatus.Completed));

        await Assert.That((await listed.Completion.WaitAsync(patience)).Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    [Test]
    public async Task DisposingTheClientLeavesAPendingCommandUnknown()
    {
        await using var held = new HeldReceipts();
        var stub = new CommandStub(held.Step());
        var client = stub.Client(commandWait: TimeSpan.Zero);

        var sending = client.SendCommandAsync(Rename);
        await Until(() => stub.Requests.Count == 1);
        await held.Send(CommandStub.Result(CommandStatus.Pending));
        var outcome = await sending;

        await client.DisposeAsync();

        var final = await outcome.Completion.WaitAsync(patience);
        using (Assert.Multiple())
        {
            await Assert.That(final.Status).IsEqualTo(ScryCommandStatus.Unknown);
            await Assert.That(final.Error).Contains("disposed");
        }
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => client.SendCommandAsync(Rename));
    }

    // A transport of the app's own: receipts as a sequence, a refusal as a throw, a cut as the
    // sequence running out.
    [Test]
    public async Task ACustomTransportCarriesCommands()
    {
        var reattached = new List<Guid>();
        var client = new ScryClient(
            (_, _) => throw new NotSupportedException(),
            commandTransport: (request, _) => Receipts(CommandStub.Receipt(request.Id, CommandStatus.Pending)),
            receiptTransport: (id, _) =>
            {
                reattached.Add(id);
                return Receipts(CommandStub.Receipt(id, CommandStatus.Completed, new {id = 3}));
            })
        {
            Reconnect = new Immediately()
        };

        var outcome = await client.SendCommandAsync<CreateThing, ThingCreated>(
            new()
            {
                Name = "New"
            });

        using (Assert.Multiple())
        {
            await Assert.That(outcome.Value.Id).IsEqualTo(3);
            await Assert.That(reattached).IsEquivalentTo([outcome.Id], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ACustomTransportThatCannotAskAgainLeavesACutCommandUnknown()
    {
        var client = new ScryClient(
            (_, _) => throw new NotSupportedException(),
            commandTransport: (request, _) => Receipts(CommandStub.Receipt(request.Id, CommandStatus.Pending)));

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Unknown);
    }

    [Test]
    public async Task AClientWithNoCommandTransportSaysSo()
    {
        var client = new ScryClient((_, _) => throw new NotSupportedException());

        var exception = await Assert.ThrowsExactlyAsync<NotSupportedException>(() => client.SendCommandAsync(Rename));

        await Assert.That(exception!.Message).Contains("command transport");
    }

    // Every step a command takes is reported, over any transport, for the sidecar to list.
    [Test]
    public async Task EveryStepIsReported()
    {
        var stub = new CommandStub(
            CommandStub.Events(CommandStub.Result(CommandStatus.Pending)),
            CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();
        var reported = new List<ScryCommandActivity>();
        client.CommandActivity += _ =>
        {
            lock (reported)
            {
                reported.Add(_);
            }
        };

        var outcome = await client.SendCommandAsync(Rename);

        ScryCommandActivity[] snapshot;
        lock (reported)
        {
            snapshot = [.. reported];
        }

        using (Assert.Multiple())
        {
            await Assert.That(snapshot.Select(_ => _.Kind)).IsEquivalentTo(
                [
                    ScryCommandActivityKind.Sent,
                    ScryCommandActivityKind.Pending,
                    ScryCommandActivityKind.Reattaching,
                    ScryCommandActivityKind.Completed
                ],
                CollectionOrdering.Matching);
            await Assert.That(snapshot.Select(_ => _.Id)).All(_ => Equals(_, outcome.Id));
            await Assert.That(snapshot.Select(_ => _.Attempt)).IsEquivalentTo([1, 1, 2, 2], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task ARefusalIsReported()
    {
        var stub = new CommandStub(CommandStub.Refusal(HttpStatusCode.BadRequest, ScryErrorCode.Validation));
        var client = stub.Client();
        var reported = new List<ScryCommandActivityKind>();
        client.CommandActivity += _ => reported.Add(_.Kind);

        await Assert.ThrowsExactlyAsync<ScryRequestException>(() => client.SendCommandAsync(Rename));

        await Assert.That(reported).IsEquivalentTo([ScryCommandActivityKind.Sent, ScryCommandActivityKind.Refused], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AReportHandlerThatThrowsCostsNothing()
    {
        var stub = new CommandStub(CommandStub.Json(CommandStatus.Completed));
        var client = stub.Client();
        client.CommandActivity += _ => throw new InvalidOperationException("watching must not break sending");

        var outcome = await client.SendCommandAsync(Rename);

        await Assert.That(outcome.Status).IsEqualTo(ScryCommandStatus.Completed);
    }

    [Test]
    public void ANegativeWaitIsRefused() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new CommandStub().Client().CommandWait = TimeSpan.FromSeconds(-1));

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static async IAsyncEnumerable<CommandReceipt> Receipts(params CommandReceipt[] receipts)
    {
        foreach (var receipt in receipts)
        {
            yield return receipt;
        }

        await Task.CompletedTask;
    }

    static async Task Until(Func<bool> reached)
    {
        var started = DateTime.UtcNow;
        while (!reached())
        {
            await Assert.That(DateTime.UtcNow - started).IsLessThan(patience).Because("Waited too long.");
            await Task.Delay(10);
        }
    }

    sealed class GivesUp :
        IScryRetryPolicy
    {
        public TimeSpan? NextDelay(ScryRetryContext context) =>
            null;
    }

    sealed class Immediately :
        IScryRetryPolicy
    {
        public TimeSpan? NextDelay(ScryRetryContext context) =>
            TimeSpan.Zero;
    }
}
