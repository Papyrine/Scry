using Microsoft.Data.SqlClient;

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
}
