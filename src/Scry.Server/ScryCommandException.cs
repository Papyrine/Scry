namespace Scry;

/// <summary>
/// Thrown by a command handler to fail the command with a message the client is shown — "that name is
/// taken", "the order has shipped" — and, where what was wrong is about what the sender set, with the
/// errors saying which member each is about. Anything else a handler throws fails the command with a
/// fixed message, since an exception's text is written for a developer and may say things a caller must
/// not read.
/// </summary>
/// <remarks>
/// The message, and each error's, is cut to <see cref="MaxMessageLength"/> characters on its way to the
/// client, and the errors to the first <see cref="MaxErrors"/>. <see cref="ScryCommandErrors{TCommand}"/>
/// gathers errors naming members by expression and throws this with them.
/// </remarks>
public sealed class ScryCommandException(string message) :
    Exception(message)
{
    /// <summary>
    /// Fails the command with <paramref name="message"/>, and with <paramref name="errors"/>, each naming
    /// the payload member it is about, by the command class's own property name, where it is about one.
    /// </summary>
    public ScryCommandException(string message, IEnumerable<CommandError> errors) :
        this(message) =>
        Errors = [.. errors];

    /// <summary>The longest message a client is shown.</summary>
    public const int MaxMessageLength = 1024;

    /// <summary>The most errors a client is shown for one command.</summary>
    public const int MaxErrors = 100;

    /// <summary>What was wrong, error by error. Empty where the message says it all.</summary>
    public IReadOnlyList<CommandError> Errors { get; } = [];
}
