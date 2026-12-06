namespace Scry;

/// <summary>
/// Thrown where a targeted command's row is one the caller can read, and the command's
/// <see cref="ICommandReasons{TCommand, TEntity}"/> refuses it: the message is the reason the policy
/// gave, which the caller is shown. Answered <c>409</c>.
/// </summary>
/// <remarks>
/// Only a row the caller can read is answered this way. One the target's row policies hide is answered
/// as <see cref="ScryCommandNotFoundException"/>, as a row that does not exist is, so saying why tells
/// the caller nothing about a row it may not see.
/// </remarks>
public sealed class ScryCommandRefusedException(string reason) :
    Exception(reason)
{
    // The record of the refusal, where its reason showed values of the row and the disclosure audit
    // is on: committed before this is thrown, and released once the refusal has been audited.
    internal DisclosureCapture? Disclosure { get; init; }
}
