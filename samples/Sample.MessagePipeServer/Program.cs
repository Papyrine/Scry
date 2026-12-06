// A Scry server whose nodes tell each other what they wrote through MessagePipe. Run it twice, watch
// one node with the console client, write to the other — see BackplaneHost for the commands. The
// transport under MessagePipe here is Redis, so it needs one: docker run -p 6379:6379 redis
var builder = WebApplication.CreateBuilder(args);
var database = await BackplaneHost.Database(args, "Sample.MessagePipeServer");
var services = builder.Services;
BackplaneHost.AddData(services, database);

// begin-snippet: sampleMessagePipeBackplane
// MessagePipe and a distributed transport for it, registered as a host that uses MessagePipe for
// anything else already has them. Scry asks for neither by name: it resolves MessagePipe's
// distributed publisher and subscriber, and whichever transport backs them is the one used.
services
    .AddMessagePipe(_ => _.EnableAutoRegistration = false)
    .AddRedis(ConnectionMultiplexer.Connect(builder.Configuration["Redis"] ?? "localhost:6379"));

services.AddScry<SampleContext>(
    _ =>
    {
        // The setup the backplane samples share: what the model needs, live queries and commands on,
        // and the poll off, so a change from the other node can only have come over the backplane.
        // A real deployment leaves the poll on, to cover a message the backplane drops.
        BackplaneHost.Configure(_);
        _.UseMessagePipeBackplane();
    });
// end-snippet

var app = builder.Build();
BackplaneHost.Map(app);
await app.RunAsync();
