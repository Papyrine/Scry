using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Brindle.Server;

/// <summary>Where the record of what was sent is kept.</summary>
public enum RecordStore
{
    /// <summary>Nothing is recorded. A developer's one node, and nowhere else.</summary>
    Off,

    /// <summary>In the process, and gone with it. The tests in one process.</summary>
    Memory,

    /// <summary>In SQL Server, in a database of its own.</summary>
    SqlServer
}

/// <summary>
/// The disclosure audit: a record of every row and value this server has sent, and to whom. An
/// insurer is asked "who has seen this person's file?", by the person and by a regulator, and this
/// is what answers it.
/// </summary>
public static class BrindleRecord
{
    /// <summary>The setting that picks the store, where the connection string alone does not.</summary>
    public const string StoreSetting = "Record:Store";

    /// <summary>The setting holding the key addresses in the record are made under.</summary>
    public const string KeySetting = "Brindle:RecordKey";

    /// <summary>The setting naming a folder for a journal in front of the store.</summary>
    public const string JournalSetting = "Record:Journal";

    /// <summary>The claim an agent's sign-in carries: what is asking, on the caller's behalf.</summary>
    public const string AgentClaim = "brindle:agent";

    /// <summary>Where the audit host serves the record's explorer. The gateway forwards it there.</summary>
    public const string ExplorerRoute = "/audit";

    /// <summary>
    /// The record, for a host that reads it and writes none of it: the audit host. Told what the
    /// nodes are told, so that it finds what they wrote.
    /// </summary>
    public static IHostApplicationBuilder AddBrindleRecordReader(this IHostApplicationBuilder builder)
    {
        var configuration = builder.Configuration;
        builder.Services.AddSqlServerDisclosureRecord(
            Connection(configuration),
            _ =>
            {
                _.CreateTables = false;
                _.Clock = DeskClocks.From(configuration, TimeProvider.System);
            },
            _ => Settings(_, configuration));
        return builder;
    }

    /// <summary>
    /// Which store a host's configuration asks for: the one it names, and otherwise SQL Server where
    /// the record's database is named and nothing where it is not.
    /// </summary>
    public static RecordStore Store(IConfiguration configuration)
    {
        if (configuration[StoreSetting] is {Length: > 0} named)
        {
            return Enum.Parse<RecordStore>(named, ignoreCase: true);
        }

        if (configuration.GetConnectionString(BrindleDatabase.RecordConnectionName) is null)
        {
            return RecordStore.Off;
        }

        return RecordStore.SqlServer;
    }

    /// <summary>The record's database, for a host whose store is SQL Server.</summary>
    public static string Connection(IConfiguration configuration) =>
        configuration.GetConnectionString(BrindleDatabase.RecordConnectionName) ??
        throw new InvalidOperationException(
            $"ConnectionStrings:{BrindleDatabase.RecordConnectionName} is not set, and the record is kept in SQL Server. " +
            "It names a database of its own: beside the claims every recorded answer would be a write there, " +
            "and no client would ever be told its copy still stands.");

    /// <summary>
    /// What every host that touches the record is told about it, whether it writes the record or
    /// only reads it: the audit host passes the same settings, so that it makes the addresses the
    /// nodes made.
    /// </summary>
    // begin-snippet: brindleRecordSettings
    public static void Settings(ScryDisclosureOptions audit, IConfiguration configuration)
    {
        audit.Node = Node.Name(configuration);

        // Timed by the desk's clock, so a test that pins the desk pins the record with it.
        audit.Clock = DeskClocks.From(configuration, TimeProvider.System);

        // An address outlives the content it names: it is what is left of an erased value. Under a
        // key, nobody without the key can confirm a guess at what a short value was.
        if (configuration[KeySetting] is {Length: > 0} key)
        {
            audit.AddressKey = Convert.FromBase64String(key);
        }

        // What asked on the caller's behalf, where something did. Read from the sign-in, which for
        // an agent is the key it was issued, and never from anything the request says of itself.
        audit.Agent = _ => _.GetService<IHttpContextAccessor>()?.HttpContext?.User.FindFirst(AgentClaim)?.Value;
    }
    // end-snippet

