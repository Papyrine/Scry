namespace Scry;

/// <summary>Registration helpers for the Scry client.</summary>
public static class ScryClientServiceExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        /// Registers a <see cref="ScryClient"/> that POSTs to <paramref name="endpoint"/> using the
        /// <see cref="HttpClient"/> registered in the container. Register your generated query entry point
        /// separately.
        /// </summary>
        /// <remarks>
        /// This takes whichever <see cref="HttpClient"/> the container happens to hold, which is what a
        /// Blazor WebAssembly app wants: there is exactly one, it points at the app's own origin, and it is
        /// backed by the browser rather than by a socket pool. Anywhere else — a WPF or Windows Forms app, a
        /// console tool, a service — a bare <see cref="HttpClient"/> registration is discouraged to begin
        /// with, and an ambient one may well belong to some other API, so use the overload that names the
        /// client Scry should use. A host with no scope of its own opens one for as long as it runs, since
        /// the client is registered scoped for the reason given on that overload. The container's
        /// <see cref="HttpClient"/> has no handler pipeline, so a WebAssembly app that adds a handler — the
        /// debug sidecar's, or the 304 cache's — uses the named overload too.
        /// </remarks>
        public IServiceCollection AddScryClient([Syntax(Syntax.Uri)] string endpoint)
        {
            services.AddScoped(_ => Labelled(_, ScryClient.ForHttp(_.GetRequiredService<HttpClient>(), endpoint)));
            return AddClientStores(services);
        }

        /// <summary>
        /// Registers a <see cref="ScryClient"/> that POSTs to <paramref name="endpoint"/> using the
        /// <see cref="HttpClient"/> that <paramref name="httpClient"/> resolves — typically a named client
        /// from <c>IHttpClientFactory</c>.
        /// </summary>
        /// <remarks>
        /// Naming the client keeps Scry's configuration — its base address, and any handler pipeline it
        /// needs — separate from every other HTTP call the application makes, and hands its handler
        /// lifetime to the factory. The factory is reached through the delegate rather than being a
        /// dependency of this package, so an application that does not otherwise want
        /// <c>Microsoft.Extensions.Http</c> does not acquire it by referencing Scry.
        /// <para>
        /// The client is registered scoped rather than transient. It records the schema stamp each response
        /// advertises and raises <see cref="ScryClient.SchemaStaleDetected"/> at most once, so a fresh
        /// instance per injection would reset that and never report drift. That is also why a typed client
        /// (<c>AddHttpClient&lt;ScryClient&gt;</c>) is the wrong shape here: the factory registers those
        /// transient. Its <see cref="ScryClient.PendingWork"/> is registered beside it, at the same lifetime.
        /// </para>
        /// </remarks>
        public IServiceCollection AddScryClient([Syntax(Syntax.Uri)] string endpoint,
            Func<IServiceProvider, HttpClient> httpClient)
        {
            services.AddScoped(_ => Labelled(_, ScryClient.ForHttp(httpClient(_), endpoint)));
            return AddClientStores(services);
        }

        /// <summary>
        /// Registers what each kind of command is called in pending work, for every
        /// <see cref="ScryClient"/> that <c>AddScryClient</c> registers: its
        /// <see cref="ScryClient.CommandLabels"/>.
        /// </summary>
        /// <param name="labels">Adds the labels, one command at a time.</param>
        public IServiceCollection AddScryCommandLabels(Action<ScryCommandLabels> labels)
        {
            var added = new ScryCommandLabels();
            labels(added);
            services.AddSingleton(added);
            return services;
        }
    }

    // The labels the container holds, where it holds any.
    static ScryClient Labelled(IServiceProvider services, ScryClient client)
    {
        if (services.GetService<ScryCommandLabels>() is { } labels)
        {
            client.CommandLabels = labels;
        }

        return client;
    }

    // Off the client rather than beside it, so a component injecting the store sees the commands of the
    // client it would be handed, for exactly as long as that client lives.
    static IServiceCollection AddClientStores(IServiceCollection services)
    {
        services.AddScoped(_ => _.GetRequiredService<ScryClient>().PendingWork);
        return services;
    }
}
