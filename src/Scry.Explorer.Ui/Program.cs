class Program
{
    static Task Main(string[] args)
    {
        var builder = WebAssemblyHostBuilder.CreateDefault(args);
        builder.RootComponents.Add<App>("#app");
        builder.RootComponents.Add<HeadOutlet>("head::after");

        // Base address is the route the explorer is served under (e.g. /scry/), so "introspect" resolves
        // to the server's introspection endpoint.
        builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new(builder.HostEnvironment.BaseAddress) });

        return builder.Build().RunAsync();
    }
}
