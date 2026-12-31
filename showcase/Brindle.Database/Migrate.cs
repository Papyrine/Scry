namespace Brindle.Database;

/// <summary>
/// Bringing a database up to the schema this build expects. What the migrator runs before a release
/// takes traffic, and what the tests build their template with, so that both are the same schema.
/// </summary>
public static class Migrate
{
    /// <summary>Creates the database where there is none, then applies every migration it has not had.</summary>
    public static Task Run(ClaimsContext context, Cancel cancel = default) =>
        context.Database.MigrateAsync(cancel);

    /// <summary>
    /// Creates an empty database with that connection string's name, where there is none. For the
    /// databases this application uses and EF Core does not own: the disclosure record's.
    /// </summary>
    public static async Task EnsureExists(string connectionString, Cancel cancel = default)
    {
        // Asked of the database itself first. A platform that makes the databases makes the migrator
        // a user in each of them and nobody in master, where the question below would be refused.
        if (await Exists(connectionString, cancel))
        {
            return;
        }

        var builder = new SqlConnectionStringBuilder(connectionString);
        var name = builder.InitialCatalog;
        builder.InitialCatalog = "master";

        await using var connection = new SqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancel);
        await using var command = connection.CreateCommand();

        // A database name cannot be a parameter, so it is quoted as an identifier.
        command.CommandText = $"if db_id(@name) is null create database [{name.Replace("]", "]]")}]";
        command.Parameters.AddWithValue("@name", name);
        await command.ExecuteNonQueryAsync(cancel);
    }

    // begin-snippet: brindleDatabaseExists
    static async Task<bool> Exists(string connectionString, Cancel cancel)
    {
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            // A pool remembers a refused connection against its connection string for some seconds,
            // and whoever opened the database next, a moment after it was made, would be told the same.
            Pooling = false
        };

        await using var connection = new SqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(cancel);
            return true;
        }

        // 4060 is "cannot open database", which is what a missing one answers. Anything else is a
        // failure of its own, and is the caller's to hear.
        catch (SqlException exception) when (exception.Number == 4060)
        {
            return false;
        }
    }
    // end-snippet
}
