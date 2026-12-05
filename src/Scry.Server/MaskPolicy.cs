/// <summary>
/// What a mask policy type declares about itself, and the typed call used to ask it. Mirrors
/// <see cref="AttachmentPolicy"/>: <c>[Masked]</c> takes a bare <see cref="Type"/> the compiler cannot
/// check, so the shape is read here and a wrong one refused at startup.
/// </summary>
static class MaskPolicy
{
    static ConcurrentDictionary<Type, IMaskInvoker> invokers = new();

    /// <summary>
    /// The type the policy decides <paramref name="owner"/>'s members against: the nearest of
    /// <paramref name="owner"/> and its bases that it implements <see cref="IMaskPolicy{TEntity}"/> for,
    /// or null where it implements none of them.
    /// </summary>
    public static Type? EntityFor(Type policy, Type owner)
    {
        for (var candidate = owner; candidate is not null; candidate = candidate.BaseType)
        {
            if (typeof(IMaskPolicy<>).MakeGenericType(candidate).IsAssignableFrom(policy))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The types a policy implements <see cref="IMaskPolicy{TEntity}"/> for, to name in a refusal.</summary>
    public static IEnumerable<Type> Entities(Type policy) =>
        policy.GetInterfaces()
            .Where(_ => _.IsGenericType &&
                        _.GetGenericTypeDefinition() == typeof(IMaskPolicy<>))
            .Select(_ => _.GenericTypeArguments[0]);

    /// <summary>
    /// Where the policy shows what it decides, for this call. The policy is resolved from the request's
    /// services where it was registered and constructed otherwise, exactly as a row policy is.
    /// </summary>
    public static LambdaExpression Visible(MaskRule rule, ScryPolicyContext context)
    {
        var (policy, entity) = rule;
        var instance = context.Services.GetService(policy) ??
                       Activator.CreateInstance(policy) ??
                       throw new($"Could not create mask policy '{policy.Name}'.");
        var invoker = invokers.GetOrAdd(entity, _ => (IMaskInvoker) Activator.CreateInstance(typeof(MaskInvoker<>).MakeGenericType(_))!);
        return invoker.Visible(instance, context) ??
               throw new($"Mask policy '{policy.Name}' answered Visible with null. A mask policy answers with the rows its members are shown on — `_ => false` to hide them on every row.");
    }
}

/// <summary>
/// A masked member's policy, and the type it is written against: the member's own declaring type or a
/// base of it, which the policy's condition is read against.
/// </summary>
readonly record struct MaskRule(Type Policy, Type Entity);

/// <summary>
/// The typed call that asks a mask policy: <see cref="IMaskPolicy{TEntity}.Visible"/>, reached through
/// a class closed over the entity once, as <see cref="AttachmentInvoker{T}"/> reaches an attachment
/// policy, rather than a <see cref="MethodInfo"/> invoked reflectively per call.
/// </summary>
interface IMaskInvoker
{
    LambdaExpression? Visible(object policy, ScryPolicyContext context);
}

sealed class MaskInvoker<TEntity> :
    IMaskInvoker
{
    public LambdaExpression? Visible(object policy, ScryPolicyContext context) =>
        ((IMaskPolicy<TEntity>) policy).Visible(context);
}
