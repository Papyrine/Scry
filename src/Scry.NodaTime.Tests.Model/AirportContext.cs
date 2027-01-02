namespace Airport;

// begin-snippet: nodaTimeModel
[Queryable]
public class Flight
{
    public int Id { get; set; }
    public string Number { get; set; } = "";

    public LocalDate Day { get; set; }
    public LocalTime Boards { get; set; }
    public LocalDateTime Departs { get; set; }
    public OffsetDateTime Scheduled { get; set; }
    public Instant Booked { get; set; }
    public Instant? Landed { get; set; }
    // end-snippet

    /// <summary>Shown on the rows its policy picks, and null on the others.</summary>
    [Masked]
    public LocalTime CrewCalled { get; set; }

    // Typed as one of NodaTime's that Scry does not expose, so no client sees them. What a period has to
    // do with a column is a question of its own, and the context leaves it out.
    public Duration Turnaround { get; set; }
    public Period Notice { get; set; } = Period.Zero;

    public int GateId { get; set; }
    public Gate Gate { get; set; } = null!;
}

[Queryable]
public class Gate
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public LocalDate? Inspected { get; set; }

    [QueryableCollection]
    public List<Flight> Flights { get; set; } = [];
}

/// <summary>Told apart by its day alone, so that a day is a key, a cursor's last word and an attachment's address.</summary>
[Queryable]
public class ClosedDay
{
    [Key]
    public LocalDate Day { get; set; }
    public string Reason { get; set; } = "";

    [Attachment]
    public byte[] Notice { get; set; } = [];
}

/// <summary>Held in memory, where a value keeps its nanoseconds.</summary>
[QueryablePoco]
public class Reading
{
    public int Id { get; set; }
    public Instant At { get; set; }
    public LocalDate Day { get; set; }
    public OffsetDateTime Local { get; set; }

    [QueryableCollection]
    public List<LocalTime> Checks { get; set; } = [];
}

/// <summary>Moves one flight, and says when it now leaves.</summary>
[Command(typeof(Flight), Result = typeof(Rescheduled))]
public class RescheduleFlight
{
    public int Id { get; set; }
    public LocalDateTime Departs { get; set; }
    public LocalTime? Boards { get; set; }
    public OffsetDateTime? Scheduled { get; set; }
    public List<Instant> Reminders { get; set; } = [];
}

public class Rescheduled
{
    public LocalDate Day { get; set; }
    public LocalDateTime Departs { get; set; }
    public OffsetDateTime Scheduled { get; set; }
    public Instant? LastReminder { get; set; }
}

public class AirportContext(DbContextOptions options) :
    DbContext(options)
{
    public DbSet<Flight> Flights => Set<Flight>();
    public DbSet<Gate> Gates => Set<Gate>();
    public DbSet<ClosedDay> ClosedDays => Set<ClosedDay>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<Flight>().Property(_ => _.Id).ValueGeneratedNever();
        builder.Entity<Flight>().Ignore(_ => _.Turnaround);
        builder.Entity<Flight>().Ignore(_ => _.Notice);
        builder.Entity<Gate>().Property(_ => _.Id).ValueGeneratedNever();
    }
}
