// ReSharper disable UnusedTypeParameter
namespace Scry;

/// <summary>
/// Decides whether a caller may send a command at all. Asked on every command before anything is read,
/// and on every query projecting the command's capability, so a caller it refuses has every
/// <c>Can{Command}</c> read as false. Register with <c>[Command(Policy = typeof(...))]</c> or
/// <see cref="ScryOptions.AddCommandPolicy{TCommand, TPolicy}"/>.
/// </summary>
/// <remarks>
/// Resolved from the request's services where it was registered and constructed otherwise, as a row
/// policy is. Identity comes from the authenticated principal reached through
/// <see cref="ScryPolicyContext.Services"/>, never from a header, which the client chooses.
/// </remarks>
// begin-snippet: commandPolicyInterface
public interface ICommandPolicy<TCommand>
{
    bool Allow(ScryPolicyContext context);
}

/// <summary>
/// Decides, for a targeted command, which rows of <typeparamref name="TEntity"/> a caller may send it
/// against — as an expression, so it runs in the database: as the check a command's row has to pass,
/// and as the <c>Can{Command}</c> member a query reads per row.
/// </summary>
/// <remarks>
/// Composed with the target's own row policies rather than instead of them: a row the caller cannot
/// read is not one they can send a command against, whatever this answers.
/// </remarks>
public interface ICommandPolicy<TCommand, TEntity> :
    ICommandPolicy<TCommand>
{
    Expression<Func<TEntity, bool>> Rows(ScryPolicyContext context);
}
// end-snippet

/// <summary>
/// Decides whether a caller may send a command at all, and says why not: null where the caller may, and
/// otherwise the reason the caller is shown — on the command's refusal, as the facade's
/// <c>WhyNot{Command}</c>, and as every row's. Register it as any command policy is.
/// </summary>
/// <remarks>
/// <see cref="ICommandPolicy{TCommand}.Allow"/> is this answering null, and is never asked on its own:
/// the rule is written once. The reason is host text, shown as written, so it says nothing the caller
/// may not be told.
/// </remarks>
// begin-snippet: commandReasonsInterface
public interface ICommandReasons<TCommand> :
    ICommandPolicy<TCommand>
{
    string? Refuse(ScryPolicyContext context);

    bool ICommandPolicy<TCommand>.Allow(ScryPolicyContext context) =>
        Refuse(context) is null;
}

/// <summary>
/// Decides, for a targeted command, which rows of <typeparamref name="TEntity"/> a caller may send it
/// against, and why not each of the others: an expression answering null for a row the caller may send
/// it against, and the reason for one it may not. Run in the database, as the check a command's row has
/// to pass, as the row's <c>Can{Command}</c>, and as its <c>WhyNot{Command}</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ICommandPolicy{TCommand, TEntity}.Rows"/> is this answering null, and is never asked on its
/// own. A reason is told only about a row the caller can read: one the target's own row policies hide is
/// answered exactly as a row that does not exist, whatever this says.
/// </para>
/// <para>
/// A reason is made of string literals and values the policy worked out first, chosen between with
/// <c>?:</c>, joined with <c>+</c>, or listed with <see cref="ScryReasons.List"/>; and, as a piece of a
/// joined reason, a string member of the row — <c>_ => _.Shipped ? "'" + _.Name + "' has shipped" : null</c>.
/// Anything else is refused. What chooses between them may read anything a row condition may. A member
/// a reason shows is read as a query of it would be — allow-listed, under its mask, and recorded by the
/// disclosure audit — and only off the row itself, since a navigation could reach rows the caller may
/// not see.
/// </para>
/// </remarks>
public interface ICommandReasons<TCommand, TEntity> :
    ICommandReasons<TCommand>,
    ICommandPolicy<TCommand, TEntity>
{
    Expression<Func<TEntity, string?>> RefuseRow(ScryPolicyContext context);

    Expression<Func<TEntity, bool>> ICommandPolicy<TCommand, TEntity>.Rows(ScryPolicyContext context)
    {
        var refuse = RefuseRow(context);
        return Expression.Lambda<Func<TEntity, bool>>(RefusalReasons.Absent(refuse.Body), refuse.Parameters);
    }
}
// end-snippet

/// <summary>
/// Decides, from what the command carries, whether the caller may send it: null where they may, and
/// otherwise the reason they are shown, as a 403. Register it as any command policy is; one policy type
/// may implement this beside <see cref="ICommandPolicy{TCommand}"/> or <see cref="ICommandReasons{TCommand}"/>,
/// or on its own.
/// </summary>
/// <remarks>
/// Asked on every command sent, at the server the caller reached, with the caller's identity to hand:
/// after the payload is bound and the target is found and allowed, and before the command is accepted.
/// So it sees only a target the caller may act on, and a refusal means nothing ran — on a message bus
/// too, where the handler runs somewhere the caller's identity is not. Never asked by a query: a
/// <c>Can{Command}</c> cannot know a payload, so this is what it cannot say. Asynchronous, as it may read
/// the database through <see cref="ScryPolicyContext.Db"/>, unlike the rules a query composes. The
/// command is the server's own instance, as the handler will be given it; a policy reads it and does
/// not change it.
/// </remarks>
// begin-snippet: commandPayloadPolicyInterface
public interface ICommandPayloadPolicy<TCommand>
{
    ValueTask<string?> Refuse(TCommand command, ScryPolicyContext context, Cancel cancel);
}
// end-snippet
