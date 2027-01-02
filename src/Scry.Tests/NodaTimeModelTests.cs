/// <summary>
/// Which NodaTime types a model may expose, asked of every reader of one: the generator, the server and
/// the description written at build time. The models are compiled per case, so that the shared test model
/// has no such member and its description says what it always did. What a query then does with one is
/// <c>Scry.NodaTime.Tests</c>, over a database.
/// </summary>
public class NodaTimeModelTests
{
    // Every type NodaTime has that could be typed on a member, with whether it is exposed. A type that
    // joins the list joins here, and design/nodatime.md says why each of the others is not on it.
    public static IEnumerable<(string Type, bool Exposed)> Types()
    {
        yield return ("Instant", true);
        yield return ("LocalDate", true);
        yield return ("LocalTime", true);
        yield return ("LocalDateTime", true);
        yield return ("OffsetDateTime", true);
        yield return ("Duration", false);
        yield return ("Period", false);
        yield return ("ZonedDateTime", false);
        yield return ("DateTimeZone", false);
        yield return ("YearMonth", false);
        yield return ("AnnualDate", false);
        yield return ("Interval", false);
        yield return ("DateInterval", false);
        yield return ("Offset", false);
        yield return ("OffsetDate", false);
        yield return ("OffsetTime", false);
        yield return ("CalendarSystem", false);
    }

    // So that a type a later NodaTime adds is decided on, and not merely missing from the list above.
    [Test]
    public async Task EveryTypeIsAccountedFor()
    {
        // Ways of getting a value, rather than values a row could hold.
        HashSet<string> apart =
        [
            "AmbiguousTimeException",
            "DateAdjusters",
            "DateTimeZoneNotFoundException",
            "IClock",
            "IDateTimeZoneProvider",
            "NodaConstants",
            "OffsetDateTimeAdjusters",
            "PeriodBuilder",
            "PeriodUnits",
            "SkippedTimeException",
            "SystemClock",
            "TimeAdjusters",
            "DateTimeZoneProviders",
            "ZonedClock",
            // An enum of an assembly other than the model's, which refuses to start as any does.
            "IsoDayOfWeek"
        ];

        var unaccounted = typeof(NodaTime.Instant).Assembly
            .GetExportedTypes()
            .Where(_ => _ is {Namespace: "NodaTime", IsNested: false})
            .Select(_ => _.Name)
            .Where(_ => !apart.Contains(_))
            .Except(Types().Select(_ => _.Type));

        await Assert.That(unaccounted).IsEmpty();
    }

