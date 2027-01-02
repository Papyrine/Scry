using Microsoft.EntityFrameworkCore;

/// <summary>
/// A command validated by a FluentValidation validator: the rules are FluentValidation's, and what
/// the sender is told is what an <see cref="ICommandValidator{TCommand}"/> would have told it, each
/// error against the payload member, and the element of a list, it is about.
/// </summary>
public class FluentValidationTests
{
    [Test]
    public async Task EveryFailureIsToldAgainstItsMember()
    {
        await using var host = await CommandHost.Start(
            "FluentErrors",
            // begin-snippet: addFluentValidatorUse
            options => options.AddFluentValidator<CreateShift, CreateShiftRules>()
            // end-snippet
        );
        await AddShifts(host, new(2026, 3, 8));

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
        }
    }

    [Test]
    public async Task APayloadTheRulesPassIsSent()
    {
        await using var host = await CommandHost.Start("FluentValid", _ => _.AddFluentValidator<CreateShift, CreateShiftRules>());

        var receipts = await host.Send("CreateShift", new {name = "Late", day = "2026-03-05", perks = new[] {"Gym"}});

        await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // The two kinds of validator are one list: each is asked, in the order added, and the sender hears
    // what all of them found.
    [Test]
    public async Task ItIsAskedBesideACommandValidator()
    {
        await using var host = await CommandHost.Start(
            "FluentBeside",
            _ =>
            {
                _.AddCommandValidator<CreateShift, CreateShiftValidator>();
                _.AddFluentValidator<CreateShift, CreateShiftRules>();
            });

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-08"}));

        await Assert.That(exception!.Errors!.Select(_ => (_.Member, _.Message)))
            .IsEquivalentTo(
                [
                    ((string?) "Day", "No shift is worked on a Sunday."),
                    ("Day", "No shift is worked on a Sunday.")
                ],
                CollectionOrdering.Matching);
    }

    // A validator's constructor takes what the request's services hold, whether or not the validator
    // itself was registered with them.
    [Test]
    public async Task AValidatorIsMadeFromTheRequestsServices()
    {
        await using var host = await CommandHost.Start(
            "FluentServices",
            _ => _.AddFluentValidator<CreateShift, ClosedDayRules>(),
            _ => _.AddSingleton(new ClosedDay(new(2026, 3, 5))));

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-05"}));

        await Assert.That(exception!.Errors!.Select(_ => (_.Member, _.Message)))
            .IsEquivalentTo([((string?) "Day", "Nothing is worked that day.")], CollectionOrdering.Matching);
    }

    // FluentValidation runs a rule inside a set only for a caller that names the set, and no caller here
    // could: so each is run, those of an included validator too, and none is skipped with nothing said.
    [Test]
    public async Task RulesInsideARuleSetAreRun()
    {
        await using var host = await CommandHost.Start("FluentRuleSets", _ => _.AddFluentValidator<CreateShift, RuleSetRules>());

        var exception = await Assert.ThrowsExactlyAsync<ScryValidationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-05"}));

        await Assert.That(exception!.Errors!.Select(_ => _.Message))
            .IsEquivalentTo(["Outside a set.", "Inside a set.", "Inside another.", "Included, inside a set."], CollectionOrdering.Matching);
    }

    // A warning is FluentValidation's way to say something without failing: it refuses nothing here.
    [Test]
    public async Task AWarningDoesNotRefuseTheCommand()
    {
        await using var host = await CommandHost.Start("FluentWarning", _ => _.AddFluentValidator<CreateShift, WarningRules>());

        var receipts = await host.Send("CreateShift", new {name = "Late", day = "2026-03-05"});

        await Assert.That(receipts[^1].Status).IsEqualTo(CommandStatus.Completed);
    }

    // A failure under a name the command does not spell is a mistake in the server, said as one: put
    // beside a guessed field it would be an error the sender could not act on.
    [Test]
    public async Task AFailureNamingNoPropertyIsTheServersMistake()
    {
        await using var host = await CommandHost.Start("FluentRespelled", _ => _.AddFluentValidator<CreateShift, RespelledRules>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Send("CreateShift", new {name = "Late", day = "2026-03-05"}));

        await Assert.That(exception!.Message).Contains("'shiftName', which is not a property of 'CreateShift'");
    }

    [Test]
    [Arguments(null, null, null)]
    [Arguments("", null, null)]
    [Arguments("Name", "Name", null)]
    [Arguments("Perks[0]", "Perks", 0)]
    [Arguments("Perks[12]", "Perks", 12)]
    [Arguments("Perks[2].Text", "Perks", 2)]
    [Arguments("Owner.Name", "Owner", null)]
    [Arguments("Perks[x]", "Perks", null)]
    [Arguments("Perks[", "Perks", null)]
    public async Task APropertyPathIsReadAsAMemberAndAnIndex(string? path, string? member, int? index)
    {
        var read = FluentPropertyName.Read(path);

        await Assert.That(read).IsEqualTo((member, index));
    }

    static async Task AddShifts(CommandHost host, Date day)
    {
        await using var context = host.Database.NewDbContext();
        foreach (var name in (string[]) ["Second", "Third", "Fourth"])
        {
            context.Shifts.Add(
                new()
                {
                    Name = name,
                    Day = day
                });
        }

        await context.SaveChangesAsync();
    }
}

