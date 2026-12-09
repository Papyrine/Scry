namespace Scry;

/// <summary>
/// An <see cref="IScryCommandStore"/> in this process's memory: the reference for what a store keeps,
/// and the one a server uses where it is given no other.
/// </summary>
/// <remarks>
/// Kept for as long as the process runs and no longer, and by this process alone. So it carries an
/// outcome between a caller's clients, and loses it to a restart; and a deployment of several nodes
/// needs a store they share. One instance handed to several processors is a store they share, which is
/// how a test stands two nodes up.
/// </remarks>
public sealed class ScryMemoryCommandStore :
    IScryCommandStore
{
    Lock gate = new();
    Dictionary<Guid, ScryStoredCommand> entries = [];
    long version;

    /// <summary>How many commands are kept.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel)
    {
        lock (gate)
        {
            if (entries.ContainsKey(command.Id))
            {
                return new(false);
            }

            entries[command.Id] = command with
            {
                // Copied: the bytes are the caller's until the call returns.
                Detail = command.Detail.ToArray(),
                Pending = false,
                Outcome = null,
                Finished = null,
                Acknowledged = null,
                Version = ++version
            };
            return new(true);
        }
    }

    /// <inheritdoc />
    public ValueTask<bool> MarkPending(Guid id, Cancel cancel)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry) ||
                entry.Finished is not null)
            {
                return new(false);
            }

            entries[id] = entry with
            {
                Pending = true,
                Version = ++version
            };
            return new(true);
        }
    }

    /// <inheritdoc />
    public ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(id, out var entry))
            {
                return new((ScryStoredCommand?) null);
            }

            if (entry.Finished is not null)
            {
                // The call that finished it, made again.
                if (entry.Outcome is { } kept &&
                    kept.Span.SequenceEqual(outcome.Span))
                {
                    return new(entry);
                }

                return new((ScryStoredCommand?) null);
            }

            var finished = entry with
            {
                Outcome = outcome.ToArray(),
                Finished = at,
                Version = ++version
            };
            entries[id] = finished;
            return new(finished);
        }
    }

    /// <inheritdoc />
    public ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel)
    {
        lock (gate)
        {
            if (entries.TryGetValue(id, out var entry) &&
                entry.Caller == caller)
            {
                return new(entry);
            }

            return new((ScryStoredCommand?) null);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel)
    {
        lock (gate)
        {
            return new(
                [
                    .. entries.Values
                        .Where(_ => _.Caller == caller &&
                                    _.Acknowledged is null)
                        .OrderBy(_ => _.Accepted)
                        .ThenBy(_ => _.Id)
                        .Take(limit)
                ]);
        }
    }

    /// <inheritdoc />
    public ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel)
    {
        lock (gate)
        {
            if (version is not { } since)
            {
                return new(new ScryCommandChanges([], this.version));
            }

            var changed = entries.Values
                .Where(_ => _.Version > since)
                .OrderBy(_ => _.Version)
                .Take(limit)
                .Select(_ => new ScryCommandChange(_.Id, _.Caller, _.State, _.Version))
                .ToList();

            // A full page may have more behind it: asked from its last entry, never past one unread.
            var next = this.version;
            if (changed.Count == limit)
            {
                next = changed[^1].Version;
            }

            return new(new ScryCommandChanges(changed, next));
        }
    }

    /// <inheritdoc />
    public ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel)
    {
        var marked = 0;
        lock (gate)
        {
            foreach (var id in ids)
            {
                if (!entries.TryGetValue(id, out var entry) ||
                    entry.Caller != caller ||
                    entry.Finished is null ||
                    entry.Acknowledged is not null)
                {
                    continue;
                }

                entries[id] = entry with
                {
                    Acknowledged = at,
                    Version = ++version
                };
                marked++;
            }
        }

        return new(marked);
    }

    /// <inheritdoc />
    public ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel)
    {
        var forgotten = 0;
        var abandoned = 0;
        List<Guid> overdue = [];
        lock (gate)
        {
            foreach (var entry in entries.Values.ToList())
            {
                if (entry.Finished is not { } finished)
                {
                    if (entry.Accepted < expiry.AcceptedBefore)
                    {
                        overdue.Add(entry.Id);
                    }

                    continue;
                }

                if (entry.Acknowledged is { } acknowledged)
                {
                    if (acknowledged < expiry.AcknowledgedBefore ||
                        finished < expiry.FinishedBefore)
                    {
                        entries.Remove(entry.Id);
                        forgotten++;
                    }

                    continue;
                }

                if (finished < expiry.FinishedBefore)
                {
                    entries.Remove(entry.Id);
                    abandoned++;
                }
            }

            // What one caller is still owed is bounded: past the limit their oldest go, which is the
            // server giving up on them a little early rather than keeping a caller's every outcome.
            foreach (var owed in entries.Values
                         .Where(_ => _ is {Finished: not null, Acknowledged: null})
                         .GroupBy(_ => _.Caller)
                         .Where(_ => _.Count() > expiry.MaxPerCaller)
                         .ToList())
            {
                foreach (var entry in owed
                             .OrderByDescending(_ => _.Finished)
                             .ThenByDescending(_ => _.Version)
                             .Skip(expiry.MaxPerCaller))
                {
                    entries.Remove(entry.Id);
                    abandoned++;
                }
            }
        }

        return new(new ScryCommandExpired(forgotten, abandoned, overdue));
    }
}
