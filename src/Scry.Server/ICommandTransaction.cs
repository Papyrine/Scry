namespace Scry;

/// <summary>
/// The unit of work a command runs inside: begun before the context of the request that sent it
/// is first resolved, committed once the handler has returned and its changes are saved, and disposed
/// before the command is answered. Disposed without a commit, it undoes what it began. Attach with
/// <see cref="ScryOptions.UseCommandTransaction{TTransaction}"/>.
/// </summary>
/// <remarks>
/// <para>
/// What it holds is the host's: a transaction on the context, a message session whose sends commit
/// with the data, or both. Everything the command does in its request is inside it — its policies,
/// the read of its target, the handler and the save — so a command answered as completed is one whose
/// changes are kept, and one that failed, or whose caller left, kept nothing.
/// </para>
/// <para>
/// Constructed for each command, its constructor's arguments taken from the request's services, and
/// never resolved from the container: Scry alone disposes it, at the moment the answer depends on,
/// rather than the container at the end of the request. So take the context it needs by constructor
/// only where nothing has to happen before the context is built; a session the context must be built
/// on is opened in <see cref="Begin"/>, and the context resolved after it.
/// </para>
/// <para>
/// A command a dispatcher claims is committed once it has been handed on, so a dispatcher that sends
/// through what this began sends nothing unless it commits.
/// </para>
/// <para>
/// <see cref="Commit"/> is handed a token that is never cancelled. Once a handler has finished, the
/// caller leaving does not stop what it did from being kept: a commit cancelled as it lands may have
/// landed, and the command would be reported failed over changes that stayed.
/// </para>
/// </remarks>
// begin-snippet: commandTransactionInterface
public interface ICommandTransaction :
    IAsyncDisposable
{
    Task Begin(Cancel cancel);

    Task Commit(Cancel cancel);
}
// end-snippet