    // Required, optional and in a collection, and each of them behind a mask or marked sensitive. A
    // masked value type is described as its nullable, which is where the readers could part.
    [Test]
    [MethodDataSource(nameof(Types))]
    public async Task ATypeIsExposedByEveryReaderOrByNone(string type, bool exposed)
    {
        var described = await CompiledLockstepTests.Agree(
            $$"""
              [Queryable]
              public class A
              {
                  public int Id { get; set; }
                  public NodaTime.{{type}} Required { get; set; }
                  public NodaTime.{{type}}? Optional { get; set; }
                  [Masked<P>] public NodaTime.{{type}} Hidden { get; set; }
                  [Sensitive] public NodaTime.{{type}} Private { get; set; }
                  [QueryableCollection] public List<NodaTime.{{type}}> Many { get; set; } = [];
                  [QueryIgnore] public NodaTime.{{type}} Ignored { get; set; }
              }

              public sealed class P : IMaskPolicy<A>
              {
                  public System.Linq.Expressions.Expression<Func<A, bool>> Visible(ScryPolicyContext context) => _ => true;
              }
              """,
            _ => _.UseNodaTime());

        var members = described.Types
            .Single()
            .Members
            .Select(_ => $"{_.Name} {_.TypeDisplay}");
        string[] expected = exposed
            ?
            [
                $"Hidden global::NodaTime.{type}?",
                "Id int",
                $"Many global::System.Collections.Generic.IReadOnlyList<global::NodaTime.{type}>",
                $"Optional global::NodaTime.{type}?",
                $"Private global::NodaTime.{type}",
                $"Required global::NodaTime.{type}"
            ]
            : ["Id int"];
        await Assert.That(members).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ACommandCarriesThem()
    {
        var described = await CompiledLockstepTests.Agree(
            """
            [Queryable]
            public class A
            {
                public NodaTime.LocalDate Id { get; set; }
            }

            [Command(typeof(A), Result = typeof(Moved))]
            public class Move
            {
                public NodaTime.LocalDate Id { get; set; }
                public NodaTime.LocalDateTime To { get; set; }
                public NodaTime.LocalTime? Early { get; set; }
                public List<NodaTime.Instant> Reminders { get; set; } = [];
            }

            public class Moved
            {
                public NodaTime.OffsetDateTime At { get; set; }
                public List<NodaTime.Instant> Sent { get; set; } = [];
            }
            """,
            _ =>
            {
                _.UseNodaTime();
                _.MaxPendingCommands = 1;
            });

        var payload = described.Commands!
            .Single()
            .Properties
            .Select(_ => $"{_.Name} {_.TypeDisplay}");
        await Assert.That(payload).IsEquivalentTo(
            [
                "Early global::NodaTime.LocalTime?",
                "Id global::NodaTime.LocalDate",
                "Reminders global::System.Collections.Generic.IReadOnlyList<global::NodaTime.Instant>",
                "To global::NodaTime.LocalDateTime"
            ],
            CollectionOrdering.Matching);
    }

    // A name is not enough: a type the model declares as NodaTime.Instant is its own, and no client has it.
    [Test]
    public async Task AModelsOwnTypeOfTheSameNameIsNotOne()
    {
        var described = await CompiledLockstepTests.Agree(
            """
            namespace NodaTime
            {
                public struct Instant;
            }

            [Queryable]
            public class A
            {
                public int Id { get; set; }
                public global::NodaTime.Instant At { get; set; }
            }
            """);

        await Assert.That(described.Types.Single().Members.Select(_ => _.Name)).IsEquivalentTo(["Id"]);
    }

    // A release that did not know these types left such a member out of every client, so an upgrade that
    // began to send one would publish what nobody decided to.
    [Test]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } public NodaTime.LocalDate Born { get; set; } }",
        "'A.Born' is a NodaTime type, which Scry would now send to clients. Call UseNodaTime() on ScryOptions to expose NodaTime members, or mark with [QueryIgnore] each one no client may read.",
        DisplayName = "a member")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } public NodaTime.LocalDate? Born { get; set; } [QueryableCollection] public List<NodaTime.Instant> Seen { get; set; } = []; }",
        "'A.Born', 'A.Seen' are each a NodaTime type, which Scry would now send to clients. Call UseNodaTime() on ScryOptions to expose NodaTime members, or mark with [QueryIgnore] each one no client may read.",
        DisplayName = "several, an optional one and a collection")]
    [Arguments(
        "[Queryable] public class A { public int Id { get; set; } } [Command] public class Wake { public NodaTime.Instant At { get; set; } }",
        "'Wake.At' is a NodaTime type, which a command carries only where the host says so. Call UseNodaTime() on ScryOptions, or keep the property out of the payload with [CommandIgnore].",
        DisplayName = "a command's payload")]
    public async Task AHostThatHasNotSaidSoDoesNotStart(string model, string message)
    {
        var refused = Assert.Throws<Exception>(() => Build(model));

        using (Assert.Multiple())
        {
            await Assert.That(refused.Message).IsEqualTo(message);
            await Assert.That(Build(model, _ => _.UseNodaTime())).IsNotNull();
        }
    }

    [Test]
    public async Task AMemberLeftOutNeedsNothingSaid() =>
        await Assert.That(
                Build(
                    """
                    [Queryable] public class A { public int Id { get; set; } [QueryIgnore] public NodaTime.LocalDate Born { get; set; } }
                    [Command] public class Wake { public int Id { get; set; } [CommandIgnore] public NodaTime.Instant At { get; set; } }
                    """))
            .IsNotNull();

    // Not exposed on a source is silent, as any type Scry does not know is. In a payload it would be a
    // value lost on the way, so it is refused on both sides, whatever the host has said.
    [Test]
    public async Task ACommandCarryingATypeOutsideTheSetIsRefused()
    {
        const string model = "[Queryable] public class A { public int Id { get; set; } } [Command] public class Delay { public NodaTime.Period By { get; set; } = NodaTime.Period.Zero; }";

        var refused = Assert.Throws<Exception>(() => Build(model, _ => _.UseNodaTime()));
        var (assembly, image) = CompiledModel.Compile(model);
        var path = Path.Combine(Path.GetTempPath(), $"{assembly.GetName().Name}.dll");
        await File.WriteAllBytesAsync(path, image);
        try
        {
            var diagnostics = MetadataModelReader.Read(path).Problems.Select(_ => _.Message);

            using (Assert.Multiple())
            {
                await Assert.That(refused.Message).StartsWith("'Delay.By' is a 'Period', which a command cannot carry.");
                await Assert.That(string.Concat(diagnostics)).Contains("'Delay.By' is not a type a command can carry.");
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A constant the client writes and a key the server seals are read by one parser, so one spelling.
    [Test]
    public async Task AConstantAndACursorKeyAreWrittenAlike()
    {
        var at = NodaTime.Instant.FromUtc(2026, 1, 2, 3, 4, 5) + NodaTime.Duration.FromNanoseconds(6);
        object[] values =
        [
            at,
            new NodaTime.LocalDate(2026, 1, 2),
            new NodaTime.LocalTime(3, 4, 5, 60),
            new NodaTime.LocalDateTime(2026, 1, 2, 3, 4, 5, 600),
            at.WithOffset(NodaTime.Offset.FromHours(-5))
        ];

        foreach (var value in values)
        {
            await Assert.That(ValueTag.Of(value)).IsEqualTo(CursorCodec.TagValue(value));
        }
    }

    static Schema Build(string model, Action<ScryOptions>? configure = null)
    {
        var (assembly, _) = CompiledModel.Compile($"{model} public sealed class Context : DbContext;");
        var options = new ScryOptions(assembly.GetType("Context")!);
        configure?.Invoke(options);
        return Schema.Build(options);
    }
}
