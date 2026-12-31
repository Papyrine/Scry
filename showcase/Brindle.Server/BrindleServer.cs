namespace Brindle.Server;

/// <summary>What every Brindle host registers, so that each host's own startup is only what is its own.</summary>
public static class BrindleServer
{
    /// <summary>
    /// The cookie a sign-in is kept in: whoever last chose who to be, for a request that names
    /// nobody. <see cref="TabSignIn"/> keeps one beside it for each person, under this name and theirs.
    /// </summary>
    public const string SessionCookie = "brindle-session";

    /// <summary>The scheme every endpoint is held to: a person's cookie or an agent's key, whichever was sent.</summary>
    public const string SignIn = "Brindle";

    /// <summary>
    /// The database, the sign-in, and Scry over the model with every policy in place.
    /// </summary>
    /// <param name="scry">What this host adds to the shared setup: its transports, its limits.</param>
    public static IHostApplicationBuilder AddBrindle(this IHostApplicationBuilder builder, Action<ScryOptions>? scry = null)
    {
        var services = builder.Services;
        var connection = builder.Configuration.GetConnectionString(BrindleDatabase.ConnectionName) ?? BrindleDatabase.LocalConnection;

        services.AddScoped<CurrentCaller>();

        // The interceptor reports what this context saves, so that the live queries reading those rows
        // are asked again at once. Resolved, not constructed: AddScry registers it.
        //
        // Pooled: a request is handed a context another request has finished with, reset, in place
        // of a new one with its services set up again. The context holds nothing of its own but its
        // options, which is what makes it safe to hand on.
        services.AddDbContextPool<ClaimsContext>(
            (provider, options) => options
                .UseBrindle(connection)
                .AddInterceptors(provider.GetRequiredService<ScryChangeInterceptor>()));

        AddSignIn(services);

        // What failed, in this host's log: Scry tells the client nothing and keeps no log of its own.
        services.AddSingleton<IScryAuditor, FailureLog>();

        // And a line for everything asked, for whoever is watching the host run.
        services.AddSingleton<IScryAuditor, RequestLog>();

        // And a count of who is asking by the release their client was built from, which is what
        // says when something an old release reads can go.
        services.AddSingleton<ClientReleases>();
        services.AddSingleton<IScryAuditor>(_ => _.GetRequiredService<ClientReleases>());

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
                _.UseBrindleRecord(builder.Configuration, builder.Environment);
                scry?.Invoke(_);
            });

        return builder;
    }

    /// <summary>
    /// The sign-in alone, with the database its keys are kept in: for a host that answers people and
    /// serves no queries, which is the audit host. A cookie any node wrote is read here too.
    /// </summary>
    public static IHostApplicationBuilder AddBrindleSignIn(this IHostApplicationBuilder builder)
    {
        builder.AddBrindleData();
        builder.Services.AddScoped<CurrentCaller>();
        AddSignIn(builder.Services);
        return builder;
    }

    static void AddSignIn(IServiceCollection services)
    {
        services.AddHttpContextAccessor();

        // Before the sign-in that depends on it: any node must be able to read a cookie any node wrote.
        services.AddDatabaseKeys();

        var schemes = services.AddAuthentication(SignIn);

        // begin-snippet: brindleSignInSchemes
        // A person holds a cookie and an agent holds a key. A browser several people are signed in
        // to holds a cookie for each, and its tabs say whose they are. What a request carries says
        // which of the three checks it, and everything after that reads one principal.
        schemes.AddPolicyScheme(SignIn, null, _ => _.ForwardDefaultSelector = Scheme);
        schemes.AddScheme<AuthenticationSchemeOptions, AgentKeys>(AgentKeys.SchemeName, null);
        schemes.AddCookie(Cookie);
        schemes.AddCookie(
            TabSignIn.SchemeName,
            _ =>
            {
                Cookie(_);
                _.CookieManager = new TabCookies();
            });
        // end-snippet

        services.AddAuthorization();
    }

    static string Scheme(HttpContext context)
    {
        if (AgentKeys.Carried(context.Request))
        {
            return AgentKeys.SchemeName;
        }

        if (TabSignIn.Named(context.Request) is not null)
        {
            return TabSignIn.SchemeName;
        }

        return CookieAuthenticationDefaults.AuthenticationScheme;
    }

    static void Cookie(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = SessionCookie;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        // Every caller here is a client of an API, so being signed out is a status to handle and
        // never a page to be sent to.
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// The database alone, for a host that answers nobody: the worker, which is handed work the API
    /// has already checked, and needs neither a sign-in nor Scry to do it.
    /// </summary>
    public static IHostApplicationBuilder AddBrindleData(this IHostApplicationBuilder builder)
    {
        var connection = builder.Configuration.GetConnectionString(BrindleDatabase.ConnectionName) ?? BrindleDatabase.LocalConnection;
        builder.Services.AddDbContextPool<ClaimsContext>(_ => _.UseBrindle(connection));
        return builder;
    }
}
