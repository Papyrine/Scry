using Brindle.Api;

var builder = WebApplication.CreateBuilder(args);
ApiHost.Configure(builder);

var app = builder.Build();
ApiHost.Map(app);

await app.RunAsync();
