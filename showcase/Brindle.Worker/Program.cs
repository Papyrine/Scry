using Brindle.Server;

// begin-snippet: brindleWorker
var builder = WebApplication.CreateBuilder(args);

// The claims database, and nothing of who is asking: the API checked that before it handed the
// work on.
builder.AddBrindleData();
builder.AddBrindleMessaging(MessagingRole.Worker);
builder.AddBrindleHealth();
builder.AddBrindleTelemetry("brindle-worker");

var app = builder.Build();
app.MapBrindleHealth();

await app.RunAsync();
// end-snippet
