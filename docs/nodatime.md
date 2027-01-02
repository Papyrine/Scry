# NodaTime

A model whose members are [NodaTime](https://nodatime.org) types can be queried like any other, and the client gets the same NodaTime types back. Five of them are supported: `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime` and `OffsetDateTime`, and the nullable form of each.

<!-- snippet: nodaTimeModel -->
<a id='snippet-nodaTimeModel'></a>
```cs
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
```
<sup><a href='/src/Scry.NodaTime.Tests.Model/AirportContext.cs#L3-L16' title='Snippet source file'>snippet source</a> | <a href='#snippet-nodaTimeModel' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Scry has no package for this, and its own packages do not reference NodaTime. They recognize the five types by name, so an application that does not use NodaTime gets nothing new.


## Turning it on

The server has to be told:

```cs
services.AddScry<AirportContext>(
    _ =>
    {
        _.UseNodaTime();
    });
```

A model with a NodaTime member does not start without it:

> 'Flight.Day' is a NodaTime type, which Scry would now send to clients. Call UseNodaTime() on ScryOptions to expose NodaTime members, or mark with [QueryIgnore] each one no client may read.

Earlier releases left such a member out of every client, so a model can hold one that was never meant to be published. An upgrade that began to answer with it would publish it without a word. So each member is either exposed by the option or hidden with [`[QueryIgnore]`](annotations.md#queryignore). A command's property is kept out of the payload with `[CommandIgnore]`.

The client's project needs a reference to the `NodaTime` package, since the generated code names its types. Without one the generated file does not compile (`CS0400`). Nothing else is set up on the client.

EF Core has to know how to store the types too, which is [the provider's part](#the-database) and not Scry's.


## What a query may do

A NodaTime member is a [scalar](annotations.md#scalars), and can be used wherever a query compares, orders or returns one:

- `==`, `!=`, `<`, `<=`, `>` and `>=`, against a captured value or another member.
- `Contains` over a captured list, and over [another source's values](querying.md#membership-of-another-source).
- `OrderBy`, `GroupBy`, `Distinct`, `Min` and `Max`.
- [Paging by cursor](paging.md), and as a key.
- `??`, `HasValue`, and a value chosen with `?:`.
- Projected on its own, in a row, in a list, and by a query with no `Select`.

`OffsetDateTime` does [less](#offsetdatetime).

Values are worked out on the client before the query is sent, so anything NodaTime offers can go into one:

```cs
var today = clock.GetCurrentInstant().InZone(zone).Date;

.Where(_ => _.Day >= today && _.Day < today.PlusDays(7))
```


### What it may not

A member is not taken apart or computed on. These are refused by the client, as the query is translated, and by the server:

- A part: `_.Day.Year`, `_.Departs.Date`.
- A method or an operator: `_.Day.PlusDays(1)`, `_.Landed - _.Booked`.
- Its text: `_.Day.ToString()`, and a member joined into a string.

Whether one of these reaches SQL depends on the provider, and under a value converter most of them do not. A range says the same as a part, and can use an index:

```cs
// A year, without .Year
.Where(_ => _.Day >= new LocalDate(2026, 1, 1) && _.Day < new LocalDate(2027, 1, 1))
```

Anything else is done on the rows once they are back.


### OffsetDateTime

NodaTime gives an `OffsetDateTime` no order, since two can be compared by the moment or by the wall clock. A database has chosen the moment. So:

- It can be compared with `==`, looked for with `Contains`, grouped by, ordered by and returned. `<` and `>` cannot be written in C#.
- **Two are equal where they are the same moment**, even at different offsets. NodaTime's own `==` says they are not. A `DateTimeOffset` member is compared the same way.
- A page ordered by one has no cursor, and [pages by offset](paging.md#the-seek-safe-rule).
- Over a [POCO source](server.md#poco-sources), equality is NodaTime's own, and ordering by one or taking its `Min` or `Max` is refused.

Where a list is paged or ordered by time, an `Instant` is the better member.


## The database

How a value is stored is EF Core's to know. Scry works with a provider's NodaTime plugin and with value converters:

| Database | Package | Turned on with |
| --- | --- | --- |
| SQL Server | [`SimplerSoftware.EntityFrameworkCore.SqlServer.NodaTime`](https://www.nuget.org/packages/SimplerSoftware.EntityFrameworkCore.SqlServer.NodaTime) | `UseSqlServer(connection, _ => _.UseNodaTime())` |
| PostgreSQL | [`Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime`](https://www.nuget.org/packages/Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime) | `UseNpgsql(connection, _ => _.UseNodaTime())` |
| Any | None | A `ValueConverter` for each type |

Everything in [What a query may do](#what-a-query-may-do) is tested against SQL Server both ways. For PostgreSQL only the SQL is tested, and no query has been run. By its documentation the plugin stores an `OffsetDateTime` as `timestamptz`, which takes no offset but zero, so give a captured one that first, with `WithOffset(Offset.Zero)`.

The converters, for a provider with no plugin:

<!-- snippet: nodaTimeConverters -->
<a id='snippet-nodaTimeConverters'></a>
```cs
/// <summary>The same model with no plugin: each type is stored as the .NET one it converts to.</summary>
public class ConvertedAirportContext(DbContextOptions<ConvertedAirportContext> options) :
    AirportContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<Instant>().HaveConversion<InstantConverter>();
        builder.Properties<LocalDate>().HaveConversion<LocalDateConverter>();
        builder.Properties<LocalTime>().HaveConversion<LocalTimeConverter>();
        builder.Properties<LocalDateTime>().HaveConversion<LocalDateTimeConverter>();
        builder.Properties<OffsetDateTime>().HaveConversion<OffsetDateTimeConverter>();
    }

    class InstantConverter() :
        ValueConverter<Instant, DateTime>(
            _ => _.ToDateTimeUtc(),
            _ => Instant.FromDateTimeUtc(DateTime.SpecifyKind(_, DateTimeKind.Utc)));

    class LocalDateConverter() :
        ValueConverter<LocalDate, DateOnly>(
            _ => _.ToDateOnly(),
            _ => LocalDate.FromDateOnly(_));

    class LocalTimeConverter() :
        ValueConverter<LocalTime, TimeOnly>(
            _ => _.ToTimeOnly(),
            _ => LocalTime.FromTimeOnly(_));

    class LocalDateTimeConverter() :
        ValueConverter<LocalDateTime, DateTime>(
            _ => _.ToDateTimeUnspecified(),
            _ => LocalDateTime.FromDateTime(_));

    class OffsetDateTimeConverter() :
        ValueConverter<OffsetDateTime, DateTimeOffset>(
            _ => _.ToDateTimeOffset(),
            _ => OffsetDateTime.FromDateTimeOffset(_));
}
```
<sup><a href='/src/Scry.NodaTime.Tests/ConvertedAirportContext.cs#L5-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-nodaTimeConverters' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


### Precision

NodaTime counts nanoseconds. SQL Server's columns count 100 nanoseconds and PostgreSQL's count microseconds, and a provider shortens a parameter to what its type holds without saying so. A comparison would then be with another value than the one in the query.

So a captured value finer than 100 nanoseconds is refused over a database, as a `400` that says to round it. A date before the year 1 or after 9999 is refused too. A value from `SystemClock` counts 100 nanoseconds, and passes.

A column coarser than that, such as `datetime2(3)` or any in PostgreSQL, behaves as it does for a `DateTime` member: a value that is not rounded to the column equals nothing in it.

Nothing is rounded anywhere else. An answer and a [cursor](paging.md) hold a value to the nanosecond, and a POCO source compares to the nanosecond and refuses nothing.


### Calendars and offsets

A date in a calendar other than ISO is refused where it is written, since its text would name another day. `WithCalendar(CalendarSystem.Iso)` converts one. An `OffsetDateTime` whose offset has seconds in it is refused as well, since no column and no ISO 8601 text holds one.


## Commands

A [command](commands.md) can carry the five types in its payload and its result, singly, as a nullable or in a list, and its handler gets the values as they were sent. Nothing is refused for its precision there, since what is stored is the handler's business.


## Types left out

| Type | Why |
| --- | --- |
| `Duration` | Its column differs by provider, and one that is a `time` holds less than a day. Nothing says which it is, so a value cannot be checked against it. |
| `Period` | It has no order, since a month has no fixed length. |
| `ZonedDateTime`, `DateTimeZone` | They need a time zone database, and the client's may not be the server's. Keep an `Instant`, and the zone's name as a `string`. |
| `Interval`, `DateInterval` | Two values in one, with no order. Two members say the same and can be filtered. |
| `YearMonth`, `AnnualDate` | No provider has a column for them. |
| `OffsetDate`, `OffsetTime` | No order and no column. |

A member of one of these types is [not exposed](annotations.md#not-exposed), with or without `UseNodaTime`. A command's property of one is refused, as a property of any other unknown type is.


## TypeScript and the explorer

The [TypeScript client](typescript.md) has the same five as text with names of their own (`Instant`, `LocalDate` and so on), in the form [the wire](wire-format.md#temporal-spellings) has them. An `Instant` can also be given as a `Date`.

The [query explorer](explorer.md) compiles a query over these members as it does any other, with `using NodaTime;` already in place. It downloads NodaTime, 166 KB, where the server has such a member and not otherwise. The query builder offers no filter over them, so a filter is written in the editor.
