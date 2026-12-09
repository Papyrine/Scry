/// <summary>
/// What a client calls each kind of command in pending work: a label the application adds, made from
/// the command, or else the command's name and the row it acts on.
/// </summary>
public class CommandLabelsTests
{
    static RenameShiftFromAClient Rename => new()
    {
        Id = 1,
        Name = "Night"
    };

    static ScryCommandAttribute Model => ScryCommandModels.Of(typeof(RenameShiftFromAClient));

    static JsonElement Payload(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public async Task ACommandWithNoLabelIsCalledByItsNameAndRow()
    {
        var labels = new ScryCommandLabels();

        using (Assert.Multiple())
        {
            await Assert.That(labels.For(Rename, Model, ["1"])).IsEqualTo("RenameShift · Shift 1");
            await Assert.That(labels.For("RenameShift", "Shift", ["1", "2"], Payload("""{"id":1}"""))).IsEqualTo("RenameShift · Shift 1, 2");
            await Assert.That(labels.For("CreateShift", null, [], Payload("{}"))).IsEqualTo("CreateShift");
        }
    }

    [Test]
    public async Task ALabelIsMadeFromTheCommandOrItsPayload()
    {
        var labels = new ScryCommandLabels()
            .Add<RenameShiftFromAClient>(_ => $"Rename shift {_.Id} to {_.Name}");

        using (Assert.Multiple())
        {
            await Assert.That(labels.For(Rename, Model, ["1"])).IsEqualTo("Rename shift 1 to Night");
            await Assert.That(labels.For("RenameShift", "Shift", ["2"], Payload("""{"id":2,"name":"Late"}"""))).IsEqualTo("Rename shift 2 to Late");
        }
    }

    [Test]
    public async Task AddingALabelAgainReplacesIt()
    {
        var labels = new ScryCommandLabels()
            .Add<RenameShiftFromAClient>(_ => "first")
            .Add<RenameShiftFromAClient>(_ => "second");

        await Assert.That(labels.For(Rename, Model, ["1"])).IsEqualTo("second");
    }

    // A label is for a person to read: one that fails must not stop a command being listed.
    [Test]
    public async Task ALabelThatFailsFallsBackToTheNameAndRow()
    {
        var labels = new ScryCommandLabels()
            .Add<RenameShiftFromAClient>(_ => throw new InvalidOperationException("No label."));

        using (Assert.Multiple())
        {
            await Assert.That(labels.For(Rename, Model, ["1"])).IsEqualTo("RenameShift · Shift 1");
            await Assert.That(labels.For("RenameShift", "Shift", ["1"], Payload("""{"id":1,"name":"Night"}"""))).IsEqualTo("RenameShift · Shift 1");
        }
    }

    // An older server keeps no payload in its mailbox entries, and a newer client may have sent one this
    // client cannot read.
    [Test]
    public async Task APayloadThatIsMissingOrUnreadableFallsBackToTheNameAndRow()
    {
        var labels = new ScryCommandLabels()
            .Add<RenameShiftFromAClient>(_ => $"Rename shift {_.Id} to {_.Name}");

        using (Assert.Multiple())
        {
            await Assert.That(labels.For("RenameShift", "Shift", ["1"], null)).IsEqualTo("RenameShift · Shift 1");
            await Assert.That(labels.For("RenameShift", "Shift", ["1"], Payload("""{"id":"one"}"""))).IsEqualTo("RenameShift · Shift 1");
            await Assert.That(labels.For("RenameShift", "Shift", ["1"], Payload("null"))).IsEqualTo("RenameShift · Shift 1");
        }
    }

    [Test]
    public async Task TheContainersLabelsAreHandedToTheClient()
    {
        var services = new ServiceCollection();
        services.AddScryCommandLabels(_ => _.Add<RenameShiftFromAClient>(_ => "renamed"));
        services.AddScryClient("/api/query", _ => new HttpClient
        {
            BaseAddress = new("http://localhost")
        });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var client = scope.ServiceProvider.GetRequiredService<ScryClient>();

        await Assert.That(client.CommandLabels).IsSameReferenceAs(provider.GetRequiredService<ScryCommandLabels>());
    }
}
