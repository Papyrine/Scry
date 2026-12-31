namespace Scry;

/// <summary>
/// Marks a member whose value the server shows only to the callers, and on the rows, its mask policy
/// allows. Elsewhere the member reads as null — a navigation as no row, a collection as no elements —
/// wherever a query reads it: returned, filtered, ordered, grouped or folded into an aggregate.
/// </summary>
/// <remarks>
/// <para>
/// This form leaves the policy to the host, which attaches one with <c>ScryOptions.AddMaskPolicy</c>;
/// <see cref="MaskedAttribute{TPolicy}"/> names one in the model. A marked member with no policy is
/// refused at startup rather than shown or hidden by default.
/// </para>
/// <para>
/// The marking is on the model rather than in the host because it changes what a client is generated
/// with: a member that is never null is generated as its nullable, for the null it reads as where it is
/// masked. For a value type — an <c>int</c>, a <c>Guid</c> — that is another type, so marking one moves
/// the <see href="/docs/schema-versioning.md">schema stamp</see>. For a <c>string</c> or a
/// <c>byte[]</c> it is an annotation, and the stamp stays as it was; a navigation and a collection could
/// already say there was nothing, and are generated as they were.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MaskedAttribute :
    Attribute,
    IMasked
{
    Type? IMasked.Policy => null;
}

/// <summary>
/// Marks a member as <see cref="MaskedAttribute"/> does, naming the mask policy that decides where it
/// is shown. A policy the host attaches with <c>ScryOptions.AddMaskPolicy</c> replaces it.
/// </summary>
/// <typeparam name="TPolicy">
/// The policy, an <c>IMaskPolicy&lt;TEntity&gt;</c> for the type declaring the member or one of its
/// bases. The attribute cannot constrain it, since that interface is the server's, so a type that is
/// not one is refused at startup.
/// </typeparam>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MaskedAttribute<TPolicy> :
    Attribute,
    IMasked
{
    Type IMasked.Policy => typeof(TPolicy);
}
