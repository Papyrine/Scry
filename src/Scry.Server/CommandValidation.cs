/// <summary>
/// Asks a command's validators about its bound payload, through a typed call made once per command
/// class: <see cref="ICommandValidator{TCommand}"/> is generic over the command, which the processor
/// holds only as an object.
/// </summary>
static class CommandValidation
{
    static ConcurrentDictionary<Type, ICommandValidatorInvoker> invokers = new();

    /// <summary>
    /// The errors every validator of the command found, as they are sent, or null where they found none.
    /// </summary>
    public static async ValueTask<IReadOnlyList<CommandError>?> Run(CommandMeta meta, object command, ScryPolicyContext context, Cancel cancel)
    {
        var invoker = invokers.GetOrAdd(
            meta.ClrType,
            _ => (ICommandValidatorInvoker) Activator.CreateInstance(typeof(CommandValidatorInvoker<>).MakeGenericType(_))!);
        var validators = meta.Validators.Select(_ => Instance(_, context.Services)).ToList();
        var errors = await invoker.Validate(validators, command, context, cancel);
        return CommandErrors.Checked(meta, errors, $"A validator of '{meta.Name}'");
    }

    static object Instance(Type validator, IServiceProvider services) =>
        services.GetService(validator) ??
        Activator.CreateInstance(validator) ??
        throw new($"Could not create command validator '{validator.Name}'.");
}

interface ICommandValidatorInvoker
{
    ValueTask<IReadOnlyList<CommandError>> Validate(IReadOnlyList<object> validators, object command, ScryPolicyContext context, Cancel cancel);
}

sealed class CommandValidatorInvoker<TCommand> :
    ICommandValidatorInvoker
{
    public async ValueTask<IReadOnlyList<CommandError>> Validate(IReadOnlyList<object> validators, object command, ScryPolicyContext context, Cancel cancel)
    {
        var errors = new ScryCommandErrors<TCommand>();
        foreach (var validator in validators)
        {
            await ((ICommandValidator<TCommand>) validator).Validate((TCommand) command, errors, context, cancel);
        }

        return errors.Errors;
    }
}
