using Npgsql;

/// <summary>
/// The PostgreSQL server the mailbox tests run on beside SQL Server, named by the ScryPostgres
/// environment variable, a connection string, as for Scry.Server.Commands.Tests. Without it those
/// tests skip, except on CI, which starts the runner's PostgreSQL and sets it, so that a step that
/// failed to is a failure rather than a quiet skip. A run keeps its mailbox in a schema of its own in
/// the scry_tests database, made by the first node and dropped once the class is done; every test
/// calls as callers of its own, as on SQL Server.
/// </summary>
static class PostgresMailbox
{
    const string database = "scry_tests";
    static Lazy<Task<string>> made = new(Make);

    public static string Schema { get; } = $"t_{Guid.NewGuid():N}";

    // The tests' database, as a connection string; the test skips where there is no server.
    public static Task<string> Connection()
    {
        var server = Environment.GetEnvironmentVariable("ScryPostgres");
        if (string.IsNullOrEmpty(server))
        {
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            {
                throw new("CI starts the runner's PostgreSQL and sets ScryPostgres, which is not set.");
            }

            Skip.Test("Set the ScryPostgres environment variable to a PostgreSQL connection string to run this.");
        }

        return made.Value;
    }

    // How many commands the run's table holds for a caller.
    public static async Task<long> Kept(string caller)
    {
        await using var connection = new NpgsqlConnection(await made.Value);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM \"{Schema}\".commands WHERE caller = @caller;", connection);
        count.Parameters.AddWithValue("caller", caller);
        return (long) (await count.ExecuteScalarAsync())!;
    }

    // Drops the run's schema, where a test made it.
    public static async Task Drop()
    {
        if (!made.IsValueCreated || !made.Value.IsCompletedSuccessfully)
        {
            return;
        }

        await using var connection = new NpgsqlConnection(await made.Value);
        await connection.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{Schema}\" CASCADE;", connection);
        await drop.ExecuteNonQueryAsync();
    }

    // The tests' database, made where the server has none yet, and kept between runs.
    static async Task<string> Make()
    {
        var server = Environment.GetEnvironmentVariable("ScryPostgres")!;
        await using (var connection = new NpgsqlConnection(server))
        {
            await connection.OpenAsync();
            await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name;", connection);
            exists.Parameters.AddWithValue("name", database);
            if (await exists.ExecuteScalarAsync() is null)
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE {database};", connection);
                await create.ExecuteNonQueryAsync();
            }
        }

        return new NpgsqlConnectionStringBuilder(server)
        {
            Database = database
        }.ConnectionString;
    }
}
