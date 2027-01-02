/// <summary>
/// What the clients of each release still out there send. Every request a generated client sends carries
/// the stamp of the contract it was generated from, and Scry keeps what each of those asks for, with
/// every value taken out. This is how "does anyone still read this?" is answered before it is taken
/// away.
/// </summary>
/// <remarks>
/// A stamp is a claim, and nothing is decided by it. A client can send any stamp it likes, and all it
/// changes is which release a query is listed under.
/// </remarks>
static class ClientReleases
{
    /// <summary>
    /// The release this code is, and what its clients are known by. Raised with the contract's, which a
    /// test holds it to.
    /// </summary>
    public const string Current = "v3";

    // begin-snippet: brindleClientReleases
    public static void UseBrindleClientUsage(this ScryOptions options, IConfiguration configuration)
    {
        if (BrindleMessaging.InMemory(configuration))
        {
            var store = new ScryMemoryUsageStore();
            foreach (var (release, description) in Released())
            {
                store.AddClient(description, release);
            }

            options.UseClientUsage(store, Labelled);
            return;
        }

        // Beside the mailbox and not the claims: it is written every few minutes, and a write to the
        // claims database costs every client its next 304. The migrator made the tables.
        options.UseSqlServerClientUsage(
            BrindleMessaging.Connection(configuration),
            _ => _.CreateTables = false,
            Labelled);
    }

    static void Labelled(ScryClientUsageOptions usage) =>
        usage.Release = Current;

    /// <summary>
    /// Makes the tables, and makes known every release there has been. A server describes its own as it
    /// starts, so this is for a database that is newer than they are.
    /// </summary>
    public static async Task EnsureCreated(string connection, Cancel cancel = default)
    {
        var store = new ScrySqlServerUsageStore(
            new()
            {
                ConnectionString = connection
            });
        await store.EnsureCreatedAsync(cancel);
        foreach (var (release, description) in Released())
        {
            await store.SaveDescription(description, release, cancel);
        }
    }
    // end-snippet

    // Every contract is kept as files when it ships, and the one that says what its server was is built
    // into this assembly under its folder's name.
    static IEnumerable<(string Release, ScryIntrospection Description)> Released()
    {
        const string prefix = "Brindle.Server.Contracts.";
        var assembly = typeof(ClientReleases).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(_ => _.StartsWith(prefix, StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            yield return (name[prefix.Length..], ScryJson.DeserializeIntrospection(reader.ReadToEnd()));
        }
    }
}
