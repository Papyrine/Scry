namespace Scry;

/// <summary>
/// Attaches the server-side authorization check for a type's <see cref="AttachmentAttribute"/>
/// members. The check is consulted on every fetch, before the row is read. Client-irrelevant.
/// </summary>
/// <remarks>
/// A type carrying an attachment must have one, either here or through
/// <c>ScryOptions.AddAttachmentPolicy</c>; a server whose model exposes an attachment with no check
/// refuses to start. The check is not a substitute for a row policy — both apply, and the fetch reads
/// its row through the policy-filtered source, so a row a query could not return is not one an
/// attachment can be pulled from. Like a row policy, it is inherited: a subclass cannot shed the one
/// its base carries.
/// </remarks>
/// <typeparam name="TPolicy">
/// The check, an <c>IAttachmentPolicy&lt;T&gt;</c> for this type or one of its bases. The attribute
/// cannot constrain it, since that interface is the server's, so a type that is not one is refused at
/// startup.
/// </typeparam>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class AttachmentWithAttribute<TPolicy> :
    Attribute,
    IAttachmentWith
{
    Type IAttachmentWith.Policy => typeof(TPolicy);
}
