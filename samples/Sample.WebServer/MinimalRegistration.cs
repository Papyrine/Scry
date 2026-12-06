// The least a host of the sample model registers: its context, Scry with what the model itself
// requires, and the endpoint. Compiled and never run: Program is the sample as it runs, with every
// feature on. This is what the readme and getting-started.md show.
static class MinimalRegistration
{
    public static WebApplication Build(string[] args, string connectionString)
    {
        var builder = WebApplication.CreateBuilder(args);

        // begin-snippet: minimalServerRegistration
        var services = builder.Services;
        services.AddDbContext<SampleContext>(_ => _.UseSqlServer(connectionString));
        services.AddScry<SampleContext>(_ =>
        {
            // begin-snippet: pocoSourceRegistration
            // Holiday is a [QueryablePoco]: it has no table, so the server is given its rows.
            _.AddPocoSource(Holiday.Seed());
            // end-snippet

            // Department.Handbook and Employee.Photo are [Attachment]s, and each needs a policy
            // saying who may fetch it.
            _.AddAttachmentPolicy<Department, HandbookPolicy>();
            _.AddAttachmentPolicy<Employee, PhotoPolicy>();
        });
        // end-snippet

        services.AddAuthorization();
        var app = builder.Build();

        // begin-snippet: minimalMapScry
        // Behind the app's own authentication: Scry adds none.
        app.MapScry("/api/query").RequireAuthorization();
        // end-snippet

        return app;
    }
}