    /// <summary>Turns the audit on over Brindle's model, in the store the configuration asks for.</summary>
    public static void UseBrindleRecord(this ScryOptions options, IConfiguration configuration, IHostEnvironment environment)
    {
        var store = Store(configuration);
        if (store == RecordStore.Off)
        {
            // One node on a developer's machine may run with no record. Anything deployed may not:
            // a claims desk that cannot say who read a file is one with a finding against it.
            if (environment.IsDevelopment())
            {
                return;
            }

            throw new InvalidOperationException(
                $"Nothing says where the record of what is sent is kept. Name its database in " +
                $"ConnectionStrings:{BrindleDatabase.RecordConnectionName}, or set {StoreSetting} to {nameof(RecordStore.Memory)} for a test.");
        }

        if (store == RecordStore.Memory)
        {
            var memory = new ScryMemoryDisclosureStore(DeskClocks.From(configuration, TimeProvider.System));
            options.UseDisclosureAudit(
                _ => memory,
                _ =>
                {
                    _.TryAddSingleton(memory);
                    _.TryAddSingleton<IScryDisclosureReader>(memory);
                    _.TryAddSingleton<IScryDisclosureEraser>(memory);
                },
                _ => Audit(_, configuration));
            return;
        }

        // begin-snippet: brindleRecordStore
        options.UseSqlServerDisclosureAudit(
            Connection(configuration),
            _ => Kept(_, configuration),
            _ => Audit(_, configuration));
        // end-snippet
    }

    /// <summary>
    /// Makes the record's tables, in a database that is already there. The migrator's job: a node is
    /// told not to, and so needs no right to.
    /// </summary>
    public static async Task EnsureCreated(string connection)
    {
        await using var store = new ScrySqlServerDisclosureStore(
            new()
            {
                ConnectionString = connection,
                DrainInterval = null
            });
        await store.EnsureCreatedAsync();
    }

    /// <summary>How the record is kept in SQL Server, by the nodes that write it.</summary>
    // begin-snippet: brindleRecordKept
    public static void Kept(ScrySqlServerDisclosureOptions store, IConfiguration configuration)
    {
        // The migrator makes the tables, under a login that may. A node's login may only write rows.
        store.CreateTables = false;
        store.Clock = DeskClocks.From(configuration, TimeProvider.System);

        // Kept as a log is: a segment a month, and seven years of them, which is how long a claim's
        // file has to be kept. The oldest is then dropped whole.
        store.RollAfter = TimeSpan.FromDays(30);
        store.Keep = 84;
    }
    // end-snippet

    // begin-snippet: brindleRecordScope
    static void Audit(ScryDisclosureOptions audit, IConfiguration configuration)
    {
        Settings(audit, configuration);

        // Reference data, the same for everyone and about no one: an answer of nothing else is sent
        // as it would be with the audit off, and can be cached as it was.
        audit.Exclude<Region>();
        audit.Exclude<CoverType>();
        audit.Exclude<CatastropheEvent>();
        audit.Exclude<Freeze>();
        audit.Exclude<ServicePromise>();

        // A view has no key, and a row sent from one is recorded by what identifies it.
        audit.Key<RegionWorkload>(_ => _.Region);

        // Which version of a claim was sent: its row version, read beside its key and never sent.
        audit.Version<Claim>(_ => _.Version);

        // A node's own disk in front of the store, where a folder is named for it: an answer then
        // waits on a flush to that disk and not on the record's database.
        if (configuration[JournalSetting] is {Length: > 0} folder)
        {
            audit.UseJournal(folder);
        }
    }
    // end-snippet
}