/// <summary>
/// What <see cref="CreateShiftValidator"/> checks, written as FluentValidation rules: one about a
/// member, one about each element of a list, and one about the command as a whole that reads the
/// database.
/// </summary>
// begin-snippet: fluentValidator
public sealed class CreateShiftRules :
    AbstractValidator<CreateShift>
{
    public CreateShiftRules()
    {
        RuleFor(_ => _.Day)
            .Must(_ => _.DayOfWeek != DayOfWeek.Sunday)
            .WithMessage("No shift is worked on a Sunday.");

        RuleForEach(_ => _.Perks)
            .Must((command, perk) => perk != Perks.None || command.Perks.Count == 1)
            .WithMessage("'None' cannot be listed beside other perks.");

        // A rule that reads the database asks Scry for the request it is validating for.
        RuleFor(_ => _)
            .CustomAsync(
                async (command, context, cancel) =>
                {
                    var day = command.Day;
                    var shifts = await EntityFrameworkQueryableExtensions.CountAsync(
                        context.Scry().Db.Set<Shift>(),
                        _ => _.Day == day,
                        cancel);
                    if (shifts >= 3)
                    {
                        context.AddFailure("That day already has every shift it can take.");
                    }
                });
    }
}
// end-snippet

public sealed record ClosedDay(Date Day);

public sealed class ClosedDayRules :
    AbstractValidator<CreateShift>
{
    public ClosedDayRules(ClosedDay closed) =>
        RuleFor(_ => _.Day)
            .NotEqual(closed.Day)
            .WithMessage("Nothing is worked that day.");
}

public sealed class RuleSetRules :
    AbstractValidator<CreateShift>
{
    public RuleSetRules()
    {
        RuleFor(_ => _.Name).Must(_ => false).WithMessage("Outside a set.");
        RuleSet("Booking", () => RuleFor(_ => _.Name).Must(_ => false).WithMessage("Inside a set."));
        RuleSet("Rostering", () => RuleFor(_ => _.Day).Must(_ => false).WithMessage("Inside another."));
        Include(new IncludedRuleSetRules());
    }
}

public sealed class IncludedRuleSetRules :
    AbstractValidator<CreateShift>
{
    public IncludedRuleSetRules() =>
        RuleSet("Booking", () => RuleFor(_ => _.Day).Must(_ => false).WithMessage("Included, inside a set."));
}

public sealed class WarningRules :
    AbstractValidator<CreateShift>
{
    public WarningRules() =>
        RuleFor(_ => _.Perks)
            .NotEmpty()
            .WithSeverity(Severity.Warning);
}

public sealed class RespelledRules :
    AbstractValidator<CreateShift>
{
    public RespelledRules() =>
        RuleFor(_ => _.Name)
            .Equal("Early")
            .OverridePropertyName("shiftName");
}
