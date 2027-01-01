/// <summary>
/// The migrator, run as a deployment runs it: its own process, told where the database is and
/// nothing else.
/// </summary>
public class MigratorTests
{
    const string project = "Brindle.Migrator";

    [Test]
    public async Task ItBringsAnEmptyDatabaseUpAndLeavesAFinishedOneAlone()
    {
        // The schema every other test in both projects runs on, to hold the migrator's against. Built
        // first: it is also what starts the instance the empty database is then made on.
        await using var reference = await TestDatabase.Build("MigratorReference");
        var connection = await TestDatabase.Empty("MigratorBuilt");
        var settings = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = connection,
            ["Brindle:Seed"] = nameof(SeedSize.Tests)
        };

        var first = await HostProcess.Run(project, settings);
        var second = await HostProcess.Run(project, settings);

        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Output);
        await Assert.That(first.Output).Contains("Applying 11 migration(s)");
        await Assert.That(first.Output).Contains("Seeded Tests data: 48 claims");

        // Run again, as every deployment does: nothing to apply, and the data is not seeded twice.
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Output);
        await Assert.That(second.Output).Contains("Applying 0 migration(s)");
        await Assert.That(second.Output).Contains("already holds data");

        // One key for sign-ins, written by the first run and found by the second. Nodes that start
        // after this all start with it; none has to make its own.
        await Assert.That(await Keys(connection)).IsEqualTo(1);

        // What the migrator's process built is what the tests run on, and it is approved: a migration
        // shows up here as the change it makes.
        var built = await Schema(connection);
        await Assert.That(built).IsEqualTo(await Schema(reference.ConnectionString));
        await Verify(built);
    }

    // begin-snippet: brindleMessagesMigrated
    [Test]
    public async Task ItMakesTheQueuesAndTheMailboxWhereItIsToldOfADatabaseForThem()
    {
        var claims = await TestDatabase.Empty("MigratorClaims");
        var messages = await TestDatabase.Empty("MigratorMessages");
        var settings = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = claims,
            [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
            ["Brindle:Seed"] = "None",

            // As a deployment runs it. Wolverine makes no table of its own accord outside
            // Development, so this is the environment in which the migrator has to.
            ["DOTNET_ENVIRONMENT"] = "Production"
        };

        var first = await HostProcess.Run(project, settings);
        var second = await HostProcess.Run(project, settings);

        await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Output);
        await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Output);

        // Every table a host will use is there before any host starts: Wolverine's, each queue's,
        // and the mailbox. None of them is in the claims database.
        await Verify(await Tables(messages));
        await Assert.That(await Tables(claims)).DoesNotContain("wolverine.");
    }
    // end-snippet

    [Test]
    public async Task ItMakesADatabaseItIsToldOfWhereThereIsNone()
    {
        var claims = await TestDatabase.Empty("MigratorMadeClaims");

        // Named for the instance as well. What the migrator makes is put in the user's profile folder,
        // whichever instance it is made on, so a run on another instance would want the same two files.
        var instance = new SqlConnectionStringBuilder(claims).DataSource.Split('\\')[^1];
        var messagesName = $"{instance}_MigratorMadeMessages";
        var recordName = $"{instance}_MigratorMadeRecord";
        var messages = await Absent(claims, messagesName);
        var record = await Absent(claims, recordName);
        var settings = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = claims,
            [$"ConnectionStrings:{Brindle.Server.BrindleMessaging.ConnectionName}"] = messages,
            [$"ConnectionStrings:{BrindleDatabase.RecordConnectionName}"] = record,
            ["Brindle:Seed"] = "None"
        };

        try
        {
            // The first run is a developer's machine, where nothing has made them. The second finds
            // them there, which is all it ever sees on a platform that makes its own: there the
            // migrator is nobody in master, so the database itself is what it has to ask.
            var first = await HostProcess.Run(project, settings);
            var second = await HostProcess.Run(project, settings);

            await Assert.That(first.ExitCode).IsEqualTo(0).Because(first.Output);
            await Assert.That(second.ExitCode).IsEqualTo(0).Because(second.Output);
            await Assert.That(await Tables(messages)).Contains("wolverine.");
            await Assert.That(await Tables(record)).Contains("Disclosure");
        }
        finally
        {
            // LocalDB put these two in the user's profile folder, where nothing else takes them away.
            await Absent(claims, messagesName);
            await Absent(claims, recordName);
        }
    }

    // The connection string of a database of that name on the same instance, which is not there:
    // one an earlier run left is dropped.
    static async Task<string> Absent(string beside, string name)
    {
        var builder = new SqlConnectionStringBuilder(beside)
        {
            InitialCatalog = "master"
        };
        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
             if db_id('{name}') is not null
             begin
                 alter database [{name}] set single_user with rollback immediate;
                 drop database [{name}];
             end;
             """;
        await command.ExecuteNonQueryAsync();

        builder.InitialCatalog = name;
        return builder.ConnectionString;
    }

    static async Task<string> Tables(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select TABLE_SCHEMA + '.' + TABLE_NAME from INFORMATION_SCHEMA.TABLES order by 1";
        var names = new StringBuilder();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.AppendLine(reader.GetString(0));
        }

        return names.ToString();
    }

    [Test]
    public async Task ItRefusesToDropAnythingButLocalDb()
    {
        var run = await HostProcess.Run(
            project,
            new Dictionary<string, string?>
            {
                // Nothing is listening there, and nothing is asked of it: the refusal comes first.
                [$"ConnectionStrings:{BrindleDatabase.ConnectionName}"] = "Server=tcp:brindle.invalid;Database=Brindle;Connect Timeout=1",
                ["Brindle:Reset"] = "true"
            });

        await Assert.That(run.ExitCode).IsEqualTo(1);
        await Assert.That(run.Output).Contains("refused for anything but LocalDB");
    }

    static async Task<int> Keys(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from SigningKeys";
        return (int) (await command.ExecuteScalarAsync())!;
    }

    // Every table and view, column by column, as text.
    static async Task<string> Schema(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            select
                t.TABLE_TYPE,
                c.TABLE_NAME,
                c.COLUMN_NAME,
                c.DATA_TYPE,
                c.CHARACTER_MAXIMUM_LENGTH,
                c.NUMERIC_PRECISION,
                c.NUMERIC_SCALE,
                c.IS_NULLABLE
            from INFORMATION_SCHEMA.COLUMNS c
            join INFORMATION_SCHEMA.TABLES t on t.TABLE_NAME = c.TABLE_NAME and t.TABLE_SCHEMA = c.TABLE_SCHEMA
            where c.TABLE_NAME <> '__EFMigrationsHistory'
            order by c.TABLE_NAME, c.ORDINAL_POSITION
            """;

        var builder = new StringBuilder();
        string? table = null;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var name = reader.GetString(1);
            if (name != table)
            {
                if (table is not null)
                {
                    builder.AppendLine();
                }

                table = name;
                builder.AppendLine(reader.GetString(0) == "VIEW" ? $"view {name}" : $"table {name}");
            }

            var type = reader.GetString(3);
            var detail = type switch
            {
                "nvarchar" or "varchar" or "varbinary" => reader.GetInt32(4) == -1 ? "(max)" : $"({reader.GetInt32(4)})",
                "decimal" => $"({reader.GetByte(5)},{reader.GetInt32(6)})",
                _ => ""
            };
            var nullable = reader.GetString(7) == "YES" ? ", null" : "";
            builder.AppendLine($"  {reader.GetString(2)}: {type}{detail}{nullable}");
        }

        return builder.ToString();
    }
}
