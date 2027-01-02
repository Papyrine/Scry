using FluentValidation;

namespace Sample.CommandHandlers;

// begin-snippet: sharedRulesServer
/// <summary>
/// What the server asks of a hire: the rules the client has too, and one that needs the database, which
/// only the server has.
/// </summary>
public sealed class CreateEmployeeValidator :
    AbstractValidator<CreateEmployee>
{
    public CreateEmployeeValidator()
    {
        Include(new CreateEmployeeRules());

        RuleFor(_ => _.DepartmentId)
            .MustAsync((command, id, context, cancel) =>
                context.Scry().Db.Set<Department>().AnyAsync(_ => _.Id == id, cancel))
            .WithMessage("There is no such department.");
    }
}
// end-snippet
