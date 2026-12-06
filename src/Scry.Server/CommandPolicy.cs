/// <summary>
/// What a command policy type declares about itself, and the typed calls used to ask it. Mirrors
/// <see cref="AttachmentPolicy"/>: <c>[Command(Policy = ...)]</c> takes a bare <see cref="Type"/> the
/// compiler cannot check, so the shape is read here and a wrong one refused at startup.
/// </summary>
static class CommandPolicy
{
    static ConcurrentDictionary<(Type Policy, Type Command), (Type? Rows, ICommandPolicyInvoker Invoker)> described = new();

    /// <summary>
    /// The type the policy's row interface filters, or null where it implements only the command-wide
    /// one. Throws where the policy does not implement <see cref="ICommandPolicy{TCommand}"/> for this
    /// command, or implements the row interface for more than one type.
    /// </summary>
    public static Type? RowsEntity(Type policy, Type command) =>
        Describe(policy, command).Rows;

    /// <summary>
    /// Whether the caller may send the command at all. The policy is resolved from the request's
    /// services where it was registered and constructed otherwise, exactly as a row policy is.
    /// </summary>
    public static bool Allow(Type policy, Type command, ScryPolicyContext context) =>
        Caller(policy, command, context).Allowed;

    /// <summary>
    /// Whether the caller may send the command at all, and the reason where it may not and the policy
    /// says one: an <see cref="ICommandReasons{TCommand}"/> does, a plain policy refuses with no reason.
    /// </summary>
    public static CallerDecision Caller(Type policy, Type command, ScryPolicyContext context) =>
        Describe(policy, command).Invoker.Caller(Instance(policy, context.Services), context);

    /// <summary>
    /// The reason the policy refuses this bound command, or null where it does not, or implements no
    /// <see cref="ICommandPayloadPolicy{TCommand}"/>. Asked only once there is a payload, so never by a
    /// query or the capabilities read.
    /// </summary>
    public static async ValueTask<string?> Payload(Type policy, Type command, object bound, ScryPolicyContext context, Cancel cancel)
    {
        if (!typeof(ICommandPayloadPolicy<>).MakeGenericType(command).IsAssignableFrom(policy))
        {
            return null;
        }

        return await Describe(policy, command).Invoker.Payload(Instance(policy, context.Services), bound, context, cancel);
    }

    /// <summary>
    /// The rows the caller may send the command against, as the policy's expression, or null where the
    /// policy has no row interface.
    /// </summary>
    public static LambdaExpression? Rows(Type policy, Type command, ScryPolicyContext context) =>
        RowsAndReasons(policy, command, context)?.Rows;

    /// <summary>
    /// The rows the caller may send the command against, and — where the policy is an
    /// <see cref="ICommandReasons{TCommand, TEntity}"/> — the reason for each row it may not: both from
    /// one call to the policy, so a rule that reads something per call reads it once. Null where the
    /// policy has no row interface.
    /// </summary>
    public static RowDecision? RowsAndReasons(Type policy, Type command, ScryPolicyContext context)
    {
        var invoker = Describe(policy, command).Invoker;
        if (!invoker.HasRows)
        {
            return null;
        }

        var instance = Instance(policy, context.Services);
        if (invoker.Explains)
        {
            var reasons = invoker.Reasons(instance, context) ??
                          throw new($"Command policy '{policy.Name}' answered RefuseRow with null. A row policy answers with the reason for each row the caller may not send '{command.Name}' against — `_ => null` for none.");
            return RefusalReasons.Decide(reasons, policy, command);
        }

        var rows = invoker.Rows(instance, context) ??
                   throw new($"Command policy '{policy.Name}' answered Rows with null. A row policy answers with the rows the caller may send '{command.Name}' against — `_ => true` for all of them.");
        return new(rows, null);
    }

    static object Instance(Type policy, IServiceProvider services) =>
        services.GetService(policy) ??
        Activator.CreateInstance(policy) ??
        throw new($"Could not create command policy '{policy.Name}'.");

    static (Type? Rows, ICommandPolicyInvoker Invoker) Describe(Type policy, Type command) =>
        described.GetOrAdd(
            (policy, command),
            key =>
            {
                var (type, commandType) = key;
                if (!typeof(ICommandPolicy<>).MakeGenericType(commandType).IsAssignableFrom(type) &&
                    !typeof(ICommandPayloadPolicy<>).MakeGenericType(commandType).IsAssignableFrom(type))
                {
                    throw new($"Command policy '{type.Name}' implements neither ICommandPolicy<{commandType.Name}> nor ICommandPayloadPolicy<{commandType.Name}>, so it decides nothing about '{commandType.Name}'.");
                }

                var rows = RowTypes(type, typeof(ICommandPolicy<,>), commandType);
                if (rows.Count > 1)
                {
                    throw new(
                        $"Command policy '{type.Name}' implements ICommandPolicy<{commandType.Name}, TEntity> for {string.Join(" and ", rows.Select(_ => _.Name))}, so which rows it decides is ambiguous. Write one policy type per command.");
                }

                if (rows is [var entity])
                {
                    var explains = RowTypes(type, typeof(ICommandReasons<,>), commandType).Count > 0;
                    return (entity, (ICommandPolicyInvoker) Activator.CreateInstance(typeof(CommandRowsPolicyInvoker<,>).MakeGenericType(commandType, entity), [explains])!);
                }

                return (null, (ICommandPolicyInvoker) Activator.CreateInstance(typeof(CommandPolicyInvoker<>).MakeGenericType(commandType))!);
            });

