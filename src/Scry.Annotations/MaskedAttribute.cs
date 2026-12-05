namespace Scry;

/// <summary>
/// Marks a member whose value the server shows only to the callers, and on the rows, its mask policy
/// allows. Elsewhere the member reads as null — a navigation as no row, a collection as no elements —
/// wherever a query reads it: returned, filtered, ordered, grouped or folded into an aggregate.
/// </summary>
/// <remarks>
/// <para>
/// The policy is <paramref name="policy"/>, an <c>IMaskPolicy&lt;TEntity&gt;</c> for the type declaring
/// the member, or one attached by the host with <c>ScryOptions.AddMaskPolicy</c>, which replaces it. A
/// marked member with no policy is refused at startup rather than shown or hidden by default.
/// </para>
/// <para>
/// The marking is on the model rather than in the host because it changes what a client is generated
/// with: a member of a value type that is never null — an <c>int</c>, a <c>Guid</c> — is generated as
/// its nullable, to hold the null it reads as where it is masked. So marking one moves the
/// <see href="/docs/schema-versioning.md">schema stamp</see>; a reference, a navigation and a
/// collection could already say there was nothing, and are generated as they were.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
public sealed class MaskedAttribute(Type? policy = null) :
    Attribute
{
    /// <summary>The mask policy deciding where the member is shown, or null where the host attaches one.</summary>
    public Type? Policy { get; } = policy;
}
