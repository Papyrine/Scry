/// <summary>
/// What a node insists on before it will start. A node that started without it would answer most
/// requests and fail the ones another node began, which is a fault found by a customer.
/// </summary>
public class StartupTests
{
    // begin-snippet: brindleKeyRequired
    [Test]
    public async Task OutsideDevelopmentANodeWillNotStartWithoutTheSharedKey()
    {
        var builder = Builder("Production");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Configure(builder));

        await Assert.That(refused!.Message).Contains("Brindle:CursorKey is not set");
    }
    // end-snippet

    [Test]
    public async Task OnADevelopersMachineOneNodeNeedsNone()
    {
        var builder = Builder("Development");

        await Configure(builder);

        // Null is Scry's word for a key of the process's own.
        await using var app = builder.Build();
        await Assert.That(app.Services.GetRequiredService<ScryOptions>().CursorKey).IsNull();
    }

    [Test]
    [Arguments("Development", "not base64 at all")]
    [Arguments("Production", "not base64 at all")]

    // Base64, and five bytes of it.
    [Arguments("Production", "c2hvcnQ=")]
    public async Task AKeyOfTheWrongShapeIsRefusedEverywhere(string environment, string key)
    {
        var builder = Builder(environment);
        builder.Configuration["Brindle:CursorKey"] = key;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Configure(builder));

        await Assert.That(refused!.Message).Contains("must be 32 bytes in base64");
    }

    [Test]
    public async Task TheKeyANodeIsGivenIsTheOneScrySealsWith()
    {
        var key = Enumerable.Range(1, 32).Select(_ => (byte) _).ToArray();
        var builder = Builder("Production");
        builder.Configuration["Brindle:CursorKey"] = Convert.ToBase64String(key);

        await Configure(builder);

        await using var app = builder.Build();
        await Assert.That(app.Services.GetRequiredService<ScryOptions>().CursorKey!).IsEquivalentTo(key, CollectionOrdering.Matching);
    }

    // begin-snippet: brindleRecordRequired
    [Test]
    public async Task OutsideDevelopmentANodeWillNotStartWithNowhereToRecordWhatItSends()
    {
        var builder = Builder("Production");
        builder.Configuration["Brindle:CursorKey"] = Convert.ToBase64String(new byte[32]);
        builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = null;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Configure(builder));

        await Assert.That(refused!.Message).Contains("Nothing says where the record of what is sent is kept");
    }
    // end-snippet

    // Recording in the process, as the other tests do: what these are about is the key.
    static WebApplicationBuilder Builder(string environment)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions
            {
                EnvironmentName = environment
            });
        builder.Configuration[Brindle.Server.BrindleRecord.StoreSetting] = nameof(Brindle.Server.RecordStore.Memory);
        return builder;
    }

    static Task Configure(WebApplicationBuilder builder)
    {
        ApiHost.Configure(builder);
        return Task.CompletedTask;
    }
}
