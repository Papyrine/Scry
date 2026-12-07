/// <summary>
/// The host's <see cref="ICommandTransaction"/> for one command handled in its request: begun before
/// the request's context is first resolved, and ended — committed, or disposed undone — before the
/// command is answered. Disposed once however many paths end it.
/// </summary>
sealed class CommandTransactionScope :
    IAsyncDisposable
{
    ICommandTransaction transaction;
    bool disposed;

    CommandTransactionScope(ICommandTransaction transaction) =>
        this.transaction = transaction;

    /// <summary>
    /// Begins the host's transaction where it has one, or answers null: commands handled on a scope of
    /// their own, and a host that asked for none, run in nothing of Scry's beginning.
    /// </summary>
    public static async Task<CommandTransactionScope?> Begin(ScryOptions options, IServiceProvider services, Cancel cancel)
    {
        if (options.CommandTransaction is not { } type)
        {
            return null;
        }

        // Constructed, never resolved: the container would dispose a scoped one at the end of the
        // request, after the answer it was meant to decide.
        var scope = new CommandTransactionScope((ICommandTransaction) ActivatorUtilities.CreateInstance(services, type));
        try
        {
            await scope.transaction.Begin(cancel);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }

        return scope;
    }

    public Task Commit(Cancel cancel) =>
        transaction.Commit(cancel);

    public ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return ValueTask.CompletedTask;
        }

        disposed = true;
        return transaction.DisposeAsync();
    }
}
