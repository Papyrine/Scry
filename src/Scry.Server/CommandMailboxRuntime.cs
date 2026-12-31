/// <summary>
/// The command mailbox as one processor runs it: the store it keeps commands in, and — while anything
/// on this node is waiting to hear how a command ended — the loop that asks the store what the other
/// nodes changed.
/// </summary>
/// <remarks>
/// <para>
/// A node hears of a change in two ways. One it makes itself is told to whoever is waiting here at
/// once (<see cref="Signal"/>). One another node makes is found by the loop, which reads the store's
/// changes in the order they were made. The loop hears this node's own changes too, a second time,
/// which costs a read and changes nothing: what is told is where an entry stands, not what happened
/// to it, so telling it twice tells the same thing.
/// </para>
/// <para>
/// The loop runs only while something holds it: a kept command in flight here, a client reading its
/// caller's mailbox, a request waiting on a command another node accepted. An idle node asks nothing.
/// </para>
/// </remarks>
sealed class CommandMailboxRuntime(ScryCommandMailboxOptions settings)
{
    // How many changes one read of the store takes. A page that comes back full is followed at once.
    const int page = 500;

    // How long whoever needs the loop to know where the store stands waits for it to find out.
    static TimeSpan ready = TimeSpan.FromSeconds(15);

    Lock gate = new();
    IScryCommandStore? store;
    IServiceScopeFactory? scopes;
    Dictionary<string, List<Listener>> readers = new(StringComparer.Ordinal);
    Dictionary<Guid, List<Listener>> waiters = [];
    int holds;
    Watch? watching;

    public ScryCommandMailboxOptions Settings => settings;

    // Whole microseconds, the finest time a store is asked to keep, since PostgreSQL keeps no finer:
    // an entry read back then carries the very time it was written with, which is how TakeBack tells
    // the entry it offered from the same id sent again.
    public DateTimeOffset Now
    {
        get
        {
            var now = settings.Clock.GetUtcNow();
            return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        }
    }

    /// <summary>
    /// What the processor does about a change the loop found: lands a command in flight here that
    /// another node finished. Whoever is waiting is told after it returns.
    /// </summary>
    public Func<ScryCommandChange, ValueTask>? Changed { get; set; }

    public void Attach(IServiceProvider services) =>
        Store(services);

    // Taken from the host's services where AddScry put it there, which is what makes the container
    // the one that disposes it. A processor made by hand has no such registration and makes its own,
    // once.
    public IScryCommandStore Store(IServiceProvider? services)
    {
        if (services is not null)
        {
            // The factory is the container's own, good for as long as the host runs: what a command
            // finished long after its request, or on a node that never saw it, is audited from.
            scopes ??= services.GetService<IServiceScopeFactory>();
        }

        if (store is { } attached)
        {
            return attached;
        }

        var registered = services?.GetService<IScryCommandStore>();
        lock (gate)
        {
            return store ??= registered ?? settings.Build(services ?? EmptyServiceProvider.Instance);
        }
    }

    /// <summary>Where a scope is made from to audit a command's end: the given services, or the host's as last seen.</summary>
    public IServiceScopeFactory? Scopes(IServiceProvider? services) =>
        services?.GetService<IServiceScopeFactory>() ?? scopes;

    /// <summary>Keeps the loop running until the answer is disposed.</summary>
    public IDisposable Hold()
    {
        lock (gate)
        {
            holds++;
            watching ??= Start();
        }

        return new Held(this);
    }

    /// <summary>
    /// Completes once the loop knows where the store stood, so that whatever is read from the store
    /// after this cannot change without the loop finding it. Asked while holding the loop.
    /// </summary>
    public Task Watching(Cancel cancel)
    {
        Watch current;
        lock (gate)
        {
            current = watching ??= Start();
        }

        // Bounded: a store that does not answer fails whoever is asking, who can ask again, rather
        // than holding them for as long as it is down.
        return current.Ready.Task.WaitAsync(ready, cancel);
    }

    /// <summary>
    /// Joins the clients reading <paramref name="caller"/>'s mailbox on this node, or refuses one more
    /// than a caller may have.
    /// </summary>
    public Listener Read(string caller)
    {
        lock (gate)
        {
            if (!readers.TryGetValue(caller, out var reading))
            {
                readers[caller] = reading = [];
            }

            if (reading.Count >= settings.MaxReadersPerCaller)
            {
                throw new ScryCommandLimitException(
                    "This caller has as many clients reading its mailbox as it is allowed. Close one, or read again shortly.",
                    perCaller: true);
            }

            var listener = new Listener(_ => Leave(readers, caller, _));
            reading.Add(listener);
            holds++;
            watching ??= Start();
            CommandRecorder.MailboxReaders(1);
            return listener;
        }
    }