    static List<Type> RowTypes(Type policy, Type definition, Type command) =>
        policy.GetInterfaces()
            .Where(_ => _.IsGenericType &&
                        _.GetGenericTypeDefinition() == definition &&
                        _.GenericTypeArguments[0] == command)
            .Select(_ => _.GenericTypeArguments[1])
            .ToList();
}

/// <summary>
/// What a command policy said about the caller: whether it may send the command at all, and why not
/// where the policy gives a reason. <see cref="Reason"/> is null where the caller may, and where a plain
/// policy refused with none.
/// </summary>
readonly record struct CallerDecision(bool Allowed, string? Reason);

/// <summary>
/// What a command policy said about the rows: the condition a row must meet, and — from an
/// <see cref="ICommandReasons{TCommand, TEntity}"/> — the reason expression it was made from.
/// </summary>
sealed record RowDecision(LambdaExpression Rows, LambdaExpression? Reasons)
{
    /// <summary>
    /// The members of the row a reason shows the value of, as pieces of a joined reason: what makes a
    /// refusal one the disclosure audit records. Empty where every reason is fixed text.
    /// </summary>
    public IReadOnlyList<PropertyInfo> Reads { get; init; } = [];
}

/// <summary>
/// The typed calls that ask a command policy, reached through a class closed over the command (and the
/// row type) once rather than a <see cref="MethodInfo"/> invoked reflectively per call.
/// </summary>
interface ICommandPolicyInvoker
{
    bool HasRows { get; }

    /// <summary>Whether the row interface is an <see cref="ICommandReasons{TCommand, TEntity}"/>.</summary>
    bool Explains { get; }

    CallerDecision Caller(object policy, ScryPolicyContext context);

    LambdaExpression? Rows(object policy, ScryPolicyContext context);

    LambdaExpression? Reasons(object policy, ScryPolicyContext context);

    /// <summary>The reason the policy refuses this payload, or null where it does not, or implements no payload rule.</summary>
    ValueTask<string?> Payload(object policy, object command, ScryPolicyContext context, Cancel cancel);
}

sealed class CommandPolicyInvoker<TCommand> :
    ICommandPolicyInvoker
{
    public bool HasRows => false;

    public bool Explains => false;

    public CallerDecision Caller(object policy, ScryPolicyContext context) =>
        CommandCaller.Decide<TCommand>(policy, context);

    public LambdaExpression? Rows(object policy, ScryPolicyContext context) =>
        null;

    public LambdaExpression? Reasons(object policy, ScryPolicyContext context) =>
        null;

    public ValueTask<string?> Payload(object policy, object command, ScryPolicyContext context, Cancel cancel) =>
        CommandCaller.Payload<TCommand>(policy, command, context, cancel);
}

sealed class CommandRowsPolicyInvoker<TCommand, TEntity>(bool explains) :
    ICommandPolicyInvoker
{
    public bool HasRows => true;

    public bool Explains => explains;

    public CallerDecision Caller(object policy, ScryPolicyContext context) =>
        CommandCaller.Decide<TCommand>(policy, context);

    public LambdaExpression Rows(object policy, ScryPolicyContext context) =>
        ((ICommandPolicy<TCommand, TEntity>) policy).Rows(context);

    public LambdaExpression Reasons(object policy, ScryPolicyContext context) =>
        ((ICommandReasons<TCommand, TEntity>) policy).RefuseRow(context);

    public ValueTask<string?> Payload(object policy, object command, ScryPolicyContext context, Cancel cancel) =>
        CommandCaller.Payload<TCommand>(policy, command, context, cancel);
}

static class CommandCaller
{
    // A policy that says why is asked only that, since its Allow is the same rule answering null.
    public static CallerDecision Decide<TCommand>(object policy, ScryPolicyContext context)
    {
        if (policy is ICommandReasons<TCommand> reasons)
        {
            var reason = reasons.Refuse(context);
            return new(reason is null, reason);
        }

        // A policy with only a payload rule allows every caller here, and is asked once there is a payload.
        if (policy is not ICommandPolicy<TCommand> plain)
        {
            return new(true, null);
        }

        return new(plain.Allow(context), null);
    }

    public static ValueTask<string?> Payload<TCommand>(object policy, object command, ScryPolicyContext context, Cancel cancel)
    {
        if (policy is not ICommandPayloadPolicy<TCommand> payload)
        {
            return ValueTask.FromResult<string?>(null);
        }

        return payload.Refuse((TCommand) command, context, cancel);
    }
}
