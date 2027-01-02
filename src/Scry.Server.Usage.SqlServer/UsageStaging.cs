/// <summary>
/// One write's entries, as the rows of the three temporary tables <see cref="ScrySqlServerUsageStore"/>
/// merges from.
/// </summary>
/// <remarks>
/// A query is as long as somebody wrote it, and a key is at most 900 bytes. So a row is known by the
/// hash of what it holds, with its client's stamp in it, and two nodes that saw one query write one row.
/// </remarks>
static class UsageStaging
{
    const string stamp = "nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL";

    /// <summary>Makes the tables. Without a parameter, or they would end with the statement.</summary>
    public const string Create =
        $"""
         CREATE TABLE #Clients ([Stamp] {stamp} PRIMARY KEY, [Incomplete] bit NOT NULL);
         CREATE TABLE #Shapes
         (
             [Key] binary(32) NOT NULL PRIMARY KEY,
             [Place] int NOT NULL,
             [Stamp] {stamp},
             [Kind] varchar(20) NOT NULL,
             [Shape] nvarchar(max) NOT NULL,
             [Size] int NOT NULL,
             [First] date NULL,
             [Last] date NULL,
             [Count] bigint NOT NULL,
             [Rows] int NOT NULL,
             [InValues] int NOT NULL,
             [Nodes] int NOT NULL
         );
         CREATE TABLE #Conditions
         (
             [Shape] binary(32) NOT NULL,
             [Key] binary(32) NOT NULL,
             [Place] int NOT NULL,
             [Condition] nvarchar(max) NOT NULL,
             [Size] int NOT NULL,
             [First] date NULL,
             [Last] date NULL,
             [Count] bigint NOT NULL,
             PRIMARY KEY ([Shape], [Key])
         );
         """;

    /// <summary>The rows of each, under its name.</summary>
    public static IReadOnlyList<DataTable> Rows(IReadOnlyList<ScryUsageEntries> entries)
    {
        var clients = Table("#Clients", ("Stamp", typeof(string)), ("Incomplete", typeof(bool)));
        var shapes = Table(
            "#Shapes",
            ("Key", typeof(byte[])),
            ("Place", typeof(int)),
            ("Stamp", typeof(string)),
            ("Kind", typeof(string)),
            ("Shape", typeof(string)),
            ("Size", typeof(int)),
            ("First", typeof(DateTime)),
            ("Last", typeof(DateTime)),
            ("Count", typeof(long)),
            ("Rows", typeof(int)),
            ("InValues", typeof(int)),
            ("Nodes", typeof(int)));
        var conditions = Table(
            "#Conditions",
            ("Shape", typeof(byte[])),
            ("Key", typeof(byte[])),
            ("Place", typeof(int)),
            ("Condition", typeof(string)),
            ("Size", typeof(int)),
            ("First", typeof(DateTime)),
            ("Last", typeof(DateTime)),
            ("Count", typeof(long)));

        foreach (var entry in entries)
        {
            clients.Rows.Add(entry.Stamp, entry.Incomplete);
            foreach (var shape in entry.Shapes)
            {
                var kind = shape.Kind.ToString();
                var key = Hash(shape.Shape, $"{entry.Stamp}\n{kind}\n");
                shapes.Rows.Add(
                    key,
                    shapes.Rows.Count,
                    entry.Stamp,
                    kind,
                    shape.Shape,
                    shape.Shape.Length,
                    Day(shape.Seen.First),
                    Day(shape.Seen.Last),
                    shape.Seen.Count,
                    shape.Rows,
                    shape.InValues,
                    shape.Nodes);
                foreach (var condition in shape.Conditions)
                {
                    conditions.Rows.Add(
                        key,
                        Hash(condition.Condition),
                        conditions.Rows.Count,
                        condition.Condition,
                        condition.Condition.Length,
                        Day(condition.Seen.First),
                        Day(condition.Seen.Last),
                        condition.Seen.Count);
                }
            }
        }

        return [clients, shapes, conditions];
    }

    static DataTable Table(string name, params ReadOnlySpan<(string Name, Type Type)> columns)
    {
        var table = new DataTable(name);
        foreach (var column in columns)
        {
            table.Columns.Add(column.Name, column.Type);
        }

        return table;
    }

    static byte[] Hash([Json] string sent, string under = "") =>
        SHA256.HashData(Encoding.UTF8.GetBytes(under + sent));

    static object Day(Date? day)
    {
        if (day is { } known)
        {
            return known.ToDateTime(TimeOnly.MinValue);
        }

        return DBNull.Value;
    }
}
