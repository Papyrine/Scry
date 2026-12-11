namespace Scry;

/// <summary>
/// An <see cref="IScryCommandStore"/> in PostgreSQL: one table every node of a deployment reads, so a
/// command accepted by one is finished by whichever hears how it ended, and its outcome is there for
/// its caller after any of them restarts.
/// </summary>
/// <remarks>
/// <para>
/// Every call is one statement on a connection of its own, and each race the store has to decide is
/// decided by that statement: an id is accepted once by the table's key, and a command finishes once
/// because the update that finishes it only matches a row not yet finished.
/// </para>
/// <para>
/// Its connections never join an ambient transaction. A command is written here before it is handed
/// on and must stay written whatever becomes of the host's own work, since by then a bus may have it.
/// </para>
/// <para>
/// Each change is stamped with the id of the transaction that made it, and changes are read in that
/// order, never at or past the oldest transaction still open that has written anything. That is what
/// keeps a change that commits late from being skipped. PostgreSQL numbers transactions across the
/// whole server, so a writing transaction that any application leaves open for a long time, in any
/// database on the server, delays what other nodes hear of. Nothing is lost by it. The rows one
/// statement changes share its transaction's id, and are read together.
/// </para>
/// <para>PostgreSQL 13 and later: the store's versions are its <c>xid8</c> transaction ids.</para>
/// </remarks>
public sealed class ScryPostgreSqlCommandStore :
    IScryCommandStore
{
    const string columns = "id, caller, accepted, detail, pending, outcome, finished, acknowledged, version::text::bigint";

    ScryPostgreSqlCommandOptions options;
    string connectionString;
    string table;
    SemaphoreSlim creating = new(1, 1);
    volatile bool created;

    /// <summary>A store over the database and schema <paramref name="options"/> names.</summary>
    public ScryPostgreSqlCommandStore(ScryPostgreSqlCommandOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new ArgumentException($"{nameof(ScryPostgreSqlCommandOptions)}.{nameof(options.ConnectionString)} names the database the command mailbox is kept in, and is empty.");
        }

        if (options.Schema.Length is 0 or > 63 ||
            options.Schema.Any(_ => !char.IsAsciiLetterOrDigit(_) && _ != '_'))
        {
            throw new ArgumentException($"{nameof(ScryPostgreSqlCommandOptions)}.{nameof(options.Schema)} '{options.Schema}' is not a name of at most 63 letters, digits and underscores.");
        }

        if (options.CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScryPostgreSqlCommandOptions)}.{nameof(options.CommandTimeout)} is how long a statement may take, and has to be more than zero.");
        }

        this.options = options;
        connectionString = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            // Never part of whatever transaction the caller is in: see the remarks.
            Enlist = false
        }.ConnectionString;
        table = $"\"{options.Schema}\".commands";
        created = !options.CreateTables;
    }

    /// <summary>
    /// The statements that make the store's schema and table, guarded so that running them again
    /// changes nothing. What a deployment that creates its own objects runs, with
    /// <see cref="ScryPostgreSqlCommandOptions.CreateTables"/> off. Run them in one transaction: the
    /// lock that keeps two nodes from creating the table at once is held until it ends.
    /// </summary>
    public string Script =>
        $"""
         SELECT pg_advisory_xact_lock(hashtextextended('Scry.Commands.Schema', 0));
         CREATE SCHEMA IF NOT EXISTS "{options.Schema}";
         CREATE TABLE IF NOT EXISTS {table}
         (
             id uuid NOT NULL PRIMARY KEY,
             caller text COLLATE "C" NOT NULL,
             accepted timestamptz NOT NULL,
             detail bytea NOT NULL,
             pending boolean NOT NULL,
             outcome bytea NULL,
             finished timestamptz NULL,
             acknowledged timestamptz NULL,
             version xid8 NOT NULL DEFAULT pg_current_xact_id()
         );
         CREATE INDEX IF NOT EXISTS commands_version ON {table} (version);
         CREATE INDEX IF NOT EXISTS commands_caller ON {table} (caller, accepted) WHERE acknowledged IS NULL;
         CREATE INDEX IF NOT EXISTS commands_finished ON {table} (finished) INCLUDE (caller, acknowledged, accepted);
         """;

    /// <summary>
    /// Makes whatever of the schema and its table is missing. Done on first use where
    /// <see cref="ScryPostgreSqlCommandOptions.CreateTables"/> is on; called at startup, it moves a
    /// role that may not create anything from the first command to the deployment.
    /// </summary>
    public async Task EnsureCreatedAsync(Cancel cancel = default)
    {
        await using var connection = await Open(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await using (var command = Command(connection, Script))
        {
            // Not a command's wait: this is DDL behind a lock another node may be holding.
            command.CommandTimeout = 120;
            await command.ExecuteNonQueryAsync(cancel);
        }

        await transaction.CommitAsync(cancel);
        created = true;
    }

    /// <inheritdoc />
    public async ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        // The key decides: a second id inserts nothing, and that is the whole answer.
        await using var insert = Command(
            connection,
            $"INSERT INTO {table} (id, caller, accepted, detail, pending) VALUES (@id, @caller, @accepted, @detail, false) ON CONFLICT (id) DO NOTHING;");
        Id(insert, command.Id);
        Caller(insert, command.Caller);
        At(insert, "accepted", command.Accepted);
        Bytes(insert, "detail", command.Detail);
        return await insert.ExecuteNonQueryAsync(cancel) == 1;
    }

    /// <inheritdoc />
    public async ValueTask<bool> MarkPending(Guid id, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var update = Command(
            connection,
            $"UPDATE {table} SET pending = true, version = pg_current_xact_id() WHERE id = @id AND finished IS NULL;");
        Id(update, id);
        return await update.ExecuteNonQueryAsync(cancel) == 1;
    }

    /// <inheritdoc />
    public async ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel)
    {
        await using var connection = await Ready(cancel);

        // The second arm of the condition is the call that finished it, made again: it writes what is
        // there already, and is answered as it was the first time. Two finishes at once: the second
        // waits on the first's row lock, and is then held to the row as the first left it.
        await using var update = Command(
            connection,
            $"""
             UPDATE {table}
             SET outcome = @outcome, finished = COALESCE(finished, @at), version = pg_current_xact_id()
             WHERE id = @id AND (finished IS NULL OR outcome = @outcome)
             RETURNING {columns};
             """);
        Id(update, id);
        Bytes(update, "outcome", outcome);
        At(update, "at", at);
        return (await Entries(update, cancel)).SingleOrDefault();
    }

    /// <inheritdoc />
    public async ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var select = Command(connection, $"SELECT {columns} FROM {table} WHERE id = @id AND caller = @caller;");
        Id(select, id);
        Caller(select, caller);
        return (await Entries(select, cancel)).SingleOrDefault();
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ScryStoredCommand>> Waiting(string caller, int limit, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var select = Command(
            connection,
            $"SELECT {columns} FROM {table} WHERE caller = @caller AND acknowledged IS NULL ORDER BY accepted, id LIMIT @limit;");
        Caller(select, caller);
        Count(select, "limit", limit);
        return await Entries(select, cancel);
    }

    /// <inheritdoc />
    public async ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        if (version is not { } from)
        {
            await using var start = Command(connection, "SELECT pg_snapshot_xmin(pg_current_snapshot())::text::bigint - 1;");
            return new([], (long) (await start.ExecuteScalarAsync(cancel))!);
        }

        // One statement, so the bound and the rows come from one snapshot. Every transaction below the
        // snapshot's oldest open one has ended, so nothing below it is still to come. The page is cut
        // at its last version, and runs on to every row sharing it: the next read asks from after it.
        await using var select = Command(
            connection,
            $"""
             WITH bound AS (SELECT pg_snapshot_xmin(pg_current_snapshot()) AS below),
             cut AS
             (
                 SELECT max(version) AS last
                 FROM
                 (
                     SELECT entry.version
                     FROM {table} entry, bound
                     WHERE entry.version > @since::text::xid8 AND entry.version < bound.below
                     ORDER BY entry.version
                     LIMIT @limit
                 ) page
             )
             SELECT bound.below::text::bigint - 1, entry.id, entry.caller, entry.pending, entry.finished, entry.acknowledged, entry.version::text::bigint
             FROM bound
             CROSS JOIN cut
             LEFT JOIN LATERAL
             (
                 SELECT id, caller, pending, finished, acknowledged, version
                 FROM {table}
                 WHERE version > @since::text::xid8 AND version <= cut.last
             ) entry ON true
             ORDER BY entry.version, entry.id;
             """);
        select.Parameters.Add(
            new NpgsqlParameter<long>("since", NpgsqlDbType.Bigint)
            {
                TypedValue = from
            });
        Count(select, "limit", limit);
        await using var reader = await select.ExecuteReaderAsync(cancel);
        long bound = 0;
        List<ScryCommandChange> changes = [];
        while (await reader.ReadAsync(cancel))
        {
            bound = reader.GetInt64(0);
            if (reader.IsDBNull(1))
            {
                break;
            }

            var state = ScryStoredCommandState.Accepted;
            if (!reader.IsDBNull(5))
            {
                state = ScryStoredCommandState.Acknowledged;
            }
            else if (!reader.IsDBNull(4))
            {
                state = ScryStoredCommandState.Finished;
            }
            else if (reader.GetBoolean(3))
            {
                state = ScryStoredCommandState.Pending;
            }

            changes.Add(new(reader.GetGuid(1), reader.GetString(2), state, reader.GetInt64(6)));
        }

        // A full page may have more behind it: asked from its last version, which it read to the end.
        var next = Math.Max(bound, from);
        if (changes.Count >= limit)
        {
            next = changes[^1].Version;
        }

        return new(changes, next);
    }

    /// <inheritdoc />
    public async ValueTask<int> Acknowledge(string caller, IReadOnlyList<Guid> ids, DateTimeOffset at, Cancel cancel)
    {
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var connection = await Ready(cancel);
        await using var update = Command(
            connection,
            $"""
             UPDATE {table}
             SET acknowledged = @at, version = pg_current_xact_id()
             WHERE caller = @caller AND finished IS NOT NULL AND acknowledged IS NULL AND id = ANY(@ids);
             """);
        Caller(update, caller);
        At(update, "at", at);
        update.Parameters.Add(
            new NpgsqlParameter<Guid[]>("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                TypedValue = [.. ids]
            });
        return await update.ExecuteNonQueryAsync(cancel);
    }

    /// <inheritdoc />
    public async ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel)
    {
        await using var connection = await Ready(cancel);

        // Four statements, which run in one transaction, each seeing what the ones before it deleted:
        // a command abandoned by the second is not counted again by the third.
        await using var expire = Command(
            connection,
            $"""
             WITH gone AS
             (
                 DELETE FROM {table}
                 WHERE acknowledged IS NOT NULL AND (acknowledged < @acknowledged OR finished < @finished)
                 RETURNING 1
             )
             SELECT count(*)::int FROM gone;

             WITH gone AS
             (
                 DELETE FROM {table}
                 WHERE acknowledged IS NULL AND finished < @finished
                 RETURNING 1
             )
             SELECT count(*)::int FROM gone;

             WITH owed AS
             (
                 SELECT id, row_number() OVER (PARTITION BY caller ORDER BY finished DESC, version DESC, id DESC) AS place
                 FROM {table}
                 WHERE finished IS NOT NULL AND acknowledged IS NULL
             ),
             gone AS
             (
                 DELETE FROM {table} kept
                 USING owed
                 WHERE kept.id = owed.id AND owed.place > @max
                 RETURNING 1
             )
             SELECT count(*)::int FROM gone;

             SELECT id FROM {table} WHERE finished IS NULL AND accepted < @accepted;
             """);
        At(expire, "acknowledged", expiry.AcknowledgedBefore);
        At(expire, "finished", expiry.FinishedBefore);
        At(expire, "accepted", expiry.AcceptedBefore);
        Count(expire, "max", expiry.MaxPerCaller);
        await using var reader = await expire.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var forgotten = reader.GetInt32(0);
        await reader.NextResultAsync(cancel);
        await reader.ReadAsync(cancel);
        var abandoned = reader.GetInt32(0);
        await reader.NextResultAsync(cancel);
        await reader.ReadAsync(cancel);
        abandoned += reader.GetInt32(0);
        await reader.NextResultAsync(cancel);
        List<Guid> overdue = [];
        while (await reader.ReadAsync(cancel))
        {
            overdue.Add(reader.GetGuid(0));
        }

        return new(forgotten, abandoned, overdue);
    }

    static async Task<List<ScryStoredCommand>> Entries(NpgsqlCommand command, Cancel cancel)
    {
        List<ScryStoredCommand> entries = [];
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            ReadOnlyMemory<byte>? outcome = null;
            if (!reader.IsDBNull(5))
            {
                outcome = reader.GetFieldValue<byte[]>(5);
            }

            DateTimeOffset? finished = null;
            if (!reader.IsDBNull(6))
            {
                finished = reader.GetFieldValue<DateTimeOffset>(6);
            }

            DateTimeOffset? acknowledged = null;
            if (!reader.IsDBNull(7))
            {
                acknowledged = reader.GetFieldValue<DateTimeOffset>(7);
            }

            entries.Add(
                new(reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<byte[]>(3))
                {
                    Pending = reader.GetBoolean(4),
                    Outcome = outcome,
                    Finished = finished,
                    Acknowledged = acknowledged,
                    Version = reader.GetInt64(8)
                });
        }

        return entries;
    }

    static void Id(NpgsqlCommand command, Guid id) =>
        command.Parameters.Add(
            new NpgsqlParameter<Guid>("id", NpgsqlDbType.Uuid)
            {
                TypedValue = id
            });

    static void Caller(NpgsqlCommand command, string caller) =>
        command.Parameters.Add(
            new NpgsqlParameter<string>("caller", NpgsqlDbType.Text)
            {
                TypedValue = caller
            });

    static void Count(NpgsqlCommand command, string name, int count) =>
        command.Parameters.Add(
            new NpgsqlParameter<int>(name, NpgsqlDbType.Integer)
            {
                TypedValue = count
            });

    // A timestamptz holds an instant, and Npgsql writes only one given in UTC.
    static void At(NpgsqlCommand command, string name, DateTimeOffset at) =>
        command.Parameters.Add(
            new NpgsqlParameter<DateTimeOffset>(name, NpgsqlDbType.TimestampTz)
            {
                TypedValue = at.ToUniversalTime()
            });

    static void Bytes(NpgsqlCommand command, string name, [Any] ReadOnlyMemory<byte> bytes) =>
        command.Parameters.Add(
            new NpgsqlParameter<ReadOnlyMemory<byte>>(name, NpgsqlDbType.Bytea)
            {
                TypedValue = bytes
            });

    NpgsqlCommand Command(NpgsqlConnection connection, string text) =>
        new(text, connection)
        {
            CommandTimeout = Math.Max(1, (int) Math.Ceiling(options.CommandTimeout.TotalSeconds))
        };

    async ValueTask<NpgsqlConnection> Open(Cancel cancel)
    {
        var connection = new NpgsqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancel);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    // A connection, with the table made first where the store is to make it. One caller at a time
    // makes it; a failure leaves it for the next call to try.
    async ValueTask<NpgsqlConnection> Ready(Cancel cancel)
    {
        if (!created)
        {
            await creating.WaitAsync(cancel);
            try
            {
                if (!created)
                {
                    await EnsureCreatedAsync(cancel);
                }
            }
            finally
            {
                creating.Release();
            }
        }

        return await Open(cancel);
    }
}
