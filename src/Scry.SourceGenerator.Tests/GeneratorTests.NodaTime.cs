public partial class GeneratorTests
{
    // A client takes the types from NodaTime's own package, so each member is spelled as NodaTime's and
    // nothing is re-emitted. The types outside the set leave nothing behind, as any type Scry does not
    // know. The masked one is required in the model and nullable here.
    [Test]
    public async Task NodaTime()
    {
        const string model = """
            using System.Collections.Generic;
            using NodaTime;
            using Scry;

            namespace Sample.Model;

            [Queryable]
            public class Flight
            {
                public int Id { get; set; }
                public Instant Booked { get; set; }
                public Instant? Landed { get; set; }
                public LocalDate Day { get; set; }
                public LocalTime Boards { get; set; }
                public LocalDateTime Departs { get; set; }
                public OffsetDateTime Scheduled { get; set; }
                [Masked] public LocalTime CrewCalled { get; set; }
                [QueryableCollection] public List<LocalDate> Repeats { get; set; } = [];
                public Duration Turnaround { get; set; }
                public Period Notice { get; set; }
                public ZonedDateTime Announced { get; set; }
            }

            [Command(typeof(Flight), Result = typeof(Rescheduled))]
            public class RescheduleFlight
            {
                public int Id { get; set; }
                public LocalDateTime Departs { get; set; }
                public LocalTime? Boards { get; set; }
                public List<Instant> Reminders { get; set; } = [];
            }

            public class Rescheduled
            {
                public OffsetDateTime Scheduled { get; set; }
            }
            """;

        var driver = await RunGenerator(model);

        // What it writes names nothing that does not resolve. Scry.Client is not referenced here, so only
        // what is said of NodaTime's types is asked about.
        var compilation = CSharpCompilation.Create(
            "Generated",
            driver.GetRunResult()
                .Results
                .SelectMany(_ => _.GeneratedSources)
                .Select(_ => CSharpSyntaxTree.ParseText(_.SourceText.ToString())),
            ReferenceAssemblies(),
            new(OutputKind.DynamicallyLinkedLibrary));
        await Assert.That(compilation.GetDiagnostics().Where(_ => _.GetMessage().Contains("NodaTime"))).IsEmpty();

        await Verify(driver);
    }
}
