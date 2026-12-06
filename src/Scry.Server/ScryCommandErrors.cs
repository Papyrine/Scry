namespace Scry;

/// <summary>
/// The errors a command is answered with, gathered one at a time: each naming the payload member it is
/// about, where it is about one, so a form can put it beside that field. Filled by an
/// <see cref="ICommandValidator{TCommand}"/>, whose errors refuse the command before anything runs, or by
/// a handler, which fails the command with them through <see cref="ThrowIfAny"/>.
/// </summary>
/// <typeparam name="TCommand">The command the errors are about, whose members they name.</typeparam>
/// <remarks>
/// A member is named by an expression rather than a string, so a rename in the model is a compile error
/// here. The server checks each again as it answers: an error naming a property the sender cannot set — one
/// behind <c>[CommandIgnore]</c>, or one that is not public and writable — is a mistake in the server, and
/// fails the command with the fixed message rather than telling the sender about a member it never saw.
/// </remarks>
public sealed class ScryCommandErrors<TCommand>
{
    List<CommandError> errors = [];

    /// <summary>The errors added so far, in the order they were added.</summary>
    public IReadOnlyList<CommandError> Errors => errors;

    /// <summary>Whether any error has been added.</summary>
    public bool HasErrors => errors.Count > 0;

    /// <summary>Adds an error about the command as a whole, shown above every field.</summary>
    public void Add(string message) =>
        errors.Add(new(message));

    /// <summary>Adds an error about one payload member: <c>errors.Add(_ => _.Name, "That name is taken.")</c>.</summary>
    public void Add(Expression<Func<TCommand, object?>> member, string message) =>
        errors.Add(
            new(message)
            {
                Member = NameOf(member)
            });

    /// <summary>
    /// Adds an error about one element of a list member, counted from zero:
    /// <c>errors.Add(_ => _.Days, 2, "That day is a Sunday.")</c>.
    /// </summary>
    public void Add(Expression<Func<TCommand, object?>> member, int index, string message)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        errors.Add(
            new(message)
            {
                Member = NameOf(member),
                Index = index
            });
    }

    /// <summary>
    /// Fails the command with the errors added, where there are any: a <see cref="ScryCommandException"/>
    /// carrying them, whose message is <paramref name="message"/>, or else the errors' own, one after
    /// another. Returns where there are none.
    /// </summary>
    public void ThrowIfAny(string? message = null)
    {
        if (errors.Count == 0)
        {
            return;
        }

        throw new ScryCommandException(message ?? CommandErrors.Joined(errors), errors);
    }

    static string NameOf(Expression<Func<TCommand, object?>> member)
    {
        var body = member.Body;
        if (body is UnaryExpression {NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked} convert)
        {
            body = convert.Operand;
        }

        if (body is MemberExpression {Member: PropertyInfo property} access &&
            access.Expression == member.Parameters[0])
        {
            return property.Name;
        }

        throw new ArgumentException($"An error names a property of '{typeof(TCommand).Name}' directly, as _ => _.Name, and '{member}' names none.", nameof(member));
    }
}
