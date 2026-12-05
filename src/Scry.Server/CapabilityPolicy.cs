/// <summary>
/// What a capability policy type declares about itself, and the typed calls used to ask it. Mirrors
/// <see cref="CommandPolicy"/>: <c>[Capability(Policy = ...)]</c> takes a bare <see cref="Type"/> the
/// compiler cannot check, so the shape is read here and a wrong one refused at startup.
/// </summary>
static class CapabilityPolicy
{
    static ConcurrentDictionary<(Type Policy, Type Capability), (Type? Rows, ICapabilityPolicyInvoker Invoker)> described = new();

    /// <summary>
    /// The type the policy's row interface is written against, or null where it implements only the
    /// caller-wide one. Throws where the policy does not implement
    /// <see cref="ICapabilityPolicy{TCapability}"/> for this capability, or implements the row interface
    /// for more than one type.
    /// </summary>
    public static Type? RowsEntity(Type policy, Type capability) =>
        Describe(policy, capability).Rows;

    /// <summary>Whether the caller has the capability at all, and the reason where it does not.</summary>
    public static CallerDecision Caller(Type policy, Type capability, ScryPolicyContext context)
    {
        var reason = Describe(policy, capability).Invoker.Refuse(Instance(policy, context.Services), context);
        return new(reason is null, reason);
    }

    /// <summary>
    /// The rows the caller has the capability for, and the reason for each it does not, from one call to
    /// the policy. Null where the policy has no row interface.
    /// </summary>
    public static RowDecision? RowsAndReasons(Type policy, Type capability, ScryPolicyContext context)
    {
        var invoker = Describe(policy, capability).Invoker;
        if (!invoker.HasRows)
        {
            return null;
        }

        var reasons = invoker.RefuseRow(Instance(policy, context.Services), context) ??
                      throw new($"Capability policy '{policy.Name}' answered RefuseRow with null. A row policy answers with the reason for each row the caller does not have '{capability.Name}' for — `_ => null` for none.");
        RefusalReasons.Ensure(reasons, policy, capability, "Capability");
        return new(
            Expression.Lambda(
                Expression.Equal(reasons.Body, Expression.Constant(null, typeof(string))),
                reasons.Parameters),
            reasons);
    }

    static object Instance(Type policy, IServiceProvider services) =>
        services.GetService(policy) ??
        Activator.CreateInstance(policy) ??
        throw new($"Could not create capability policy '{policy.Name}'.");

    static (Type? Rows, ICapabilityPolicyInvoker Invoker) Describe(Type policy, Type capability) =>
        described.GetOrAdd(
            (policy, capability),
            key =>
            {
                var (type, capabilityType) = key;
                if (!typeof(ICapabilityPolicy<>).MakeGenericType(capabilityType).IsAssignableFrom(type))
                {
                    throw new($"Capability policy '{type.Name}' does not implement ICapabilityPolicy<{capabilityType.Name}>, so it decides nothing about '{capabilityType.Name}'.");
                }

                var rows = type.GetInterfaces()
                    .Where(_ => _.IsGenericType &&
                                _.GetGenericTypeDefinition() == typeof(ICapabilityPolicy<,>) &&
                                _.GenericTypeArguments[0] == capabilityType)
                    .Select(_ => _.GenericTypeArguments[1])
                    .ToList();
                if (rows.Count > 1)
                {
                    throw new($"Capability policy '{type.Name}' implements ICapabilityPolicy<{capabilityType.Name}, TEntity> for {string.Join(" and ", rows.Select(_ => _.Name))}, so which rows it decides is ambiguous. Write one policy type per capability.");
                }

                if (rows is [var entity])
                {
                    return (entity, (ICapabilityPolicyInvoker) Activator.CreateInstance(typeof(CapabilityRowsPolicyInvoker<,>).MakeGenericType(capabilityType, entity))!);
                }

                return (null, (ICapabilityPolicyInvoker) Activator.CreateInstance(typeof(CapabilityPolicyInvoker<>).MakeGenericType(capabilityType))!);
            });
}

/// <summary>
/// The typed calls that ask a capability policy, reached through a class closed over the capability (and
/// the row type) once rather than a <see cref="MethodInfo"/> invoked reflectively per call.
/// </summary>
interface ICapabilityPolicyInvoker
{
    bool HasRows { get; }

    string? Refuse(object policy, ScryPolicyContext context);

    LambdaExpression? RefuseRow(object policy, ScryPolicyContext context);
}

sealed class CapabilityPolicyInvoker<TCapability> :
    ICapabilityPolicyInvoker
{
    public bool HasRows => false;

    public string? Refuse(object policy, ScryPolicyContext context) =>
        ((ICapabilityPolicy<TCapability>) policy).Refuse(context);

    public LambdaExpression? RefuseRow(object policy, ScryPolicyContext context) =>
        null;
}

sealed class CapabilityRowsPolicyInvoker<TCapability, TEntity> :
    ICapabilityPolicyInvoker
{
    public bool HasRows => true;

    public string? Refuse(object policy, ScryPolicyContext context) =>
        ((ICapabilityPolicy<TCapability>) policy).Refuse(context);

    public LambdaExpression RefuseRow(object policy, ScryPolicyContext context) =>
        ((ICapabilityPolicy<TCapability, TEntity>) policy).RefuseRow(context);
}
