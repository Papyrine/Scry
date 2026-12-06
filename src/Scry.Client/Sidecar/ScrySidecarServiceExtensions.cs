namespace Scry;

/// <summary>Registration for the debug sidecar.</summary>
public static class ScrySidecarServiceExtensions
{
    /// <summary>
    /// Registers the sidecar's store, options, and capture handler. Two things remain for the app:
    /// attach <see cref="ScrySidecarHandler"/> to the named client its <see cref="ScryClient"/> is built
    /// from (for a client named <c>scry</c>,
    /// <c>services.AddHttpClient("scry").AddHttpMessageHandler&lt;ScrySidecarHandler&gt;()</c>),
    /// and render <see cref="ScrySidecar"/> once, above the router.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The handler is attached by the app rather than here so this package does not acquire
    /// <c>Microsoft.Extensions.Http</c> — and so the sidecar observes exactly the client the app
    /// points it at, not every <see cref="HttpClient"/> in the container. Register it after any
    /// caching handler, so what it records is the real wire exchange rather than a replay. A client
    /// registered with the plain <c>AddScryClient(endpoint)</c> overload is built from the container's
    /// <see cref="HttpClient"/>, which has no handler pipeline, so the sidecar needs the named overload.
    /// </para>
    /// <para>
    /// For Blazor WebAssembly only. The captured exchanges are kept in a singleton, which in a
    /// server-rendered Blazor app is shared by every user of the process.
    /// </para>
    /// </remarks>
    public static IServiceCollection AddScrySidecar(
        this IServiceCollection services,
        Action<ScrySidecarOptions>? configure = null)
    {
        var options = new ScrySidecarOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<ScrySidecarStore>();
        services.AddTransient<ScrySidecarHandler>();
        return services;
    }
}
