using Airport;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The rows every database holds, made from their position so that each key has ties and is in no other
/// key's order. Neighbouring instants are 100 nanoseconds apart, which is as close as a column tells two.
/// </summary>
public static class Seed
{
    public static Instant Start { get; } = Instant.FromUtc(2026, 1, 2, 3, 4, 5);

    public static LocalDate Day { get; } = new(2026, 3, 1);

    public static List<Flight> Flights { get; } = [.. Enumerable.Range(1, 24).Select(Flight)];

    public static List<Gate> Gates { get; } =
    [
        new() {Id = 1, Name = "A1", Inspected = Day},
        new() {Id = 2, Name = "B2", Inspected = null},
        new() {Id = 3, Name = "C3", Inspected = Day.PlusDays(-30)}
    ];

    public static List<ClosedDay> ClosedDays { get; } =
        [.. Enumerable.Range(1, 5).Select(_ => new ClosedDay
        {
            Day = Day.PlusDays(_ * 3),
            Reason = $"Reason {_ % 2}",
            Notice = Encoding.UTF8.GetBytes($"Closed {_}")
        })];

    // One nanosecond apart, which no column would tell.
    public static List<Reading> Readings { get; } =
        [.. Enumerable.Range(1, 9).Select(_ => new Reading
        {
            Id = _,
            At = Start.PlusNanoseconds(_ * 7 % 9),
            Day = Day.PlusDays(_ % 3),
            Local = Start.PlusNanoseconds(_ % 4).WithOffset(Offset.FromHours(_ % 2)),
            Checks = [new(6, 30), new(6 + _, 30)]
        })];

    static Flight Flight(int index)
    {
        var day = Day.PlusDays(index * 5 % 6);
        var boards = new LocalTime(6, 0).PlusMinutes(index * 7 % 5 * 20).PlusTicks(index % 2);
        var departs = day.At(boards).PlusMinutes(40);
        return new()
        {
            Id = index * 7 % 25,
            Number = $"SC{index:000}",
            Day = day,
            Boards = boards,
            Departs = departs,
            Scheduled = departs.WithOffset(Offset.FromHoursAndMinutes(index % 3, index % 2 * 30)),
            Booked = Start.PlusTicks(index * 5 % 12),
            Landed = index % 4 == 0 ? null : departs.InUtc().ToInstant().PlusTicks(index % 3),
            CrewCalled = boards.PlusHours(-2),
            GateId = index % 3 + 1
        };
    }

    // Copies, since EF would join the lists above to one another and hand their keys back changed.
    public static async Task Fill(AirportContext context)
    {
        await context.Database.EnsureCreatedAsync();
        context.Gates.AddRange(Gates.Select(_ => new Gate {Id = _.Id, Name = _.Name, Inspected = _.Inspected}));
        context.Flights.AddRange(Enumerable.Range(1, 24).Select(Flight));
        context.ClosedDays.AddRange(ClosedDays.Select(_ => new ClosedDay {Day = _.Day, Reason = _.Reason, Notice = _.Notice}));
        await context.SaveChangesAsync();
    }
}
