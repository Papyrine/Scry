// ReSharper disable UnusedTypeParameter
namespace Scry;

/// <summary>
/// Decides whether a caller has a capability at all, and says why not: null where the caller has it, and
/// otherwise the reason the caller is shown — as the facade's <c>WhyNot{Capability}</c>, and as every
/// row's where the capability is targeted. Register with <c>[Capability(Policy = typeof(...))]</c> or
/// <see cref="ScryOptions.AddCapabilityPolicy{TCapability, TPolicy}"/>.
/// </summary>
/// <remarks>
/// Resolved from the request's services where it was registered and constructed otherwise, as a command
/// policy is, and asked once per call however many rows read it. The reason is host text, shown as
/// written, so it says nothing the caller may not be told.
/// </remarks>
// begin-snippet: capabilityPolicyInterface
public interface ICapabilityPolicy<TCapability>
{
    string? Refuse(ScryPolicyContext context);
}

/// <summary>
/// Decides, for a targeted capability, which rows of <typeparamref name="TEntity"/> the caller has it
/// for, and why not each of the others: an expression answering null for a row the caller has it for,
/// and the reason for one it does not. Run in the database, as the row's <c>Can{Capability}</c> and its
/// <c>WhyNot{Capability}</c>.
/// </summary>
/// <remarks>
/// <para>
/// Asked only where <see cref="ICapabilityPolicy{TCapability}.Refuse"/> answered null: a caller refused
/// outright is refused on every row, for that reason.
/// </para>
/// <para>
/// Every reason is a string literal — <c>_ => _.Inactive ? "It is deactivated" : null</c> — refused
/// otherwise, as a command's are. What chooses between them may read anything a row condition may; a
/// reason built from the row's values could read through no policy, and tell the caller about rows it
/// may not see.
/// </para>
/// </remarks>
public interface ICapabilityPolicy<TCapability, TEntity> :
    ICapabilityPolicy<TCapability>
{
    Expression<Func<TEntity, string?>> RefuseRow(ScryPolicyContext context);
}
// end-snippet