    /// <summary>Waits on one command that is not in flight on this node.</summary>
    public Listener Await(Guid id)
    {
        lock (gate)
        {
            if (!waiters.TryGetValue(id, out var waiting))
            {
                waiters[id] = waiting = [];
            }

            var listener = new Listener(_ => Leave(waiters, id, _));
            waiting.Add(listener);
            holds++;
            watching ??= Start();
            return listener;
        }
    }

    void Leave<TKey>(Dictionary<TKey, List<Listener>> listening, TKey key, Listener listener)
        where TKey : notnull
    {
        lock (gate)
        {
            if (!listening.TryGetValue(key, out var listeners) ||
                !listeners.Remove(listener))
            {
                return;
            }

            if (listeners.Count == 0)
            {
                listening.Remove(key);
            }

            holds--;
            if (ReferenceEquals(listening, readers))
            {
                CommandRecorder.MailboxReaders(-1);
            }
        }
    }

    /// <summary>Tells whoever is waiting on this node that an entry changed.</summary>
    public void Signal(Guid id, string caller)
    {
        lock (gate)
        {
            if (readers.TryGetValue(caller, out var reading))
            {
                foreach (var listener in reading)
                {
                    listener.Tell(id);
                }
            }

            if (waiters.TryGetValue(id, out var waiting))
            {
                foreach (var listener in waiting)
                {
                    listener.Tell(id);
                }
            }
        }
    }

    // Called under the gate.
    Watch Start()
    {
        var watch = new Watch();
        _ = Poll(watch);
        return watch;
    }

    async Task Poll(Watch watch)
    {
        long? cursor = null;
        while (true)
        {
            try
            {
                var changes = await Store(null).ChangesSince(cursor, page, Cancel.None);
                cursor = changes.Version;
                watch.Ready.TrySetResult();
                foreach (var change in changes.Changes)
                {
                    await Deliver(change);
                }

                // A store may answer past the page to finish the version it stopped in.
                if (changes.Changes.Count >= page)
                {
                    continue;
                }
            }
            catch (Exception exception)
            {
                // Asked again at the next turn, from where it had read to: nothing is skipped, and
                // whoever is waiting hears late rather than never.
                CommandRecorder.StoreFailed("changes", exception);
            }

            lock (gate)
            {
                if (holds == 0)
                {
                    // Nothing here is waiting on anything. Whoever next does starts a loop of its
                    // own, which reads where the store stands afresh.
                    watching = null;
                    return;
                }
            }

            await Task.Delay(settings.PollInterval);
        }
    }

    async ValueTask Deliver(ScryCommandChange change)
    {
        try
        {
            if (Changed is { } changed)
            {
                await changed(change);
            }
        }
        catch (Exception exception)
        {
            CommandRecorder.StoreFailed("land", exception);
        }

        Signal(change.Id, change.Caller);
    }

    sealed class Watch
    {
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    sealed class Held(CommandMailboxRuntime runtime) :
        IDisposable
    {
        int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
            {
                return;
            }

            lock (runtime.gate)
            {
                runtime.holds--;
            }
        }
    }

    /// <summary>One thing on this node waiting to hear of changes: told the ids, in no order that matters.</summary>
    public sealed class Listener(Action<Listener> leave) :
        IDisposable
    {
        Channel<Guid> told = Channel.CreateUnbounded<Guid>(
            new()
            {
                SingleReader = true
            });

        int left;

        public void Tell(Guid id) =>
            told.Writer.TryWrite(id);

        /// <summary>
        /// The ids told since the last call, waiting for the first of them for as long as
        /// <paramref name="within"/> allows — for ever where it is null. Empty where the wait ran out.
        /// </summary>
        public async ValueTask<HashSet<Guid>> Next(TimeSpan? within, Cancel cancel)
        {
            if (within is not { } wait)
            {
                await told.Reader.WaitToReadAsync(cancel);
            }
            else if (wait > TimeSpan.Zero)
            {
                using var timeout = CancelSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(wait);
                try
                {
                    await told.Reader.WaitToReadAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                    when (!cancel.IsCancellationRequested)
                {
                    // The wait ran out: answered with whatever has been told, which may be nothing.
                }
            }

            HashSet<Guid> ids = [];
            while (told.Reader.TryRead(out var id))
            {
                ids.Add(id);
            }

            return ids;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref left, 1) == 0)
            {
                leave(this);
            }
        }
    }
}
