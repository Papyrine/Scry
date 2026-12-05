namespace Scry;

/// <summary>
/// Declares something a caller may or may not do that is not a command: impersonating an access group,
/// opening a screen, seeing a report. The class names it, and nothing else of it is read. A client reads
/// whether the caller may, and why not, but sends nothing: whatever the capability allows is enforced
/// where it happens, as a command's handler enforces its own.
/// </summary>
/// <remarks>
/// <para>
/// An untargeted capability is about the caller alone, read through the generated facade's
/// <c>Can{Capability}</c> and <c>WhyNot{Capability}</c>. A targeted one names the queryable entity it is
/// about, and that entity's generated query model gains the same two members, decided row by row and
/// read like any other member. A capability and a command share one set of names.
/// </para>
/// <para>
/// Not inherited, as <see cref="CommandAttribute"/> is not.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CapabilityAttribute :
    Attribute
{
    /// <summary>An untargeted capability: one about the caller alone.</summary>
    public CapabilityAttribute()
    {
    }

    /// <summary>A capability decided row by row for <paramref name="target"/>, an opted-in queryable entity.</summary>
    public CapabilityAttribute(Type target) =>
        Target = target;

    /// <summary>The queryable entity the capability is decided for, or null for an untargeted one.</summary>
    public Type? Target { get; }

    /// <summary>
    /// Overrides the capability name exposed to clients — what <c>Can</c> and <c>WhyNot</c> are followed
    /// by. Defaults to the type name. Blank is treated as unset.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// The server-side policy deciding the capability. Must implement
    /// <c>ICapabilityPolicy&lt;TCapability&gt;</c>, and for a targeted capability may implement
    /// <c>ICapabilityPolicy&lt;TCapability, TEntity&gt;</c>. A host may attach one instead with
    /// <c>ScryOptions.AddCapabilityPolicy</c>; one with neither refuses to start. Client-irrelevant.
    /// </summary>
    public Type? Policy { get; set; }
}
