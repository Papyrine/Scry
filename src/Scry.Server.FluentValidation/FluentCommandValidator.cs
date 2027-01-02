/// <summary>
/// Runs one FluentValidation validator as a command validator, and tells each failure as a command
/// error. Constructed by the server, which is why it takes nothing: the validator it runs is made from
/// the request's services as it is asked.
/// </summary>
sealed class FluentCommandValidator<TCommand, TValidator> :
    ICommandValidator<TCommand>
    where TCommand : class
    where TValidator : class, IValidator<TCommand>
{
    // A member named by a failure, as the expression the errors take one as. Built once a name: the
    // names are the command's own properties, so there are few.
    static ConcurrentDictionary<string, Expression<Func<TCommand, object?>>> members = new(StringComparer.Ordinal);

    public async ValueTask Validate(TCommand command, ScryCommandErrors<TCommand> errors, ScryPolicyContext context, Cancel cancel)
    {
        var validator = context.Services.GetService<TValidator>() ??
                        ActivatorUtilities.CreateInstance<TValidator>(context.Services);

        // Every rule set: a plain context runs only the rules outside one, so a rule inside one would be
        // skipped with nothing said, and nothing here could say which set a command was meant for.
        var validation = ValidationContext<TCommand>.CreateWithOptions(command, _ => _.IncludeAllRuleSets());
        validation.RootContextData[ScryFluentValidationExtensions.ContextKey] = context;

        // Asynchronously whatever the rules are: a validator with one asynchronous rule refuses to be
        // run any other way, and one with none loses nothing by it.
        var result = await validator.ValidateAsync(validation, cancel);
        foreach (var failure in result.Errors)
        {
            // A warning is something a host may log or show; it is not a reason to refuse a command.
            if (failure.Severity != Severity.Error)
            {
                continue;
            }

            Add(errors, failure);
        }
    }

    static void Add(ScryCommandErrors<TCommand> errors, ValidationFailure failure)
    {
        var (name, index) = FluentPropertyName.Read(failure.PropertyName);

        // A rule about the command as a whole, RuleFor(_ => _), names no property.
        if (name is null)
        {
            errors.Add(failure.ErrorMessage);
            return;
        }

        var member = members.GetOrAdd(name, Member);
        if (index is { } element)
        {
            errors.Add(member, element, failure.ErrorMessage);
            return;
        }

        errors.Add(member, failure.ErrorMessage);
    }

    static Expression<Func<TCommand, object?>> Member(string name)
    {
        // Exactly as spelled: a property name resolver that respells names, to camel case say, gives
        // names that are not the command's, and guessing which property was meant is how an error ends
        // up beside the wrong field.
        if (typeof(TCommand).GetProperty(name) is not { } property)
        {
            throw new InvalidOperationException($"{typeof(TValidator).Name} reported a failure for '{name}', which is not a property of '{typeof(TCommand).Name}'. A command error names a payload property as the class spells it: leave FluentValidation's property names as they are (no PropertyNameResolver, no OverridePropertyName to another spelling), and write a rule about several properties against the command itself.");
        }

        var command = Expression.Parameter(typeof(TCommand), "_");
        return Expression.Lambda<Func<TCommand, object?>>(
            Expression.Convert(Expression.Property(command, property), typeof(object)),
            command);
    }
}
