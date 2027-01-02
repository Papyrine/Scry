using NodaTime;

// Members typed as NodaTime's types, as the explorer meets them: spelled in introspection as NodaTime's
// own, which the page has to have before a query over them compiles, and which nothing else needs.
public class NodaTimeExplorerTests
{
    [ScryModel("Flight", "Id", "Booked", "Landed", "Day", "Boards", "Departs", "Scheduled")]
    public class FlightQueryModel
    {
        public int Id { get; init; }
        public Instant Booked { get; init; }
        public Instant? Landed { get; init; }
        public LocalDate Day { get; init; }
        public LocalTime Boards { get; init; }
        public LocalDateTime Departs { get; init; }
        public OffsetDateTime Scheduled { get; init; }
    }

    // The displays the server publishes for them (Scry.Tests' NodaTimeModelTests holds the server and the
    // generator to one another).
    static ScryIntrospection introspection = Describe(
        new("Booked", "global::NodaTime.Instant", NeedsNullDefault: false, IsNavigation: false),
        new("Landed", "global::NodaTime.Instant?", NeedsNullDefault: false, IsNavigation: false),
        new("Day", "global::NodaTime.LocalDate", NeedsNullDefault: false, IsNavigation: false),
        new("Boards", "global::NodaTime.LocalTime", NeedsNullDefault: false, IsNavigation: false),
        new("Departs", "global::NodaTime.LocalDateTime", NeedsNullDefault: false, IsNavigation: false),
        new("Scheduled", "global::NodaTime.OffsetDateTime", NeedsNullDefault: false, IsNavigation: false));

    static ScryIntrospection Describe(params ScryMemberInfo[] members) =>
        new(
            ScryIntrospection.CurrentVersion,
            MaxPageSize: 200,
            Sources: [new("Flight", "EfCore", "FlightQueryModel")],
            Types:
            [
                new(
                    "FlightQueryModel",
                    [new("Id", "int", NeedsNullDefault: false, IsNavigation: false), .. members])
            ],
            Enums: [])
        {
            SchemaStamp = "noda-time"
        };

    static IReadOnlyList<MetadataReference> scryReferences =
    [
        MetadataReference.CreateFromFile(typeof(ScryClient).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(QueryRequest).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Instant).Assembly.Location)
    ];

    static RoslynWorkspace workspace =
        RoslynWorkspace.Create(ModelSynthesizer.Synthesize(introspection), scryReferences);

    static SnippetExecutor executor = SnippetExecutor.Create(introspection, scryReferences);

    static ScryClient client = new((_, _) => Task.FromResult<QueryResponse>(null!))
    {
        SchemaStamp = "noda-time"
    };

    static IQueryable<FlightQueryModel> Flight =>
        client.Source<FlightQueryModel>("Flight", typeof(FlightQueryModel).GetCustomAttribute<ScryModelAttribute>()!.Members);

    const string snippet = "Query.Flight.Where(_ => _.Day >= new LocalDate(2026, 3, 1) && _.Boards < new LocalTime(9, 30) && _.Booked > Instant.FromUtc(2026, 1, 1, 0, 0)).OrderBy(_ => _.Departs).Select(_ => new { _.Id, _.Landed, _.Scheduled })";

    [Test]
    public async Task ASnippetOverThemCompilesClean()
    {
        var diagnostics = await workspace.DiagnoseAsync(snippet);

        await Assert.That(diagnostics.Select(_ => _.Message)).IsEmpty();
    }

    // What the editor offers after a dot is NodaTime's own surface, as it is in a client project.
    [Test]
    public async Task AMemberOfOneIsCompleted()
    {
        const string typed = "Query.Flight.Where(_ => _.Day.";
        var completions = await workspace.CompleteAsync(typed, typed.Length);

        await Assert.That(completions.Select(_ => _.Label)).Contains("PlusDays");
    }

    // The snippet sends exactly the request generated client code would: the same LINQ over a model typed
    // the same way, captured by the real client.
    [Test]
    public async Task ASnippetTranslatesAsGeneratedCodeWould()
    {
        var translated = executor.Translate(snippet);
        var generated = Flight
            .Where(_ =>
                _.Day >= new LocalDate(2026, 3, 1) &&
                _.Boards < new LocalTime(9, 30) &&
                _.Booked > Instant.FromUtc(2026, 1, 1, 0, 0))
            .OrderBy(_ => _.Departs)
            .Select(_ => new {_.Id, _.Landed, _.Scheduled})
            .ToScryRequest();

        await Assert.That(ScryJson.Serialize(translated)).IsEqualTo(ScryJson.Serialize(generated));
    }

    // A captured request renders back to a snippet that sends it again, as the history and share links
    // need, to the nanosecond.
    [Test]
    public async Task ARequestRendersBackToASnippetThatSendsIt()
    {
        var booked = Instant.FromUtc(2026, 2, 3, 4, 5, 6).PlusNanoseconds(123456789);
        var day = new LocalDate(2026, 3, 1);
        var boards = new LocalTime(9, 30);
        var departs = new LocalDateTime(2026, 3, 1, 10, 15, 30);
        var scheduled = departs.WithOffset(Offset.FromHours(-5));
        var request = Flight
            .Where(_ =>
                _.Booked > booked &&
                _.Landed != null &&
                _.Day == day &&
                _.Boards <= boards &&
                _.Departs != departs &&
                _.Scheduled == scheduled)
            .Select(_ => new {_.Id, _.Booked})
            .ToScryRequest();

        await Assert.That(ScryQueryRenderer.TryRender(request, out var code, out var refusal)).IsTrue().Because($"render refused: {refusal}");
        await Assert.That(ScryJson.Serialize(executor.Translate(code!))).IsEqualTo(ScryJson.Serialize(request)).Because(code!);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task TheAssemblyIsFetchedOnlyForAModelThatNamesIt(bool named)
    {
        // Loaded by now, so that the fetch finds it and does not load a second copy beside it.
        var image = await File.ReadAllBytesAsync(typeof(Instant).Assembly.Location);
        var handler = new Framework(image);
        using var http = new HttpClient(handler)
        {
            BaseAddress = new("https://explorer/")
        };

        var references = await SnippetExecutor.FetchReferencesAsync(
            http,
            named
                ? introspection
                : Describe(new ScryMemberInfo("Number", "string", NeedsNullDefault: true, IsNavigation: false)));

        var expected = new List<string>
        {
            "/_framework/Scry.Client.dll",
            "/_framework/Scry.Wire.dll"
        };
        if (named)
        {
            expected.Add("/_framework/NodaTime.dll");
        }

        using (Assert.Multiple())
        {
            await Assert.That(handler.Asked).IsEquivalentTo(expected);
            await Assert.That(references.Count).IsEqualTo(expected.Count);
        }
    }

    // Names it may use are brought in only with the type: a model without NodaTime is synthesized as it
    // was before there was any of this.
    [Test]
    public async Task AModelWithNoneOfThemSaysNothingOfNodaTime()
    {
        var source = ModelSynthesizer.Synthesize(
            Describe(new ScryMemberInfo("Number", "string", NeedsNullDefault: true, IsNavigation: false)),
            executable: true);

        await Assert.That(source).DoesNotContain("NodaTime");
    }

    sealed class Framework(byte[] image) :
        HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Cancel cancel)
        {
            Asked.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(
                new HttpResponseMessage
                {
                    Content = new ByteArrayContent(image)
                });
        }
    }
}
