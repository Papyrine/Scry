namespace Scry;

/// <summary>
/// Says what is wrong with a command's payload, member by member, before anything runs: the place for
/// rules a person typing into a form can break — a date in the past, a name already taken — that the
/// command class's DataAnnotations cannot say. Register with
/// <see cref="ScryOptions.AddCommandValidator{TCommand, TValidator}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Asked last, once the caller is allowed, the payload bound and checked against its DataAnnotations,
/// the target found, and the payload policy satisfied: so it never tells a caller about a row or a
/// payload it was refused, and a command carried over a bus is validated where it was sent. Every
/// validator registered for the command is asked, in the order registered, so the sender hears every
/// error at once. Any error refuses the command, as <see cref="ScryErrorCode.InvalidPayload"/> carrying
/// the errors, and nothing is accepted.
/// </para>
/// <para>
/// Resolved from the request's services where it was registered, and constructed otherwise. Asynchronous,
/// since a rule may read the database through <see cref="ScryPolicyContext.Db"/>.
/// </para>
/// </remarks>
// begin-snippet: commandValidatorInterface
public interface ICommandValidator<TCommand>
{
    ValueTask Validate(TCommand command, ScryCommandErrors<TCommand> errors, ScryPolicyContext context, Cancel cancel);
}
// end-snippet
