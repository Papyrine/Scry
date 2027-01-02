using Airport;
using Microsoft.EntityFrameworkCore;
using ScryQuery = Scry.Generated.ScryQuery;

/// <summary>A server over the airport model and a database of its own, and a client of it over HTTP.</summary>
public abstract class AirportHost :
    IAsyncInitializer,
    IAsyncDisposable
{
    WebApplication app = null!;
    IAsyncDisposable database = null!;

    public ScryClient Client { get; private set; } = null!;

    public ScryQuery Query { get; private set; } = null!;

    public HttpClient Http { get; private set; } = null!;

    public ScryProcessor Processor => app.Services.GetRequiredService<ScryProcessor>();

    /// <summary>Makes the database, and registers the context and Scry over it.</summary>
    protected abstract Task<IAsyncDisposable> Register(IServiceCollection services);

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        database = await Register(builder.Services);
        builder.Services.AddScoped<ICommandHandler<RescheduleFlight, Rescheduled>, RescheduleHandler>();

        app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();

        Http = app.GetTestClient();
        Client = ScryClient.ForHttp(Http, "/api/query");
        Query = new(Client);
    }

    protected static void Configure(ScryOptions options)
    {
        options.UseNodaTime();
        options.MaxPageSize = 100;
        options.MaxPendingCommands = 10;
        options.ModelAssembly = typeof(AirportContext).Assembly;
        options.AddPocoSource(_ => Seed.Readings);
        options.AddMaskPolicy<Flight, CrewPolicy>(_ => _.CrewCalled);
        options.AddAttachmentPolicy<ClosedDay, AnyonePolicy>();
    }

    /// <summary>
    /// A request as it is, for what the client refuses to write, and the message it is refused with.
    /// </summary>
    public async Task<string> Refusal(QueryRequest request)
    {
        using var content = new StringContent(JsonSerializer.Serialize(request, ScryJson.Options), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync("/api/query", content);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        return (await response.Content.ReadFromJsonAsync<ScryError>(ScryJson.Options))!.Error;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await app.StopAsync();
        await app.DisposeAsync();
        await database.DisposeAsync();
    }

    // By the row, so that the rows it hides are decided in the database.
    class CrewPolicy :
        IMaskPolicy<Flight>
    {
        public Expression<Func<Flight, bool>> Visible(ScryPolicyContext context) =>
            _ => _.GateId == 1;
    }

    class AnyonePolicy :
        IAttachmentPolicy<ClosedDay>
    {
        public bool Authorize(ScryAttachmentContext context) =>
            true;
    }

    class RescheduleHandler(AirportContext context) :
        ICommandHandler<RescheduleFlight, Rescheduled>
    {
        public async Task<Rescheduled> Handle(RescheduleFlight command, ScryCommandContext scry, Cancel cancel)
        {
            var flight = await EntityFrameworkQueryableExtensions.SingleAsync(context.Flights, _ => _.Id == command.Id, cancel);
            flight.Departs = command.Departs;
            flight.Day = command.Departs.Date;
            flight.Boards = command.Boards ?? flight.Boards;
            flight.Scheduled = command.Scheduled ?? flight.Scheduled;
            await context.SaveChangesAsync(cancel);
            return new()
            {
                Day = flight.Day,
                Departs = flight.Departs,
                Scheduled = flight.Scheduled,
                LastReminder = command.Reminders.Count == 0 ? null : command.Reminders.Max()
            };
        }
    }
}

/// <summary>SQL Server through the community's NodaTime plugin.</summary>
public class PluginHost :
    AirportHost
{
    static SqlInstance<AirportContext> instance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: Seed.Fill,
        storage: Storage.FromSuffix<AirportContext>("NodaTime"),
        sqlOptionsBuilder: _ => _.UseNodaTime());

    protected override async Task<IAsyncDisposable> Register(IServiceCollection services)
    {
        var database = await instance.Build(databaseSuffix: Guid.NewGuid().ToString("N"));

        services.AddDbContext<AirportContext>(_ => _.UseSqlServer(database.ConnectionString, sql => sql.UseNodaTime()));
        services.AddScry<AirportContext>(Configure);
        return database;
    }
}

/// <summary>SQL Server through a value converter for each type.</summary>
public class ConverterHost :
    AirportHost
{
    static SqlInstance<ConvertedAirportContext> instance = new(
        constructInstance: _ => new(_.Options),
        buildTemplate: Seed.Fill,
        storage: Storage.FromSuffix<ConvertedAirportContext>("NodaTimeConverted"));

    protected override async Task<IAsyncDisposable> Register(IServiceCollection services)
    {
        var database = await instance.Build(databaseSuffix: Guid.NewGuid().ToString("N"));

        services.AddDbContext<ConvertedAirportContext>(_ => _.UseSqlServer(database.ConnectionString));
        services.AddScoped<AirportContext>(_ => _.GetRequiredService<ConvertedAirportContext>());
        services.AddScry<ConvertedAirportContext>(Configure);
        return database;
    }
}
