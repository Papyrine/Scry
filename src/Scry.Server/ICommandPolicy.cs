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
/// Every reason is a string literal — <c>_ => _.Shipped ? "It has shipped" : null</c> — refused otherwise.
/// What chooses between them may read anything a row condition may; a reason built from the row's values
/// could read through no policy, and tell the caller about rows it may not see.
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
        return Expression.Lambda<Func<TEntity, bool>>(
            Expression.Equal(refuse.Body, Expression.Constant(null, typeof(string))),
            refuse.Parameters);
    }
}
// end-snippet
