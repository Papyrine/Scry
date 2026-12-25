namespace Brindle.Server;

/// <summary>What every Brindle host registers, so that each host's own startup is only what is its own.</summary>
public static class BrindleServer
{
    /// <summary>The cookie a sign-in is kept in.</summary>
    public const string SessionCookie = "brindle-session";

    /// <summary>
    /// The database, the sign-in, and Scry over the model with every policy in place.
    /// </summary>
    /// <param name="scry">What this host adds to the shared setup: its transports, its limits.</param>
    public static IHostApplicationBuilder AddBrindle(this IHostApplicationBuilder builder, Action<ScryOptions>? scry = null)
    {
        var services = builder.Services;
        var connection = builder.Configuration.GetConnectionString(BrindleDatabase.ConnectionName) ?? BrindleDatabase.LocalConnection;

        services.AddHttpContextAccessor();
        services.AddScoped<CurrentCaller>();

        // The interceptor reports what this context saves, so that the live queries reading those rows
        // are asked again at once. Resolved, not constructed: AddScry registers it.
        services.AddDbContext<ClaimsContext>(
            (provider, options) => options
                .UseBrindle(connection)
                .AddInterceptors(provider.GetRequiredService<ScryChangeInterceptor>()));

        // Before the sign-in that depends on it: any node must be able to read a cookie any node wrote.
        services.AddDatabaseKeys();

        services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(
                _ =>
                {
                    _.Cookie.Name = SessionCookie;
                    _.Cookie.HttpOnly = true;
                    _.Cookie.SameSite = SameSiteMode.Strict;
                    _.ExpireTimeSpan = TimeSpan.FromHours(8);
                    _.SlidingExpiration = true;

                    // Every caller here is a client of an API, so being signed out is a status to
                    // handle and never a page to be sent to.
                    _.Events.OnRedirectToLogin = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    };
                    _.Events.OnRedirectToAccessDenied = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return Task.CompletedTask;
                    };
                });
        services.AddAuthorization();

        // What failed, in this host's log: Scry tells the client nothing and keeps no log of its own.
        services.AddSingleton<IScryAuditor, FailureLog>();

        // Read here and not inside the options: a node that cannot page with the others should
        // refuse to start, and say why, before it has registered anything.
        var key = SharedKey.Read(builder.Configuration, builder.Environment);

        services.AddBrindleCommands();

        services.AddScry<ClaimsContext>(
            _ =>
            {
                BrindleScry.Configure(_);
                _.UseBrindleCommands(builder.Configuration);
                _.CursorKey = key;
                scry?.Invoke(_);
            });

        return builder;
    }

    /// <summary>
    /// The database alone, for a host that answers nobody: the worker, which is handed work the API
    /// has already checked, and needs neither a sign-in nor Scry to do it.
    /// </summary>
    public static IHostApplicationBuilder AddBrindleData(this IHostApplicationBuilder builder)
    {
        var connection = builder.Configuration.GetConnectionString(BrindleDatabase.ConnectionName) ?? BrindleDatabase.LocalConnection;
        builder.Services.AddDbContext<ClaimsContext>(_ => _.UseBrindle(connection));
        return builder;
    }
}
