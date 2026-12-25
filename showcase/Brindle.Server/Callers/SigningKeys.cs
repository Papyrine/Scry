using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;

namespace Brindle.Server;

/// <summary>The keys a sign-in is protected with, shared by every node through the database.</summary>
public static class SigningKeys
{
    /// <summary>
    /// Keeps the keys in the claims database, under one application name: Data Protection also
    /// isolates applications from one another by name, and the default name is the folder a host
    /// runs from, which two nodes need not share.
    /// </summary>
    // begin-snippet: brindleDatabaseKeys
    public static IServiceCollection AddDatabaseKeys(this IServiceCollection services)
    {
        services
            .AddDataProtection()
            .SetApplicationName("Brindle");
        services
            .AddOptions<KeyManagementOptions>()
            .Configure<IServiceScopeFactory>((options, scopes) => options.XmlRepository = new DatabaseKeys(scopes));
        return services;
    }
    // end-snippet

    /// <summary>
    /// Writes the first key, where the database has none. The migrator's job, before any node starts.
    /// </summary>
    /// <remarks>
    /// A node with no key to use makes one. Two nodes asked for their first sign-in in the same
    /// moment each find none and each make one, and from then on each protects with a key the other
    /// read too early to know: a caller signed in on one is signed out on the next. That is exactly
    /// what a first deployment behind a load balancer does. With the key already there, every node
    /// starts with the same one. Later keys are no such race: Data Protection writes a new key days
    /// before it is used, which is long enough for every node to have read it.
    /// </remarks>
    // begin-snippet: brindleFirstKey
    public static void EnsureFirst(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ClaimsContext>(_ => _.UseBrindle(connectionString));
        services.AddDatabaseKeys();
        using var provider = services.BuildServiceProvider();

        // Protecting anything makes Data Protection settle on a key to use, which is where it makes
        // one if there is none.
        provider
            .GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Brindle.FirstKey")
            .Protect([0]);
    }
    // end-snippet
}
