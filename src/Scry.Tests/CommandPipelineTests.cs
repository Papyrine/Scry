/// <summary>
/// A command from the wire to its handler and back: bound into the server's class, authorized, its row
/// found through its policies, accepted, handled on a scope of its own, and answered with its outcome —
/// in one receipt where it finishes inside the sync window, and pending then final where it does not.
/// </summary>
public class CommandPipelineTests
{
    [Test]
    public async Task ACommandFinishingInsideTheWindowIsAnsweredWithItsOutcome()
    {
        await using var host = await CommandHost.Start("CommandInline");

        var receipts = await host.Send("CreateShift", new
        {
            name = "Late",
            day = "2026-03-05",
            perks = new[]
            {
                "Gym"
            }
        });

        await Assert.That(receipts).Count().IsEqualTo(1);
        var receipt = receipts[0];
        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(receipt.Result!.Value.GetProperty("id").GetInt32()).IsGreaterThan(0);
            await Assert.That(receipt.Stamp).IsEqualTo(host.Processor.SchemaStamp);
        }
    }

    [Test]
    public async Task ASlowCommandIsAnsweredPendingThenWithItsOutcome()
    {
        await using var host = await CommandHost.Start("CommandPending", _ => _.CommandSyncWindow = TimeSpan.FromMilliseconds(50));
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var reading = host.Database.NewDbContext();
        await using var scope = host.Services.CreateAsyncScope();

        await using var receipts = host.Processor
            .SendCommand(CommandHost.Request("RenameShift", new
            {
                id = 1,
                name = "Night"
            }), reading, scope.ServiceProvider, new HeaderDictionary())
            .GetAsyncEnumerator();

        await Assert.That(await receipts.MoveNextAsync()).IsTrue();
        await Assert.That(receipts.Current.Status).IsEqualTo(CommandStatus.Pending);

        host.Script.Gate.SetResult();

        await Assert.That(await receipts.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(receipts.Current.Status).IsEqualTo(CommandStatus.Completed);
        await Assert.That(await receipts.MoveNextAsync()).IsFalse();
        await Assert.That(host.ShiftName()).IsEqualTo("Night");
    }

    // Saved after the handler returns, through the context it wrote to: a handler never has to.
    [Test]
    public async Task WhatAHandlerChangedIsSaved()
    {
        await using var host = await CommandHost.Start("CommandSaves");

        var receipts = await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        });

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    [Test]
    public async Task AHandlerMayTurnSavingOff()
    {
        await using var host = await CommandHost.Start("CommandSkipsSaving");
        host.Script.SkipSaving = true;

        var receipts = await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        });

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Early");
        }
    }

    [Test]
    public async Task AScryCommandExceptionIsShownToTheClient()
    {
        await using var host = await CommandHost.Start("CommandShowsItsFailure");
        host.Script.Throw = new ScryCommandException("That name is taken.");

        var receipt = (await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        })).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("That name is taken.");
            await Assert.That(host.ShiftName()).IsEqualTo("Early");
        }
    }

    // Anything else a handler throws is a developer's message, so the client is told only that it
    // failed — and the audit trail is where the real message is.
    [Test]
    public async Task AnyOtherFailureIsNotShownButIsAudited()
    {
        await using var host = await CommandHost.Start("CommandHidesItsFailure");
        host.Script.Throw = new InvalidOperationException("Connection string: Server=secret");

        var receipt = (await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        })).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("Command execution failed.");
            await Assert.That(host.Audited.Single().Error).Contains("Server=secret");
            await Assert.That(host.Audited.Single().CommandStatus).IsEqualTo(CommandStatus.Failed);
        }
    }

    [Test]
    public async Task TheHandlerIsHandedTheCallerAndTheTargetsKey()
    {
        await using var host = await CommandHost.Start("CommandContext");

        await host.Send("SealContract", new
        {
            contractId = 1
        }, caller: "alice");

        var (command, caller, keys) = host.Script.Seen.Single();
        using (Assert.Multiple())
        {
            await Assert.That(command).IsEqualTo("SealContract");
            await Assert.That(caller).IsEqualTo("alice");
            await Assert.That(keys).IsEquivalentTo(new object[]
            {
                1
            }, CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task AnUnknownCommandIsRejected()
    {
        await using var host = await CommandHost.Start("CommandUnknown");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("Teleport", new
        {
        }));

        await Assert.That(exception!.Message).IsEqualTo("Unknown command 'Teleport'.");
    }

    // A property behind [CommandIgnore] is the server's to fill: a payload naming it is refused, by the
    // name the client used and no CLR type.
    [Test]
    public async Task APayloadNamingAPropertyTheCommandDoesNotExposeIsRejected()
    {
        await using var host = await CommandHost.Start("CommandIgnoredMember");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("SealContract", new
        {
            contractId = 1,
            sealedBy = "mallory"
        }));

        await Assert.That(exception!.Message).IsEqualTo("The payload of command 'SealContract' carries 'sealedBy', which the command does not have.");
    }

    [Test]
    public async Task APayloadWithoutItsTargetsKeyIsRejected()
    {
        await using var host = await CommandHost.Start("CommandMissingKey");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("SealContract", new
        {
        }));

        await Assert.That(exception!.Message).IsEqualTo("The payload of command 'SealContract' is missing 'contractId'.");
    }

    [Test]
    public async Task AnEnumTravelsByNameOnly()
    {
        await using var host = await CommandHost.Start("CommandEnumByNumber");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new
        {
            name = "Late",
            day = "2026-03-05",
            perks = new[]
            {
                1
            }
        }));

        await Assert.That(exception!.Message).StartsWith("The payload of command 'CreateShift' is not valid at '$.perks");
    }

    // And by its declared spelling: "gym" is not a name Perks declares, however a reader matching names
    // whatever their case would have taken it. The wire has one spelling for a value, and so does a payload.
    [Test]
    public async Task AnEnumTravelsByItsDeclaredSpelling()
    {
        await using var host = await CommandHost.Start("CommandEnumByCase");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new
        {
            name = "Late",
            day = "2026-03-05",
            perks = new[]
            {
                "gym"
            }
        }));

        await Assert.That(exception!.Message).StartsWith("The payload of command 'CreateShift' is not valid at '$.perks");
    }

    [Test]
    public async Task APayloadThatIsNotAnObjectIsRejected()
    {
        await using var host = await CommandHost.Start("CommandNotAnObject");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("SealContract", new[]
        {
            1
        }));

        await Assert.That(exception!.Message).IsEqualTo("The payload of command 'SealContract' must be a JSON object.");
    }

    [Test]
    public async Task ACallerThePolicyRefusesOutrightIsDenied()
    {
        await using var host = await CommandHost.Start("CommandDenied", register: _ => _.AddSingleton(new CommandGate
        {
            Open = false
        }));

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("SealContract", new
        {
            contractId = 1
        }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).IsEqualTo("Not permitted.");
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // A plain policy gives no reason, so its caller is told the server's default: the line WhyNot and
    // the capabilities read already showed, whatever the host set it to.
    [Test]
    public async Task ACallerAPlainPolicyRefusesIsToldTheServersDefault()
    {
        await using var host = await CommandHost.Start(
            "CommandDeniedWithDefault",
            _ => _.DefaultRefusal = "Ask the office.",
            _ => _.AddSingleton(new CommandGate
            {
                Open = false
            }));

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("SealContract", new
        {
            contractId = 1
        }));

        await Assert.That(exception!.Message).IsEqualTo("Ask the office.");
    }

    // The policy is asked before the payload is read, as it says it is. A caller it refuses is told so
    // and nothing else: not what the binder would have made of a payload it had no business sending,
    // and the refusal is audited as the denial it is rather than as a payload gone wrong.
    [Test]
    public async Task ADeniedCallerIsRefusedBeforeItsPayloadIsRead()
    {
        await using var host = await CommandHost.Start("CommandDeniedBeforeBinding", register: _ => _.AddSingleton(new CommandGate
        {
            Open = false
        }));

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("SealContract", new
        {
            contractId = 1,
            sealedBy = "mallory"
        }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).IsEqualTo("Not permitted.");
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Denied);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // One query, one answer: a row the command's policy denies reads exactly as a row that is not there,
    // so a caller probing keys learns nothing about rows it may not act on.
    [Test]
    public async Task ARowDenialIsIndistinguishableFromAMissingRow()
    {
        await using var host = await CommandHost.Start("CommandRowDenied");

        var denied = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("SealContract", new
        {
            contractId = UnsealedContractsPolicy.SealedId
        }));
        var missing = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("SealContract", new
        {
            contractId = 999
        }));

        using (Assert.Multiple())
        {
            await Assert.That(denied!.Message).IsEqualTo(ScryCommandNotFoundException.TargetMessage);
            await Assert.That(missing!.Message).IsEqualTo(denied.Message);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // The row check is the same policy, asked with the command's own context: one contract, refused to a
    // caller whose desk holds another — with the answer a missing row gets — and accepted from the caller
    // whose desk holds it.
    [Test]
    public async Task TheRowCheckIsThisCallers()
    {
        await using var host = await CommandHost.Start("CommandRowsPerCaller", register: _ => _.AddScoped<SealDesk>());
        await using var mine = Call(host, contract: 1);
        await using var theirs = Call(host, contract: 2);

        var refused = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("SealContract", new
        {
            contractId = 1
        }, services: theirs.ServiceProvider));
        var receipts = await host.Send("SealContract", new
        {
            contractId = 1
        }, services: mine.ServiceProvider);

        using (Assert.Multiple())
        {
            await Assert.That(refused!.Message).IsEqualTo(ScryCommandNotFoundException.TargetMessage);
            await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Seen.Single().Keys).IsEquivalentTo(new object[]
            {
                1
            }, CollectionOrdering.Matching);
        }
    }

    // A policy that says why refuses a caller with its reason, where a plain one has only the generic line.
    [Test]
    public async Task ACallerAPolicyRefusesWithAReasonIsToldIt()
    {
        await using var host = await CommandHost.Start("CommandRefusedWithReason", register: _ => _.AddSingleton(new CommandGate
        {
            Open = false
        }));
        var early = await ShiftId(host, "Early");

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("CloseShift", new
        {
            id = early
        }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).IsEqualTo(CloseShiftPolicy.Shut);
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Denied);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // A row the caller can read, refused by a policy that says why, is refused with the reason: the
    // caller already sees the row, so saying why tells them nothing a query would not. A row that is
    // not there is still the one 404.
    [Test]
    public async Task ARowAPolicyRefusesWithAReasonIsToldIt()
    {
        await using var host = await CommandHost.Start("CommandRowRefusedWithReason");
        var late = await AddShift(host, "Late");
        var unnamed = await AddShift(host, "");

        var pastMidnight = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("CloseShift", new
        {
            id = late
        }));
        var noName = await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("CloseShift", new
        {
            id = unnamed
        }));
        var missing = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("CloseShift", new
        {
            id = 999
        }));

        using (Assert.Multiple())
        {
            await Assert.That(pastMidnight!.Message).IsEqualTo(CloseShiftPolicy.PastMidnight);
            await Assert.That(noName!.Message).IsEqualTo(CloseShiftPolicy.Unnamed);
            await Assert.That(missing!.Message).IsEqualTo(ScryCommandNotFoundException.TargetMessage);
            await Assert.That(host.Audited.Select(_ => _.Outcome)).IsEquivalentTo([ScryQueryOutcome.Denied, ScryQueryOutcome.Denied, ScryQueryOutcome.Rejected], CollectionOrdering.Matching);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    [Test]
    public async Task ARowAPolicyAllowsIsSent()
    {
        await using var host = await CommandHost.Start("CommandRowAllowedWithReasons");
        var early = await ShiftId(host, "Early");

        var receipts = await host.Send("CloseShift", new
        {
            id = early
        });

        await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // A payload rule decides from what the command carries, reading the database as it does: a payload
    // it refuses is a 403 with its reason, audited as the denial it is, and nothing is accepted or run.
    [Test]
    public async Task APayloadThePolicyRefusesIsDeniedWithItsReason()
    {
        await using var host = await CommandHost.Start("CommandPayloadRefused");

        var exception = await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("CreateShift", new
        {
            name = "Early",
            day = "2026-03-05"
        }));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Message).IsEqualTo("A shift is already named 'Early'.");
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Denied);
            await Assert.That(host.Script.Seen).IsEmpty();
            await Assert.That(host.Processor.PendingCommands).IsEqualTo(0);
        }
    }

    [Test]
    public async Task APayloadThePolicyAllowsIsSent()
    {
        await using var host = await CommandHost.Start("CommandPayloadAllowed");

        var receipts = await host.Send("CreateShift", new
        {
            name = "Night",
            day = "2026-03-05"
        });

        await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // The payload is decided last: a target that is not there, or one the row rule refuses, is answered
    // before the payload rule is asked, so it is only ever shown a row the caller may act on.
    [Test]
    public async Task APayloadRuleSeesOnlyATargetTheCallerMayActOn()
    {
        await using var host = await CommandHost.Start("CommandPayloadAfterTarget", register: _ => _.AddSingleton<PayloadsSeen>());
        var seen = host.Services.GetRequiredService<PayloadsSeen>();
        var early = await ShiftId(host, "Early");
        var late = await AddShift(host, "Late");

        await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("CloseShift", new
        {
            id = 999
        }));
        await Assert.ThrowsExactlyAsync<ScryCommandRefusedException>(() => host.Send("CloseShift", new
        {
            id = late
        }));
        await host.Send("CloseShift", new
        {
            id = early
        });

        await Assert.That(seen.Ids).IsEquivalentTo([early], CollectionOrdering.Matching);
    }

    // A caller refused outright is refused before the payload is read, so the payload rule is never asked.
    [Test]
    public async Task ACallerRefusedOutrightNeverReachesThePayloadRule()
    {
        await using var host = await CommandHost.Start(
            "CommandPayloadAfterCaller",
            register: _ => _
                .AddSingleton<PayloadsSeen>()
                .AddSingleton(new CommandGate
                {
                    Open = false
                }));
        var early = await ShiftId(host, "Early");

        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("CloseShift", new
        {
            id = early
        }));

        await Assert.That(host.Services.GetRequiredService<PayloadsSeen>().Ids).IsEmpty();
    }

    // A payload rule cannot be known before there is a payload: the capabilities read, and every Can,
    // allow a command whose only rule is about its payload.
    [Test]
    public async Task APayloadRuleLeavesTheCapabilitiesAlone()
    {
        await using var host = await CommandHost.Start("CommandPayloadCapabilities");
        await using var reading = host.Database.NewDbContext();

        var capabilities = host.Processor.Capabilities(reading, host.Services, new HeaderDictionary());

        using (Assert.Multiple())
        {
            await Assert.That(capabilities.Commands).Contains("CreateShift");
            await Assert.That(capabilities.Refused).IsNull();
        }
    }

    [Test]
    public async Task APolicyDecidingNothingIsRefusedAtStartup()
    {
        var exception = Assert.Throws<Exception>(() => CommandPolicy.RowsEntity(typeof(object), typeof(CreateShift)));

        await Assert.That(exception.Message).IsEqualTo("Command policy 'Object' implements neither ICommandPolicy<CreateShift> nor ICommandPayloadPolicy<CreateShift>, so it decides nothing about 'CreateShift'.");
    }

    static async Task<int> AddShift(CommandHost host, string name)
    {
        await using var context = host.Database.NewDbContext();
        var shift = new Shift
        {
            Name = name,
            Day = new(2026, 3, 5)
        };
        context.Shifts.Add(shift);
        await context.SaveChangesAsync();
        return shift.Id;
    }

    static async Task<int> ShiftId(CommandHost host, string name)
    {
        await using var context = host.Database.NewDbContext();
        return context.Shifts.Single(_ => _.Name == name).Id;
    }

    // A call's own scope with the caller's desk filled in, as an app's middleware fills in the current user.
    static AsyncServiceScope Call(CommandHost host, int contract)
    {
        var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SealDesk>().Contract = contract;
        return scope;
    }

    [Test]
    public async Task ADuplicateIdIsRejected()
    {
        await using var host = await CommandHost.Start("CommandDuplicateId");
        var id = Guid.NewGuid();
        await host.Send("SealContract", new
        {
            contractId = 1
        }, id: id);

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("SealContract", new
        {
            contractId = 1
        }, id: id));

        await Assert.That(exception!.Message).Contains("has already been sent");
    }

    [Test]
    public async Task TheServersLimitIsEnforced()
    {
        await using var host = await CommandHost.Start(
            "CommandServerLimit",
            _ =>
            {
                _.MaxPendingCommands = 1;
                _.CommandSyncWindow = TimeSpan.Zero;
            });
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.That((await FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        })).Status).IsEqualTo(CommandStatus.Pending);

        var exception = await Assert.ThrowsExactlyAsync<ScryCommandLimitException>(() => FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }));

        host.Script.Gate.SetResult();
        await Assert.That(exception!.PerCaller).IsFalse();
    }

    // A caller with no room left is refused before anything is spent on the command: its payload is
    // not bound and its target not looked for, so a missing target is not what it is told.
    [Test]
    public async Task ALimitIsCheckedBeforeTheTargetIsLookedFor()
    {
        await using var host = await CommandHost.Start(
            "CommandLimitFirst",
            _ =>
            {
                _.MaxPendingCommandsPerCaller = 1;
                _.CommandSyncWindow = TimeSpan.Zero;
            });
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }, "alice");

        var refused = await Assert.ThrowsExactlyAsync<ScryCommandLimitException>(() => FirstReceipt(host, "SealContract", new
        {
            contractId = 999
        }, "alice"));

        host.Script.Gate.SetResult();
        await Assert.That(refused!.PerCaller).IsTrue();
    }

    [Test]
    public async Task ACallersLimitIsTheirsAlone()
    {
        await using var host = await CommandHost.Start(
            "CommandCallerLimit",
            _ =>
            {
                _.MaxPendingCommandsPerCaller = 1;
                _.CommandSyncWindow = TimeSpan.Zero;
            });
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.That((await FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }, "alice")).Status).IsEqualTo(CommandStatus.Pending);

        var refused = await Assert.ThrowsExactlyAsync<ScryCommandLimitException>(() => FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }, "alice"));
        var other = await FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }, "bob");

        host.Script.Gate.SetResult();
        using (Assert.Multiple())
        {
            await Assert.That(refused!.PerCaller).IsTrue();
            await Assert.That(other.Status).IsEqualTo(CommandStatus.Pending);
        }
    }

    // Asked again by its id, a command answers its own caller — and nobody else, who is told exactly
    // what an id nobody sent is told.
    [Test]
    public async Task AReceiptIsGivenOnlyToItsCaller()
    {
        await using var host = await CommandHost.Start("CommandReceipt", _ => _.CommandSyncWindow = TimeSpan.Zero);
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Guid.NewGuid();
        await Assert.That((await FirstReceipt(host, "SealContract", new
        {
            contractId = 1
        }, "alice", id)).Status).IsEqualTo(CommandStatus.Pending);

        var stranger = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => Receipts(host.Processor.Receipt(id, host.Services, "bob")));
        var unknown = await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => Receipts(host.Processor.Receipt(Guid.NewGuid(), host.Services, "alice")));

        host.Script.Gate.SetResult();
        var own = await Receipts(host.Processor.Receipt(id, host.Services, "alice")).WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(stranger!.Message).IsEqualTo(unknown!.Message);
            await Assert.That(own.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // The wait is the client's and the command is its handler's: a client that stops waiting has not
    // taken the command back.
    [Test]
    public async Task StoppingTheWaitDoesNotStopTheCommand()
    {
        await using var host = await CommandHost.Start("CommandAbandoned", _ => _.CommandSyncWindow = TimeSpan.Zero);
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Guid.NewGuid();
        using (var leaving = new CancelSource())
        {
            await using var reading = host.Database.NewDbContext();
            await using var scope = host.Services.CreateAsyncScope();
            await using var receipts = host.Processor
                .SendCommand(CommandHost.Request("RenameShift", new
                {
                    id = 1,
                    name = "Night"
                }, id), reading, scope.ServiceProvider, new HeaderDictionary(), cancel: leaving.Token)
                .GetAsyncEnumerator(leaving.Token);
            await Assert.That(await receipts.MoveNextAsync()).IsTrue();
            await leaving.CancelAsync();
        }

        host.Script.Gate.SetResult();
        var receipt = (await Receipts(host.Processor.Receipt(id, host.Services)).WaitAsync(patience)).Last();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    [Test]
    public async Task ACompletedTargetedCommandNotifiesItsTarget()
    {
        await using var host = await CommandHost.Start("CommandNotifies");
        List<ScryChange> changes = [];
        using var listening = host.Processor.Changes.Listen(change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        });

        // A handler that saves nothing: the notification is the pipeline's, not the interceptor's.
        await host.Send("SealContract", new
        {
            contractId = 1
        });

        ScryChange[] snapshot;
        lock (changes)
        {
            snapshot = [.. changes];
        }

        await Assert.That(snapshot.SelectMany(_ => _.Entities)).Contains("Contract");
    }

    [Test]
    public async Task AFailedCommandNotifiesNothing()
    {
        await using var host = await CommandHost.Start("CommandFailsQuietly");
        host.Script.Throw = new ScryCommandException("No.");
        List<ScryChange> changes = [];
        using var listening = host.Processor.Changes.Listen(change =>
        {
            lock (changes)
            {
                changes.Add(change);
            }
        });

        await host.Send("SealContract", new
        {
            contractId = 1
        });

        ScryChange[] snapshot;
        lock (changes)
        {
            snapshot = [.. changes];
        }

        await Assert.That(snapshot).IsEmpty();
    }

    // One entry for a command answered with its outcome; two for one answered pending — the second when
    // it finishes, from a scope of its own.
    [Test]
    public async Task APendingCommandIsAuditedAgainWhenItFinishes()
    {
        await using var host = await CommandHost.Start("CommandAudited", _ => _.CommandSyncWindow = TimeSpan.Zero);
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        });
        await WaitFor(() => host.Audited.Count == 1);

        host.Script.Gate.SetResult();
        await sending.WaitAsync(patience);
        await WaitFor(() => host.Audited.Count == 2);

        using (Assert.Multiple())
        {
            await Assert.That(host.Audited[0].CommandStatus).IsEqualTo(CommandStatus.Pending);
            await Assert.That(host.Audited[1].CommandStatus).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Audited[1].Command!.Command).IsEqualTo("RenameShift");
            await Assert.That(host.Audited[1].Request).IsNull();
        }
    }

    // A caller that leaves inside the sync window has still had its command accepted: it is audited as
    // pending when the caller goes, and again when it finishes.
    [Test]
    public async Task ACommandWhoseCallerLeftInsideTheWindowIsAudited()
    {
        await using var host = await CommandHost.Start("CommandLeftInWindow");
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var leaving = new CancelSource();
        var sending = host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        }, cancel: leaving.Token);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        await leaving.CancelAsync();
        // Not leaving's token: it is already cancelled, so the wait would throw whatever sending did.
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));
        await WaitFor(() => host.Audited.Count == 1);

        host.Script.Gate.SetResult();
        await WaitFor(() => host.Audited.Count == 2);

        using (Assert.Multiple())
        {
            await Assert.That(host.Audited[0].CommandStatus).IsEqualTo(CommandStatus.Pending);
            await Assert.That(host.Audited[1].CommandStatus).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    // The second entry of a command answered pending is written when it finishes, with nobody waiting
    // on it. An auditor that throws there fails nothing, and is counted rather than surfacing in the
    // handler, which would otherwise report a failure over a command that had already finished.
    [Test]
    public async Task AnAuditorThatThrowsAsACommandFinishesIsCounted()
    {
        List<string> failures = [];
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Name == "scry.server.command.audit.failures")
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "error.type")
                {
                    lock (failures)
                    {
                        failures.Add((string) tag.Value!);
                    }
                }
            }
        });
        listener.Start();

        await using var host = await CommandHost.Start(
            "CommandAuditorThrows",
            _ => _.CommandSyncWindow = TimeSpan.Zero,
            _ => _.AddSingleton<IScryAuditor, ThrowingOnFinish>());
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var id = Guid.NewGuid();
        var sending = host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        }, id: id);
        await WaitFor(() => !host.Script.Seen.IsEmpty);

        host.Script.Gate.SetResult();
        await sending.WaitAsync(patience);
        var receipt = (await Receipts(host.Processor.Receipt(id, host.Services)).WaitAsync(patience)).Last();
        await WaitFor(() =>
        {
            lock (failures)
            {
                return failures.Contains(typeof(AuditStoreDown).FullName!);
            }
        });

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            // Contains rather than equivalent: the listener hears every test in the process.
            await Assert.That(failures).Contains(typeof(AuditStoreDown).FullName!);
        }
    }

    // Lets the first entry through and throws on the one written as the command finishes.
    sealed class ThrowingOnFinish :
        IScryAuditor
    {
        public void Record(ScryAuditEntry entry)
        {
            if (entry.CommandStatus == CommandStatus.Completed)
            {
                throw new AuditStoreDown();
            }
        }
    }

    sealed class AuditStoreDown() :
        Exception("The audit store is down.");

    [Test]
    public async Task ARefusalIsAudited()
    {
        await using var host = await CommandHost.Start("CommandRefusalAudited");

        await Assert.ThrowsExactlyAsync<ScryCommandNotFoundException>(() => host.Send("SealContract", new
        {
            contractId = 999
        }));

        var entry = host.Audited.Single();
        using (Assert.Multiple())
        {
            await Assert.That(entry.Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
            await Assert.That(entry.CommandStatus).IsNull();
            await Assert.That(entry.Command!.Command).IsEqualTo("SealContract");
        }
    }

    [Test]
    public async Task CapabilitiesFollowTheCommandWidePolicy()
    {
        await using var host = await CommandHost.Start("CommandCapabilities");
        await using var reading = host.Database.NewDbContext();
        await using var closed = new ServiceCollection().AddSingleton(new CommandGate
        {
            Open = false
        }).AddSingleton(new Archivist
        {
            Allowed = true
        }).BuildServiceProvider();

        var open = host.Processor.Capabilities(reading, host.Services, new HeaderDictionary());
        var shut = host.Processor.Capabilities(reading, closed, new HeaderDictionary());

        using (Assert.Multiple())
        {
            await Assert.That(open.Commands).IsEquivalentTo(["CloseShift", "CreateShift", "Pin", "RenameShift", "RestoreNotice", "SealContract", "SubmitReport", "ThawRota", "ViewArchive"], CollectionOrdering.Matching);
            await Assert.That(shut.Commands).IsEquivalentTo(["CreateShift", "Pin", "RenameShift", "RestoreNotice", "SubmitReport", "ThawRota", "ViewArchive"], CollectionOrdering.Matching);
            await Assert.That(open.Stamp).IsEqualTo(host.Processor.SchemaStamp);
            await Assert.That(open.Refused).IsNull();
        }
    }

    // What the caller may not send is listed with why: a policy's reason where it gives one, and the
    // server's default line where a plain policy refuses.
    [Test]
    public async Task CapabilitiesSayWhyNot()
    {
        await using var host = await CommandHost.Start("CommandCapabilitiesWhyNot");
        await using var reading = host.Database.NewDbContext();
        await using var closed = new ServiceCollection().AddSingleton(new CommandGate
        {
            Open = false
        }).AddSingleton(new Archivist
        {
            Allowed = true
        }).BuildServiceProvider();

        var shut = host.Processor.Capabilities(reading, closed, new HeaderDictionary());

        await Assert.That(shut.Refused!)
            .IsEquivalentTo<IReadOnlyList<CommandRefusal>, CommandRefusal>(
                [
                    new("CloseShift", CloseShiftPolicy.Shut),
                    new("SealContract", "Not permitted.")
                ],
                CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheDefaultRefusalIsTheServersToSay()
    {
        await using var host = await CommandHost.Start("CommandDefaultRefusal", _ => _.DefaultRefusal = "Ask the office.");
        await using var reading = host.Database.NewDbContext();
        await using var closed = new ServiceCollection().AddSingleton(new CommandGate
        {
            Open = false
        }).AddSingleton(new Archivist
        {
            Allowed = true
        }).BuildServiceProvider();

        var shut = host.Processor.Capabilities(reading, closed, new HeaderDictionary());

        await Assert.That(shut.Refused!.Single(_ => _.Command == "SealContract").Reason).IsEqualTo("Ask the office.");
    }

    [Test]
    public async Task CommandsAreOffUntilAServerSaysHowManyItWillHold()
    {
        await using var context = TestContext.CreateSeeded();

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in SharedProcessor.Instance.SendCommand(CommandHost.Request("SealContract", new
                           {
                               contractId = 1
                           }), context))
            {
            }
        });

        await Assert.That(exception!.Message).StartsWith("Commands are off");
    }

    // A command's save reaches a live query on the same processor through the interceptor on the
    // handler's context: nothing about the command is sent to it, only the rows it now reads.
    [Test]
    public async Task ALiveQuerySeesACommandsSave()
    {
        await using var host = await CommandHost.Start("CommandReachesALiveQuery");
        await using var answers = LiveShiftNames(host).GetAsyncEnumerator();
        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(answers.Current).IsEquivalentTo(["Early"], CollectionOrdering.Matching);

        await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        });

        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(answers.Current).IsEquivalentTo(["Night"], CollectionOrdering.Matching);
    }

    // A bulk write no interceptor can see still reaches it: a completed targeted command reports its
    // target, whatever its handler wrote with.
    [Test]
    public async Task ALiveQuerySeesABulkWriteThroughTheTargetNotice()
    {
        await using var host = await CommandHost.Start("CommandBulkReachesALiveQuery");
        host.Script.Bulk = true;
        await using var answers = LiveShiftNames(host).GetAsyncEnumerator();
        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();

        await host.Send("RenameShift", new
        {
            id = 1,
            name = "Night"
        });

        await Assert.That(await answers.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(answers.Current).IsEquivalentTo(["Night"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task EveryCommandHasToGoSomewhere()
    {
        await using var host = await CommandHost.Start("CommandUnrouted");
        await using var empty = new ServiceCollection().BuildServiceProvider();

        var exception = Assert.ThrowsExactly<Exception>(() => host.Processor.EnsureCommandsDispatchable(empty));

        await Assert.That(exception.Message).StartsWith("Command 'CloseShift' has nowhere to go: no dispatcher claims it and no ICommandHandler<CloseShift> is registered.");
    }

    [Test]
    public async Task ACommandTwoDispatchersClaimIsRefused()
    {
        await using var host = await CommandHost.Start(
            "CommandClaimedTwice",
            _ =>
            {
                _.AddDispatcher<ClaimsEverything>();
                _.AddDispatcher<AlsoClaimsEverything>();
            },
            _ => _.AddSingleton<ClaimsEverything>().AddSingleton<AlsoClaimsEverything>());

        var exception = Assert.ThrowsExactly<Exception>(() => host.Processor.EnsureCommandsDispatchable(host.Services));

        await Assert.That(exception.Message).Contains("is claimed by ClaimsEverything and AlsoClaimsEverything");
    }

    // A dispatcher claims what it says it claims and reports the outcome back: the pipeline around it
    // is the same one an in-process handler runs in.
    [Test]
    public async Task ADispatcherCarriesTheCommandAndReportsItsOutcome()
    {
        await using var host = await CommandHost.Start(
            "CommandDispatched",
            _ => _.AddDispatcher<ClaimsEverything>(),
            _ => _.AddSingleton<ClaimsEverything>());
        var dispatcher = host.Services.GetRequiredService<ClaimsEverything>();
        dispatcher.Processor = host.Processor;

        var receipt = (await host.Send("SealContract", new
        {
            contractId = 1
        }, caller: "alice")).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Seen).IsEmpty();
            await Assert.That(dispatcher.Envelopes.Single().Caller).IsEqualTo("alice");
            await Assert.That(dispatcher.Envelopes.Single().Keys).IsEquivalentTo(new object[]
            {
                1
            }, CollectionOrdering.Matching);
            await Assert.That(((Seal) dispatcher.Envelopes.Single().Command).ContractId).IsEqualTo(1);
        }
    }

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static IAsyncEnumerable<IReadOnlyList<string>> LiveShiftNames(CommandHost host)
    {
        var reading = host.Database.NewDbContext();
        var client = new ScryClient(
            (request, _) => Task.FromResult(host.Processor.Execute(request, reading)),
            subscribeTransport: (request, cancel) => host.Processor.Subscribe(request, reading, cancel));
        return Names(client);
    }

    static async IAsyncEnumerable<IReadOnlyList<string>> Names(ScryClient client)
    {
        await foreach (var rows in client.Source<Shift>("Shift", ["Name"]).OrderBy(_ => _.Id).Select(_ => new
                       {
                           _.Name
                       }).Live())
        {
            yield return [.. rows.Select(_ => _.Name)];
        }
    }

    static async Task<CommandReceipt> FirstReceipt(CommandHost host, string command, object payload, string? caller = null, Guid? id = null)
    {
        await using var reading = host.Database.NewDbContext();
        await using var scope = host.Services.CreateAsyncScope();
        await foreach (var receipt in host.Processor.SendCommand(CommandHost.Request(command, payload, id), reading, scope.ServiceProvider, new HeaderDictionary(), caller))
        {
            return receipt;
        }

        throw new("No receipt.");
    }

    static async Task<List<CommandReceipt>> Receipts(IAsyncEnumerable<CommandReceipt> receipts)
    {
        List<CommandReceipt> read = [];
        await foreach (var receipt in receipts)
        {
            read.Add(receipt);
        }

        return read;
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

    sealed class ClaimsEverything :
        ICommandDispatcher
    {
        public ScryProcessor? Processor { get; set; }

        public ConcurrentQueue<CommandEnvelope> Envelopes { get; } = new();

        public bool CanDispatch(Type commandType) =>
            true;

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel)
        {
            Envelopes.Enqueue(envelope);
            Processor?.CompleteCommand(envelope.Id);
            return Task.CompletedTask;
        }
    }

    sealed class AlsoClaimsEverything :
        ICommandDispatcher
    {
        public bool CanDispatch(Type commandType) =>
            true;

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
            Task.CompletedTask;
    }
}
