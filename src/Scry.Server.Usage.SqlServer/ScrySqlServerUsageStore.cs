namespace Scry;

/// <summary>
/// An <see cref="IScryUsageStore"/> in SQL Server: three tables that every node of a deployment writes
/// to, so that what each client version has sent is known whichever node answered it, and is still known
/// after all of them restart.
/// </summary>
/// <remarks>
/// <para>
/// Each write is one transaction, and one node's at a time: how much is kept of a client is counted over
/// what every node has written. No request waits on one.
/// </para>
/// <para>
/// Everything of one client version goes with its row in <c>UsageClients</c>. So deleting that row is
/// how a release that is out of support is taken out of the record by hand.
/// </para>
/// </remarks>
public sealed class ScrySqlServerUsageStore :
    IScryUsageStore
{
    ScrySqlServerUsageOptions options;
    string connectionString;
    string clients;
    string shapes;
    string conditions;
    string merge;
    SemaphoreSlim creating = new(1, 1);
    volatile bool created;

    /// <summary>A store over the database and schema <paramref name="options"/> names.</summary>
    public ScrySqlServerUsageStore(ScrySqlServerUsageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            throw new ArgumentException($"{nameof(ScrySqlServerUsageOptions)}.{nameof(options.ConnectionString)} names the database client usage is kept in, and is empty.");
        }

        if (options.Schema.Length == 0 ||
            options.Schema.Any(_ => !char.IsAsciiLetterOrDigit(_) && _ != '_'))
        {
            throw new ArgumentException($"{nameof(ScrySqlServerUsageOptions)}.{nameof(options.Schema)} '{options.Schema}' is not a name made of letters, digits and underscores.");
        }

        if (options.CommandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(ScrySqlServerUsageOptions)}.{nameof(options.CommandTimeout)} is how long a statement may take, and has to be more than zero.");
        }

        this.options = options;
        connectionString = new SqlConnectionStringBuilder(options.ConnectionString)
        {
            // Never part of whatever transaction the caller is in, which may yet be undone.
            Enlist = false
        }.ConnectionString;
        clients = $"[{options.Schema}].[UsageClients]";
        shapes = $"[{options.Schema}].[UsageShapes]";
        conditions = $"[{options.Schema}].[UsageConditions]";
        merge = MergeStatement();
        created = !options.CreateTables;
    }

    /// <summary>
    /// The statements that make the store's schema and tables, guarded so that running them again
    /// changes nothing. What a deployment that creates its own objects runs, with
    /// <see cref="ScrySqlServerUsageOptions.CreateTables"/> off.
    /// </summary>
    public string Script =>
        $"""
         DECLARE @held int;
         EXEC @held = sp_getapplock @Resource = N'Scry.Usage.Schema', @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 60000;
         IF @held < 0
         BEGIN
             RAISERROR(N'The client usage store''s tables are being created by another session, which did not finish.', 16, 1);
             RETURN;
         END;

         BEGIN TRY
             IF SCHEMA_ID(N'{options.Schema}') IS NULL
                 EXEC(N'CREATE SCHEMA [{options.Schema}]');

             IF OBJECT_ID(N'{clients}', N'U') IS NULL
                 CREATE TABLE {clients}
                 (
                     [Stamp] nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
                     [Release] nvarchar(max) NULL,
                     [Description] nvarchar(max) NOT NULL,
                     [Incomplete] bit NOT NULL,
                     CONSTRAINT [PK_{options.Schema}_UsageClients] PRIMARY KEY ([Stamp])
                 );

             IF OBJECT_ID(N'{shapes}', N'U') IS NULL
                 CREATE TABLE {shapes}
                 (
                     [Key] binary(32) NOT NULL,
                     [Stamp] nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
                     [Kind] varchar(20) NOT NULL,
                     [Shape] nvarchar(max) NOT NULL,
                     [Size] int NOT NULL,
                     [First] date NULL,
                     [Last] date NULL,
                     [Count] bigint NOT NULL,
                     [Rows] int NOT NULL,
                     [InValues] int NOT NULL,
                     [Nodes] int NOT NULL,
                     CONSTRAINT [PK_{options.Schema}_UsageShapes] PRIMARY KEY ([Key]),
                     CONSTRAINT [FK_{options.Schema}_UsageShapes_UsageClients] FOREIGN KEY ([Stamp]) REFERENCES {clients} ([Stamp]) ON DELETE CASCADE
                 );

             IF OBJECT_ID(N'{conditions}', N'U') IS NULL
                 CREATE TABLE {conditions}
                 (
                     [Shape] binary(32) NOT NULL,
                     [Key] binary(32) NOT NULL,
                     [Condition] nvarchar(max) NOT NULL,
                     [Size] int NOT NULL,
                     [First] date NULL,
                     [Last] date NULL,
                     [Count] bigint NOT NULL,
                     CONSTRAINT [PK_{options.Schema}_UsageConditions] PRIMARY KEY ([Shape], [Key]),
                     CONSTRAINT [FK_{options.Schema}_UsageConditions_UsageShapes] FOREIGN KEY ([Shape]) REFERENCES {shapes} ([Key]) ON DELETE CASCADE
                 );
         END TRY
         BEGIN CATCH
             EXEC sp_releaseapplock @Resource = N'Scry.Usage.Schema', @LockOwner = N'Session';
             THROW;
         END CATCH;

         EXEC sp_releaseapplock @Resource = N'Scry.Usage.Schema', @LockOwner = N'Session';
         """;

    /// <summary>
    /// Makes whatever of the schema and its tables is missing. Done on first use where
    /// <see cref="ScrySqlServerUsageOptions.CreateTables"/> is on. Called as part of a deployment, it
    /// needs no right to create anything of the login the server runs with.
    /// </summary>
    public async Task EnsureCreatedAsync(Cancel cancel = default)
    {
        await using var connection = await Open(cancel);
        await using var command = Command(connection, Script);

        // DDL, behind a lock another node may be holding.
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync(cancel);
        created = true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, string?>> SaveDescription(ScryIntrospection description, string? release, Cancel cancel)
    {
        await using var connection = await Ready(cancel);

        // Two nodes of a new version start together, and each finds its stamp missing. The key lets one
        // of them in, and what the other would have written is the same.
        await using var command = Command(
            connection,
            $"""
             IF NOT EXISTS (SELECT 1 FROM {clients} WHERE [Stamp] = @stamp)
             BEGIN
                 BEGIN TRY
                     INSERT INTO {clients} ([Stamp], [Release], [Description], [Incomplete]) VALUES (@stamp, @release, @description, 0);
                 END TRY
                 BEGIN CATCH
                     IF ERROR_NUMBER() NOT IN (2601, 2627)
                         THROW;
                 END CATCH;
             END;

             SELECT [Stamp], [Release] FROM {clients};
             """);
        command.Parameters.Add("@stamp", SqlDbType.NVarChar, 100).Value = description.SchemaStamp;
        command.Parameters.Add("@release", SqlDbType.NVarChar, -1).Value = (object?) release ?? DBNull.Value;
        command.Parameters.Add("@description", SqlDbType.NVarChar, -1).Value = ScryJson.Serialize(description);

        Dictionary<string, string?> known = new(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancel);
        while (await reader.ReadAsync(cancel))
        {
            known.Add(reader.GetString(0), Text(reader, 1));
        }

        return known;
    }

    /// <inheritdoc />
    public async Task Merge(IReadOnlyList<ScryUsageEntries> entries, ScryUsageLimits limits, Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using (var create = Command(connection, UsageStaging.Create))
        {
            await create.ExecuteNonQueryAsync(cancel);
        }

        foreach (var rows in UsageStaging.Rows(entries))
        {
            using (rows)
            {
                if (rows.Rows.Count == 0)
                {
                    continue;
                }

                using var copy = new SqlBulkCopy(connection);
                copy.DestinationTableName = rows.TableName;
                copy.BulkCopyTimeout = Seconds;
                await copy.WriteToServerAsync(rows, cancel);
            }
        }

        await using var command = Command(connection, merge);
        command.Parameters.Add("@shapes", SqlDbType.Int).Value = limits.Shapes;
        command.Parameters.Add("@conditions", SqlDbType.Int).Value = limits.Conditions;
        command.Parameters.Add("@size", SqlDbType.Int).Value = limits.Size;
        command.Parameters.Add("@from", SqlDbType.Date).Value = (object?) limits.KeepFrom?.ToDateTime(TimeOnly.MinValue) ?? DBNull.Value;
        await command.ExecuteNonQueryAsync(cancel);
    }

    // One writer at a time, and no reader beside it: a query read before its filters are written would
    // be one that is never filtered. It waits half as long as a statement may take, so that what is told
    // is that, and not that time ran out. XACT_ABORT, so that a statement that fails, or a caller that
    // gives up, leaves nothing half done.
    string Begin(string mode) =>
        $"""
         SET NOCOUNT ON;
         SET XACT_ABORT ON;
         BEGIN TRANSACTION;

         DECLARE @held int;
         EXEC @held = sp_getapplock @Resource = N'Scry.Usage.{options.Schema}', @LockMode = N'{mode}', @LockOwner = N'Transaction', @LockTimeout = {(int) Math.Min(options.CommandTimeout.TotalMilliseconds / 2, int.MaxValue)};
         IF @held < 0
             THROW 50000, N'Another node is writing client usage, and did not finish.', 1;
         """;

    // What is there already is added to. What is not is let in while there is room, in the order it was
    // sent, and where something is not let in its client is marked. Then what is too old goes, last, so
    // that a query sent again after a long time keeps the day it was first seen.
    //
    // What there is room for is settled on keys and sizes, before any text is moved. Each statement is
    // planned as it is run, since the one before it may have filled a table that was empty: a client at
    // its limits has forty thousand filters, and a plan made for none of them takes minutes.
    string MergeStatement() =>
        $"""
         {Begin("Exclusive")}

         DELETE added
         FROM #Shapes added
         WHERE NOT EXISTS (SELECT 1 FROM {clients} client WHERE client.[Stamp] = added.[Stamp]);

         UPDATE kept
         SET {Together()},
             [Rows] = {Larger("Rows")},
             [InValues] = {Larger("InValues")},
             [Nodes] = {Larger("Nodes")}
         FROM {shapes} kept
         JOIN #Shapes added ON added.[Key] = kept.[Key]
         OPTION (RECOMPILE);

         {Held("#ShapesHeld")}

         SELECT added.[Key], added.[Stamp],
             ISNULL(held.[Shapes], 0) + ROW_NUMBER() OVER (PARTITION BY added.[Stamp] ORDER BY added.[Place]) AS [Shapes],
             ISNULL(held.[Size], 0) + SUM(CAST(added.[Size] AS bigint)) OVER (PARTITION BY added.[Stamp] ORDER BY added.[Place] ROWS UNBOUNDED PRECEDING) AS [Size]
         INTO #NewShapes
         FROM #Shapes added
         LEFT JOIN #ShapesHeld held ON held.[Stamp] = added.[Stamp]
         WHERE NOT EXISTS (SELECT 1 FROM {shapes} kept WHERE kept.[Key] = added.[Key])
         OPTION (RECOMPILE);

         INSERT INTO {shapes} ([Key], [Stamp], [Kind], [Shape], [Size], [First], [Last], [Count], [Rows], [InValues], [Nodes])
         SELECT added.[Key], added.[Stamp], added.[Kind], added.[Shape], added.[Size], added.[First], added.[Last], added.[Count], added.[Rows], added.[InValues], added.[Nodes]
         FROM #Shapes added
         JOIN #NewShapes new ON new.[Key] = added.[Key]
         WHERE new.[Shapes] <= @shapes AND new.[Size] <= @size
         OPTION (RECOMPILE);

         UPDATE kept
         SET {Together()}
         FROM {conditions} kept
         JOIN #Conditions added ON added.[Shape] = kept.[Shape] AND added.[Key] = kept.[Key]
         OPTION (RECOMPILE);

         {Held("#ConditionsHeld")}

         SELECT added.[Shape], added.[Key], shape.[Stamp],
             ISNULL(beside.[Conditions], 0) + ROW_NUMBER() OVER (PARTITION BY added.[Shape] ORDER BY added.[Place]) AS [Conditions],
             held.[Size] + SUM(CAST(added.[Size] AS bigint)) OVER (PARTITION BY shape.[Stamp] ORDER BY added.[Place] ROWS UNBOUNDED PRECEDING) AS [Size]
         INTO #NewConditions
         FROM #Conditions added
         JOIN {shapes} shape ON shape.[Key] = added.[Shape]
         JOIN #ConditionsHeld held ON held.[Stamp] = shape.[Stamp]
         LEFT JOIN (SELECT [Shape], COUNT(*) AS [Conditions] FROM {conditions} GROUP BY [Shape]) beside ON beside.[Shape] = added.[Shape]
         WHERE NOT EXISTS (SELECT 1 FROM {conditions} kept WHERE kept.[Shape] = added.[Shape] AND kept.[Key] = added.[Key])
         OPTION (RECOMPILE);

         INSERT INTO {conditions} ([Shape], [Key], [Condition], [Size], [First], [Last], [Count])
         SELECT added.[Shape], added.[Key], added.[Condition], added.[Size], added.[First], added.[Last], added.[Count]
         FROM #Conditions added
         JOIN #NewConditions new ON new.[Shape] = added.[Shape] AND new.[Key] = added.[Key]
         WHERE new.[Conditions] <= @conditions AND new.[Size] <= @size
         OPTION (RECOMPILE);

         UPDATE {clients}
         SET [Incomplete] = 1
         WHERE [Incomplete] = 0 AND [Stamp] IN
         (
             SELECT [Stamp] FROM #Clients WHERE [Incomplete] = 1
             UNION ALL
             SELECT [Stamp] FROM #NewShapes WHERE [Shapes] > @shapes OR [Size] > @size
             UNION ALL
             SELECT [Stamp] FROM #NewConditions WHERE [Conditions] > @conditions OR [Size] > @size
         );

         DELETE FROM {shapes} WHERE [Last] < @from;
         DELETE FROM {conditions} WHERE [Last] < @from;

         COMMIT;
         """;

    // No day is never too old, so the two together have one only where both do.
    static string Together() =>
        """
        [First] = CASE WHEN added.[First] IS NULL OR added.[First] < kept.[First] THEN added.[First] ELSE kept.[First] END,
            [Last] = CASE WHEN added.[Last] IS NULL OR added.[Last] > kept.[Last] THEN added.[Last] ELSE kept.[Last] END,
            [Count] = kept.[Count] + added.[Count]
        """;

    static string Larger(string column) =>
        $"CASE WHEN added.[{column}] > kept.[{column}] THEN added.[{column}] ELSE kept.[{column}] END";

    // How much is kept of each client: its shapes, and the characters of them and their conditions.
    string Held(string into) =>
        $"""
         SELECT shape.[Stamp], COUNT(*) AS [Shapes], SUM(shape.[Size] + ISNULL(under.[Size], 0)) AS [Size]
         INTO {into}
         FROM {shapes} shape
         LEFT JOIN (SELECT [Shape], SUM(CAST([Size] AS bigint)) AS [Size] FROM {conditions} GROUP BY [Shape]) under ON under.[Shape] = shape.[Key]
         GROUP BY shape.[Stamp]
         OPTION (RECOMPILE);
         """;

    /// <inheritdoc />
    public async Task<ScryClientUsage> Read(Cancel cancel)
    {
        await using var connection = await Ready(cancel);
        await using var command = Command(
            connection,
            $"""
             {Begin("Shared")}

             SELECT [Shape], [Condition], [First], [Last], [Count] FROM {conditions};
             SELECT [Key], [Stamp], [Kind], [Shape], [First], [Last], [Count], [Rows], [InValues], [Nodes] FROM {shapes};
             SELECT [Stamp], [Release], [Description], [Incomplete] FROM {clients};

             COMMIT;
             """);
        await using var reader = await command.ExecuteReaderAsync(cancel);

        // From the inside out, each list ready for what holds it. Keyed by the hash's text, since an
        // array is equal to no other.
        Dictionary<string, List<ScryUsageCondition>> conditionsOf = [];
        while (await reader.ReadAsync(cancel))
        {
            Of(conditionsOf, Key(reader)).Add(new(reader.GetString(1), Seen(reader, 2)));
        }

        await reader.NextResultAsync(cancel);
        Dictionary<string, List<ScryUsageShape>> shapesOf = [];
        while (await reader.ReadAsync(cancel))
        {
            Of(shapesOf, reader.GetString(1)).Add(
                new(Enum.Parse<ScryUsageKind>(reader.GetString(2)), reader.GetString(3), Seen(reader, 4))
                {
                    Rows = reader.GetInt32(7),
                    InValues = reader.GetInt32(8),
                    Nodes = reader.GetInt32(9),
                    Conditions = Of(conditionsOf, Key(reader))
                });
        }

        await reader.NextResultAsync(cancel);
        List<ScryUsageClient> read = [];
        while (await reader.ReadAsync(cancel))
        {
            read.Add(
                new(ScryJson.DeserializeIntrospection(reader.GetString(2)), Of(shapesOf, reader.GetString(0)))
                {
                    Release = Text(reader, 1),
                    Incomplete = reader.GetBoolean(3)
                });
        }

        return new(read);
    }

    static List<T> Of<T>(Dictionary<string, List<T>> lists, string key)
    {
        if (!lists.TryGetValue(key, out var list))
        {
            lists[key] = list = [];
        }

        return list;
    }

    static string Key(SqlDataReader reader) =>
        Convert.ToHexString((byte[]) reader[0]);

    static ScryUsageSeen Seen(SqlDataReader reader, int column) =>
        new(Day(reader, column), Day(reader, column + 1), reader.GetInt64(column + 2));

    static Date? Day(SqlDataReader reader, int column)
    {
        if (reader.IsDBNull(column))
        {
            return null;
        }

        return Date.FromDateTime(reader.GetDateTime(column));
    }

    static string? Text(SqlDataReader reader, int column)
    {
        if (reader.IsDBNull(column))
        {
            return null;
        }

        return reader.GetString(column);
    }

    // A connection to a database whose tables are there.
    async Task<SqlConnection> Ready(Cancel cancel)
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

    async Task<SqlConnection> Open(Cancel cancel)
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

    int Seconds => (int) Math.Max(1, Math.Ceiling(options.CommandTimeout.TotalSeconds));

    SqlCommand Command(SqlConnection connection, string text) =>
        new(text, connection)
        {
            CommandTimeout = Seconds
        };
}
