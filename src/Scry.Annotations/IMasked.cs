/// <summary>
/// What the server reads off <see cref="Scry.MaskedAttribute"/> and
/// <see cref="Scry.MaskedAttribute{TPolicy}"/>, two unrelated attribute types to reflection, as one
/// mark: the policy the mark names, or null where it leaves the policy to the host.
/// </summary>
interface IMasked
{
    Type? Policy { get; }
}
