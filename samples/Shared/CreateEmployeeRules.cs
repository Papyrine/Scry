using FluentValidation;

// begin-snippet: sharedRules
/// <summary>
/// The rules about a hire that need nothing but the hire. Compiled into the client and into the server,
/// and each project's global using says which <c>CreateEmployee</c> is meant: the one generated into
/// <c>Scry.Generated</c>, or the model's.
/// </summary>
class CreateEmployeeRules :
    AbstractValidator<CreateEmployee>
{
    public CreateEmployeeRules() =>
        RuleFor(_ => _.Name)
            .NotEmpty()
            .WithMessage("Say who to hire.");
}
// end-snippet
