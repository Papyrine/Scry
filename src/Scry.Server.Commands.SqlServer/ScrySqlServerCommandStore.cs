namespace Scry;

/// <summary>
/// An <see cref="IScryCommandStore"/> in SQL Server: one table every node of a deployment reads, so a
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
/// Changes are read in the order of a <c>rowversion</c>, and never past the lowest version an open
/// transaction in the database still holds, which is what keeps a change that commits late from being
/// skipped. A transaction the host leaves open for a long time, in the same database, therefore
/// delays what other nodes hear of. Nothing is lost by it.
/// </para>
/// </remarks>
public sealed class ScrySqlServerCommandStore :
    IScryCommandStore
{
    const string columns = "[Id], [Caller], [Accepted], [Detail], [Pending], [Outcome], [Finished], [Acknowledged], [Version]";

    // How many ids one statement names. An acknowledgement of more is made in several.
    const int idsPerStatement = 500;

    ScrySqlServerCommandOptions options;
    string connectionString;
    string table;
    SemaphoreSlim creating = new(1, 1);
    volatile bool created;

    /// <summary>A store over the database and schema <paramref name="options"/> names.</summary>
    public ScrySqlServerCommandStore(ScrySqlServerCommandOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new ArgumentException($"{nameof(ScrySqlServerCommandOptions)}.{nameof(options.ConnectionString)} names the database the command mailbox is kept in, and is empty.");
        }

        if (options.Schema.Length == 0 ||
            options.Schema.Any(_ => !char.IsAsciiLetterOrDigit(_) && _ != '_'))
        {
            throw new ArgumentException($"{nameof(ScrySqlServerCommandOptions)}.{nameof(options.Schema)} '{options.Schema}' is not a name made of letters, digits and underscores.");
        }

        if (options.CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScrySqlServerCommandOptions)}.{nameof(options.CommandTimeout)} is how long a statement may take, and has to be more than zero.");
        }

        this.options = options;
        connectionString = new SqlConnectionStringBuilder(options.ConnectionString)
        {
            // Never part of whatever transaction the caller is in: see the remarks.
            Enlist = false
        }.ConnectionString;
        table = $"[{options.Schema}].[Commands]";
        created = !options.CreateTables;
    }

    /// <summary>
    /// The statements that make the store's schema and table, guarded so that running them again
    /// changes nothing. What a deployment that creates its own objects runs, with
    /// <see cref="ScrySqlServerCommandOptions.CreateTables"/> off.
    /// </summary>
    public string Script =>
        $"""
         DECLARE @held int;
         EXEC @held = sp_getapplock @Resource = N'Scry.Commands.Schema', @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 60000;
         IF @held < 0
         BEGIN
             RAISERROR(N'The command store''s table is being created by another session, which did not finish.', 16, 1);
             RETURN;
         END;

         BEGIN TRY
             IF SCHEMA_ID(N'{options.Schema}') IS NULL
                 EXEC(N'CREATE SCHEMA [{options.Schema}]');

             IF OBJECT_ID(N'{table}', N'U') IS NULL
             BEGIN
                 CREATE TABLE {table}
                 (
                     [Id] uniqueidentifier NOT NULL,
                     [Caller] nvarchar(450) COLLATE Latin1_General_100_BIN2 NOT NULL,
                     [Accepted] datetimeoffset(7) NOT NULL,
                     [Detail] varbinary(max) NOT NULL,
                     [Pending] bit NOT NULL,
                     [Outcome] varbinary(max) NULL,
                     [Finished] datetimeoffset(7) NULL,
                     [Acknowledged] datetimeoffset(7) NULL,
                     [Version] rowversion NOT NULL,
                     CONSTRAINT [PK_{options.Schema}_Commands] PRIMARY KEY NONCLUSTERED ([Id])
                 );
                 CREATE UNIQUE CLUSTERED INDEX [IX_{options.Schema}_Commands_Version] ON {table} ([Version]);
                 CREATE INDEX [IX_{options.Schema}_Commands_Caller] ON {table} ([Caller], [Accepted]) WHERE [Acknowledged] IS NULL;
                 CREATE INDEX [IX_{options.Schema}_Commands_Finished] ON {table} ([Finished]) INCLUDE ([Caller], [Acknowledged], [Accepted]);
             END;
         END TRY
         BEGIN CATCH
             EXEC sp_releaseapplock @Resource = N'Scry.Commands.Schema', @LockOwner = N'Session';
             THROW;
         END CATCH;

         EXEC sp_releaseapplock @Resource = N'Scry.Commands.Schema', @LockOwner = N'Session';
         """;

    /// <summary>
    /// Makes whatever of the schema and its table is missing. Done on first use where
    /// <see cref="ScrySqlServerCommandOptions.CreateTables"/> is on; called at startup, it moves a
    /// login that may not create anything from the first command to the deployment.
    /// </summary>
    public async Task EnsureCreatedAsync(Cancel cancel = default)
    {
        await using var connection = await Open(cancel);
        await using var command = Command(connection, Script);

        // Not a command's wait: this is DDL behind a lock another node may be holding.
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync(cancel);
        created = true;
    }

    /// <inheritdoc />
    public async ValueTask<bool> Accept(ScryStoredCommand command, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        // A plain insert, with the key left to refuse a second one. Asking first whether the id is
        // there would take a range lock to keep the answer true, and a range reaches the neighbouring
        // key: one command's accept would then wait on whatever another transaction was doing to a
        // command that has nothing to do with it.
        await using var insert = Command(
            connection,
            $"INSERT INTO {table} ([Id], [Caller], [Accepted], [Detail], [Pending]) VALUES (@id, @caller, @accepted, @detail, 0);");
        Id(insert, command.Id);
        Caller(insert, command.Caller);
        At(insert, "@accepted", command.Accepted);
        Bytes(insert, "@detail", command.Detail);
        try
        {
            return await insert.ExecuteNonQueryAsync(cancel) == 1;
        }
        catch (SqlException exception)
            when (exception.Number is 2627 or 2601)
        {
            // An id already kept: the key decided.
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> MarkPending(Guid id, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var update = Command(connection, $"UPDATE {table} SET [Pending] = 1 WHERE [Id] = @id AND [Finished] IS NULL;");
        Id(update, id);
        return await update.ExecuteNonQueryAsync(cancel) == 1;
    }

    /// <inheritdoc />
    public async ValueTask<ScryStoredCommand?> Finish(Guid id, ReadOnlyMemory<byte> outcome, DateTimeOffset at, Cancel cancel)
    {
        await using var connection = await Ready(cancel);

        // The second arm of the condition is the call that finished it, made again: it writes what is
        // there already, and is answered as it was the first time.
        await using var update = Command(
            connection,
            $"""
             UPDATE {table}
             SET [Outcome] = @outcome, [Finished] = COALESCE([Finished], @at)
             OUTPUT inserted.[Id], inserted.[Caller], inserted.[Accepted], inserted.[Detail], inserted.[Pending], inserted.[Outcome], inserted.[Finished], inserted.[Acknowledged], inserted.[Version]
             WHERE [Id] = @id AND ([Finished] IS NULL OR [Outcome] = @outcome);
             """);
        Id(update, id);
        Bytes(update, "@outcome", outcome);
        At(update, "@at", at);
        return (await Entries(update, cancel)).SingleOrDefault();
    }

    /// <inheritdoc />
    public async ValueTask<ScryStoredCommand?> Find(Guid id, string caller, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var select = Command(connection, $"SELECT {columns} FROM {table} WHERE [Id] = @id AND [Caller] = @caller;");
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
            $"SELECT TOP (@limit) {columns} FROM {table} WHERE [Caller] = @caller AND [Acknowledged] IS NULL ORDER BY [Accepted], [Id];");
        Caller(select, caller);
        select.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        return await Entries(select, cancel);
    }

    /// <inheritdoc />
    public async ValueTask<ScryCommandChanges> ChangesSince(long? version, int limit, Cancel cancel)
    {
        await using var connection = await Ready(cancel);

        // The bound is read first, and nothing above it is answered: a transaction holding a lower
        // version that has yet to commit is below it, so its change is still ahead of the next read.
        await using var select = Command(
            connection,
            $"""
             DECLARE @bound binary(8) = CAST(CAST(MIN_ACTIVE_ROWVERSION() AS bigint) - 1 AS binary(8));
             SELECT @bound;
             IF @since IS NOT NULL
                 SELECT TOP (@limit) [Id], [Caller], [Pending], [Finished], [Acknowledged], [Version]
                 FROM {table}
                 WHERE [Version] > @since AND [Version] <= @bound
                 ORDER BY [Version];
             """);
        var since = select.Parameters.Add("@since", SqlDbType.Binary, 8);
        since.Value = DBNull.Value;
        if (version is { } from)
        {
            since.Value = Stamp(from);
        }

        select.Parameters.Add("@limit", SqlDbType.Int).Value = limit;
        await using var reader = await select.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var bound = Stamp((byte[]) reader[0]);
        List<ScryCommandChange> changes = [];
        if (version is null)
        {
            return new(changes, bound);
        }

        await reader.NextResultAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            var state = ScryStoredCommandState.Accepted;
            if (!reader.IsDBNull(4))
            {
                state = ScryStoredCommandState.Acknowledged;
            }
            else if (!reader.IsDBNull(3))
            {
                state = ScryStoredCommandState.Finished;
            }
            else if (reader.GetBoolean(2))
            {
                state = ScryStoredCommandState.Pending;
            }

            changes.Add(new(reader.GetGuid(0), reader.GetString(1), state, Stamp((byte[]) reader[5])));
        }

        // A full page may have more behind it: asked from its last entry, never past one unread.
        var next = Math.Max(bound, version.Value);
        if (changes.Count == limit)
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
        var marked = 0;
        foreach (var chunk in ids.Chunk(idsPerStatement))
        {
            var names = string.Join(", ", chunk.Select((_, index) => $"@id{index}"));
            await using var update = Command(
                connection,
                $"UPDATE {table} SET [Acknowledged] = @at WHERE [Caller] = @caller AND [Finished] IS NOT NULL AND [Acknowledged] IS NULL AND [Id] IN ({names});");
            Caller(update, caller);
            At(update, "@at", at);
            for (var index = 0; index < chunk.Length; index++)
            {
                update.Parameters.Add($"@id{index}", SqlDbType.UniqueIdentifier).Value = chunk[index];
            }

            marked += await update.ExecuteNonQueryAsync(cancel);
        }

        return marked;
    }

    /// <inheritdoc />
    public async ValueTask<ScryCommandExpired> Expire(ScryCommandExpiry expiry, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var expire = Command(
            connection,
            $"""
             DELETE FROM {table}
             WHERE [Acknowledged] IS NOT NULL AND ([Acknowledged] < @acknowledged OR [Finished] < @finished);
             SELECT @@ROWCOUNT;

             DECLARE @abandoned int;
             DELETE FROM {table}
             WHERE [Acknowledged] IS NULL AND [Finished] < @finished;
             SET @abandoned = @@ROWCOUNT;

             WITH owed AS
             (
                 SELECT ROW_NUMBER() OVER (PARTITION BY [Caller] ORDER BY [Finished] DESC, [Version] DESC) AS [Place]
                 FROM {table}
                 WHERE [Finished] IS NOT NULL AND [Acknowledged] IS NULL
             )
             DELETE FROM owed WHERE [Place] > @max;
             SELECT @abandoned + @@ROWCOUNT;

             SELECT [Id] FROM {table} WHERE [Finished] IS NULL AND [Accepted] < @accepted;
             """);
        At(expire, "@acknowledged", expiry.AcknowledgedBefore);
        At(expire, "@finished", expiry.FinishedBefore);
        At(expire, "@accepted", expiry.AcceptedBefore);
        expire.Parameters.Add("@max", SqlDbType.Int).Value = expiry.MaxPerCaller;
        await using var reader = await expire.ExecuteReaderAsync(cancel);
        await reader.ReadAsync(cancel);
        var forgotten = reader.GetInt32(0);
        await reader.NextResultAsync(cancel);
        await reader.ReadAsync(cancel);
        var abandoned = reader.GetInt32(0);
        await reader.NextResultAsync(cancel);
        List<Guid> overdue = [];
        while (await reader.ReadAsync(cancel))
        {
            overdue.Add(reader.GetGuid(0));
        }

        return new(forgotten, abandoned, overdue);
    }

    static async Task<List<ScryStoredCommand>> Entries(SqlCommand command, Cancel cancel)
    {
        List<ScryStoredCommand> entries = [];
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            ReadOnlyMemory<byte>? outcome = null;
            if (!reader.IsDBNull(5))
            {
                outcome = (byte[]) reader[5];
            }

            DateTimeOffset? finished = null;
            if (!reader.IsDBNull(6))
            {
                finished = reader.GetDateTimeOffset(6);
            }

            DateTimeOffset? acknowledged = null;
            if (!reader.IsDBNull(7))
            {
                acknowledged = reader.GetDateTimeOffset(7);
            }

            entries.Add(
                new(reader.GetGuid(0), reader.GetString(1), reader.GetDateTimeOffset(2), (byte[]) reader[3])
                {
                    Pending = reader.GetBoolean(4),
                    Outcome = outcome,
                    Finished = finished,
                    Acknowledged = acknowledged,
                    Version = Stamp((byte[]) reader[8])
                });
        }

        return entries;
    }

    // A rowversion is eight bytes, most significant first, and is compared as the number they make.
    static long Stamp(byte[] version) =>
        BinaryPrimitives.ReadInt64BigEndian(version);

    static byte[] Stamp(long version)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, version);
        return bytes;
    }

    static void Id(SqlCommand command, Guid id) =>
        command.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;

    static void Caller(SqlCommand command, string caller) =>
        command.Parameters.Add("@caller", SqlDbType.NVarChar, 450).Value = caller;

    static void At(SqlCommand command, string name, DateTimeOffset at) =>
        command.Parameters.Add(name, SqlDbType.DateTimeOffset).Value = at;

    static void Bytes(SqlCommand command, string name, [Any] ReadOnlyMemory<byte> bytes) =>
        command.Parameters.Add(name, SqlDbType.VarBinary, -1).Value = bytes.ToArray();

    SqlCommand Command(SqlConnection connection, string text) =>
        new(text, connection)
        {
            CommandTimeout = Math.Max(1, (int) Math.Ceiling(options.CommandTimeout.TotalSeconds))
        };

    async ValueTask<SqlConnection> Open(Cancel cancel)
    {
        var connection = new SqlConnection(connectionString);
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
    async ValueTask<SqlConnection> Ready(Cancel cancel)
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
