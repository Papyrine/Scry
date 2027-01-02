# Scry.Server.FluentValidation

[FluentValidation](https://docs.fluentvalidation.net) for the commands of a [Scry](https://github.com/WebScry/Scry) server.

A command's payload is validated by an ordinary FluentValidation validator, and each failure reaches the sender as a command error naming the payload member, and the element of a list, it is about. A form puts it beside that field, as it does an error from DataAnnotations or from an `ICommandValidator<TCommand>`.

```cs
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
    }
}
```

```cs
builder.Services.AddScry<SampleContext>(
    _ =>
    {
        _.MaxPendingCommands = 100;
        _.AddFluentValidator<CreateShift, CreateShiftRules>();
    });
```

- A failure from `RuleFor(_ => _.Day)` is about the member `Day`, one from `RuleForEach(_ => _.Perks)` about one element of `Perks`, and one from `RuleFor(_ => _)` about the command as a whole.
- The validator runs after the command's policies and before anything is accepted, so a caller who may not send the command learns nothing from its rules. Any failure of severity `Error` refuses the command with a `400` coded `InvalidPayload`.
- Every rule runs, those inside a `RuleSet` included.
- A rule that reads the database asks for the request it is validating for with `context.Scry()`, inside `MustAsync` or `CustomAsync`.
- The validator is resolved from the request's services where it is registered there, and constructed with them otherwise.
- The rules that need nothing but the command can be [shared with the client](https://github.com/WebScry/Scry/blob/main/docs/command-policies.md#sharing-rules-with-the-client), which runs them before it sends.

[Command policies](https://github.com/WebScry/Scry/blob/main/docs/command-policies.md#fluentvalidation) covers the rest, and what [ExtendedFluentValidation](https://github.com/SimonCropp/ExtendedFluentValidation) adds as a base class.
