/// <summary>
/// What a command's sender is told was wrong, error by error: the rules its payload broke — the class's
/// DataAnnotations and the host's validators, which refuse it before anything runs — and what its handler
/// found, which fails it. Each error names the payload member it is about, where it is about one, and
/// never a member the sender could not set.
/// </summary>
public class CommandErrorTests
{
    [Test]
    public async Task ABrokenDataAnnotationIsRefusedMemberByMember()
    {
        await using var host = await CommandHost.Start("CommandErrorsAnnotated");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "", day = "2026-03-05"}));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Errors!.Select(_ => (_.Member, _.Index))).IsEquivalentTo([((string?) "Name", (int?) null)], CollectionOrdering.Matching);
            await Assert.That(exception.Errors![0].Message).IsEqualTo("The field Name must be a string with a minimum length of 1 and a maximum length of 40.");
            await Assert.That(exception.Message).IsEqualTo($"The payload of command 'CreateShift' is not valid: {exception.Errors[0].Message}");
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.InvalidPayload);
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // The same refusal where it is the class that says what is wrong with itself. What each kind of rule
    // is asked, and when, is CommandRuleTests'.
    [Test]
    public async Task ACommandThatFindsItselfInvalidIsRefused()
    {
        await using var host = await CommandHost.Start("CommandErrorsSelf");

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-05", perks = new[] {"Gym", "Gym"}}));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Errors!.Single()).IsEqualTo(new("A perk is listed once.") {Member = "Perks"});
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.InvalidPayload);
            await Assert.That(host.Audited.Single().Outcome).IsEqualTo(ScryQueryOutcome.Rejected);
            await Assert.That(host.Script.Seen).IsEmpty();
        }
    }

    // Every validator is asked and every error it finds is told at once, each about its member, an
    // element of a list, or the command as a whole; nothing is accepted.
    [Test]
    public async Task AValidatorsErrorsRefuseTheCommandBeforeAnythingRuns()
    {
        await using var host = await CommandHost.Start(
            "CommandErrorsValidated",
            // begin-snippet: addCommandValidator
            options => options.AddCommandValidator<CreateShift, CreateShiftValidator>()
            // end-snippet
        );
        await AddShift(host, "Second", new(2026, 3, 8));
        await AddShift(host, "Third", new(2026, 3, 8));
        await AddShift(host, "Fourth", new(2026, 3, 8));

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-08", perks = new[] {"Gym", "None"}}));

        using (Assert.Multiple())
        {
            await Assert.That(exception!.Errors!.Select(_ => (_.Member, _.Index, _.Message)))
                .IsEquivalentTo(
                    [
                        ((string?) "Day", (int?) null, "No shift is worked on a Sunday."),
                        ("Perks", 1, "'None' cannot be listed beside other perks."),
                        (null, null, "That day already has every shift it can take.")
                    ],
                    CollectionOrdering.Matching);
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.InvalidPayload);
            await Assert.That(host.Script.Seen).IsEmpty();
            await Assert.That(host.Processor.PendingCommands).IsEqualTo(0);
        }
    }

    [Test]
    public async Task APayloadAValidatorFindsNothingWrongWithIsSent()
    {
        await using var host = await CommandHost.Start("CommandErrorsValid", _ => _.AddCommandValidator<CreateShift, CreateShiftValidator>());

        var receipts = await host.Send("CreateShift", new {name = "Late", day = "2026-03-05", perks = new[] {"Gym"}});

        await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // A caller refused for what it carries is told that and nothing else: not whether its payload was
    // valid, which a validator reading the database might give away.
    [Test]
    public async Task AValidatorIsAskedOnlyOnceThePayloadIsAllowed()
    {
        await using var host = await CommandHost.Start(
            "CommandErrorsAfterPolicy",
            _ => _.AddCommandValidator<CreateShift, CountingValidator>(),
            _ => _.AddSingleton<CountingValidator>());

        await Assert.ThrowsExactlyAsync<ScryPermissionException>(() => host.Send("CreateShift", new {name = "Early", day = "2026-03-08"}));

        await Assert.That(host.Services.GetRequiredService<CountingValidator>().Asked).IsEqualTo(0);
    }

    [Test]
    public async Task EveryValidatorIsAsked()
    {
        await using var host = await CommandHost.Start(
            "CommandErrorsEveryValidator",
            _ =>
            {
                _.AddCommandValidator<CreateShift, CreateShiftValidator>();
                _.AddCommandValidator<CreateShift, NamingValidator>();
                _.AddCommandValidator<CreateShift, NamingValidator>();
            });

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "late", day = "2026-03-08"}));

        await Assert.That(exception!.Errors!.Select(_ => _.Message))
            .IsEquivalentTo(["No shift is worked on a Sunday.", NamingValidator.Message], CollectionOrdering.Matching);
    }

    // A payload breaking the command's rules is what a person typed, so it is told as that even from a
    // client generated against another model: the stale stamp is no remedy for it.
    [Test]
    public async Task AnInvalidPayloadFromAStaleClientIsToldItsErrors()
    {
        await using var host = await CommandHost.Start("CommandErrorsStale");
        var request = CommandHost.Request("CreateShift", new {name = "", day = "2026-03-05"}) with
        {
            Stamp = "stale"
        };
        await using var reading = host.Database.NewDbContext();
        await using var scope = host.Services.CreateAsyncScope();

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(async () =>
        {
            await foreach (var _ in host.Processor.SendCommand(request, reading, scope.ServiceProvider, new HeaderDictionary()))
            {
            }
        });

        using (Assert.Multiple())
        {
            await Assert.That(exception!.StaleClient).IsFalse();
            await Assert.That(ErrorCodes.Classify(exception)).IsEqualTo(ScryErrorCode.InvalidPayload);
        }
    }

    [Test]
    public async Task AHandlersErrorsFailTheCommandWithThem()
    {
        await using var host = await CommandHost.Start("CommandErrorsHandled");
        host.Script.During = _ =>
        {
            // begin-snippet: handlerCommandErrors
            var errors = new ScryCommandErrors<CreateShift>();
            errors.Add(_ => _.Name, "That name is kept for the night roster.");
            errors.Add("Shifts are booked through the rota this week.");
            errors.ThrowIfAny();
            // end-snippet
        };

        var receipt = (await host.Send("CreateShift", new {name = "Night", day = "2026-03-05"})).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("That name is kept for the night roster. Shifts are booked through the rota this week.");
            await Assert.That(receipt.Errors!.Select(_ => (_.Member, _.Message)))
                .IsEquivalentTo(
                    [
                        ((string?) "Name", "That name is kept for the night roster."),
                        (null, "Shifts are booked through the rota this week.")
                    ],
                    CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task AHandlerMayGiveItsOwnMessage()
    {
        await using var host = await CommandHost.Start("CommandErrorsMessage");
        host.Script.Throw = new ScryCommandException("Not renamed.", [new("Too long.") {Member = "Name"}]);

        var receipt = (await host.Send("RenameShift", new {id = 1, name = "Night"})).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Error).IsEqualTo("Not renamed.");
            await Assert.That(receipt.Errors!.Single().Member).IsEqualTo("Name");
        }
    }

    // A member the sender never set — here one the server fills — is not one to tell it about: the
    // handler's mistake is answered with the fixed message, and the audit trail has why.
    [Test]
    public async Task AnErrorNamingAMemberTheSenderNeverSetFailsWithTheFixedMessage()
    {
        await using var host = await CommandHost.Start("CommandErrorsHiddenMember");
        host.Script.Throw = new ScryCommandException("Not sealed.", [new("Who?") {Member = "SealedBy"}]);

        var receipt = (await host.Send("SealContract", new {contractId = 1})).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Error).IsEqualTo("Command execution failed.");
            await Assert.That(receipt.Errors).IsNull();
            await Assert.That(host.Audited.Single().Error).Contains("'SealedBy', which is not in the payload of command 'SealContract'");
        }
    }

    [Test]
    [Arguments("Id", 0, "named an element of 'Id' in the payload of command 'RenameShift', which is not a list")]
    [Arguments(null, 0, "named an element, of no member")]
    [Arguments("Shift", null, "named 'Shift', which is not in the payload")]
    public async Task AnErrorNamingWhatIsNotThereFailsWithTheFixedMessage(string? member, int? index, string why)
    {
        await using var host = await CommandHost.Start($"CommandErrorsMisnamed{member}{index}");
        host.Script.Throw = new ScryCommandException(
            "No.",
            [
                new("Wrong.")
                {
                    Member = member,
                    Index = index
                }
            ]);

        var receipt = (await host.Send("RenameShift", new {id = 1, name = "Night"})).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Error).IsEqualTo("Command execution failed.");
            await Assert.That(host.Audited.Single().Error).Contains(why);
        }
    }

    [Test]
    public async Task ErrorsAreHeldToWhatASenderIsShown()
    {
        await using var host = await CommandHost.Start("CommandErrorsBounded");
        host.Script.Throw = new ScryCommandException(
            "Too much.",
            Enumerable.Range(0, ScryCommandException.MaxErrors + 5).Select(_ => new CommandError(new('x', ScryCommandException.MaxMessageLength + 5))));

        var receipt = (await host.Send("RenameShift", new {id = 1, name = "Night"})).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Errors!).Count().IsEqualTo(ScryCommandException.MaxErrors);
            await Assert.That(receipt.Errors![0].Message).IsEqualTo($"{new string('x', ScryCommandException.MaxMessageLength)}…");
        }
    }

    [Test]
    public async Task AnErrorNamesAPropertyDirectly()
    {
        var errors = new ScryCommandErrors<CreateShift>();

        using (Assert.Multiple())
        {
            await Assert.That(() => errors.Add(_ => _.Name.Length, "No.")).ThrowsExactly<ArgumentException>();
            await Assert.That(() => errors.Add(_ => _.Perks, -1, "No.")).ThrowsExactly<ArgumentOutOfRangeException>();
            await Assert.That(errors.HasErrors).IsFalse();
        }

        errors.ThrowIfAny();
        errors.Add(_ => _.Day, "Not that day.");
        var exception = await Assert.That(() => errors.ThrowIfAny()).ThrowsExactly<ScryCommandException>();
        await Assert.That(exception!.Errors.Single()).IsEqualTo(new("Not that day.") {Member = "Day"});
    }

    [Test]
    public async Task AValidatorForAClassThatIsNoCommandIsRefused()
    {
        var exception = Assert.Throws<Exception>(
            () => ScryProcessor.Create<TestContext>(
                options =>
                {
                    options.AddPocoSource<Holiday>(_ => Holiday.Seed());
                    options.AddCommandValidator<Holiday, HolidayValidator>();
                }));

        await Assert.That(exception.Message).Contains("Command validator 'HolidayValidator' is registered for 'Holiday', which carries no [Command]");
    }

    static async Task AddShift(CommandHost host, string name, Date day)
    {
        await using var context = host.Database.NewDbContext();
        context.Shifts.Add(
            new()
            {
                Name = name,
                Day = day
            });
        await context.SaveChangesAsync();
    }

    public sealed class CountingValidator :
        ICommandValidator<CreateShift>
    {
        public int Asked { get; private set; }

        public ValueTask Validate(CreateShift command, ScryCommandErrors<CreateShift> errors, ScryPolicyContext context, Cancel cancel)
        {
            Asked++;
            return ValueTask.CompletedTask;
        }
    }

    public sealed class HolidayValidator :
        ICommandValidator<Holiday>
    {
        public ValueTask Validate(Holiday command, ScryCommandErrors<Holiday> errors, ScryPolicyContext context, Cancel cancel) =>
            ValueTask.CompletedTask;
    }

    public sealed class NamingValidator :
        ICommandValidator<CreateShift>
    {
        public const string Message = "A name starts with a capital.";

        public ValueTask Validate(CreateShift command, ScryCommandErrors<CreateShift> errors, ScryPolicyContext context, Cancel cancel)
        {
            if (command.Name.Length > 0 &&
                char.IsLower(command.Name[0]))
            {
                errors.Add(_ => _.Name, Message);
            }

            return ValueTask.CompletedTask;
        }
    }
}
