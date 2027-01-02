# NodaTime

**Status: the first of [four stages](#stages) is built, 2 January 2027.** [NodaTime](../docs/nodatime.md) documents it. Stages 2 to 4 are not built: the parts of a value, more types, and precision by column. Every decision marked *recommended* was taken that way and built, but for [one](#exposed-with-nothing-said), and [can still be changed](#decided). Where building it departed from this page, the page was changed, and [what building it changed](#what-building-it-changed) lists each.


## The problem

The set of scalar types Scry exposes [is closed](../docs/annotations.md#scalars), since a closed vocabulary is what lets the server check every request. [NodaTime](https://nodatime.org) is not in it. A model member typed as an `Instant` or a `LocalDate` is left out of the generated client, and nothing says so:

- **An application that uses NodaTime cannot show its dates.** It has to add a `DateTime` beside each one, which is what it took NodaTime to be rid of.
- **Nothing outside Scry can add a type.** A request and an answer are read by [one fixed set of serializer options](../docs/wire-format.md), and there is nothing for a converter to attach to.
- **A command that carries one refuses to start**, so the same model cannot be written to either.


## The design in short

| Topic | Decision |
| --- | --- |
| Types | `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime` and `OffsetDateTime`. A fixed list, and every other NodaTime type stays hidden. |
| How a type is known | By its full name and the name of its assembly, as the generator knows Scry's attributes. |
| Packages | None added. `Scry.Client`, `Scry.Wire` and `Scry.Server` take no reference to NodaTime. |
| The wire | A value is its ISO text under the `String` tag, which is how `TimeOnly` and `DateTimeOffset` travel already. No new tag, no new node, and `WireFormat.Version` stays as it is. |
| The server's JSON | The same text, from a converter inside Scry's own options. |
| What a query may do | Compare, order, `Contains`, group, `Distinct`, `Min`, `Max`, page by cursor, project, coalesce and choose. |
| What it may not | Read a part (`.Year`), call a method (`PlusDays`) or do arithmetic. |
| Precision | Nothing is rounded. A constant finer than any column holds is refused. |
| Default | Exposed, as any other scalar is. `[QueryIgnore]` hides a member. |


## Recognizing the types

*Recommended: the core recognizes them, and there is no package.*

Three places have to know that a type is one Scry exposes, and they see it in three ways:

| Where | What it has to go on |
| --- | --- |
| The source generator | A type reference in the model's metadata: a namespace, a name and the assembly it points at. |
| The server | The `Type`, by reflection. |
| Both clients' runtimes | The `Type` of a value, or its text. |

None of these needs a reference to NodaTime. One shared file lists the five names, and is compiled into each of them, as `BclEnums` is for the enums of the base class library. A type counts only if its assembly is named `NodaTime` too, so a model's own `NodaTime.Instant` is not mistaken for the real one.

Writing a value needs no reference either. Every one of the five is `IFormattable`, so a NodaTime pattern in Scry's source and the invariant culture give the text. Reading one uses the type's own `TypeConverter`, which each declares by attribute.

**What a package would add.** `Scry.Server.FluentValidation` and `Scry.Server.Delta` are packages because each calls another library's API. This work calls none, and has nothing for a host to turn on, so a `Scry.NodaTime` package would have been empty. A client needs the NodaTime package alone, since its generated code names NodaTime's types.


## Which types

*Recommended.* The first five have one obvious text, one obvious column and, but for the last, one obvious order.

| Type | Stage 1 | Why |
| --- | --- | --- |
| `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime` | Yes | Each is ordered, has an ISO text, and is a column on every route. |
| `OffsetDateTime` | Yes, with limits | See [below](#offsetdatetime). |
| `Duration` | Later | It is ordered and has a text. But the routes disagree on the column: `time` holds less than a day, and a converter may choose a number. Nothing says which, so its limits cannot be checked. |
| `Period` | No | It has no order, and two that look equal are not: a month is not 30 days. Databases do not hold one but PostgreSQL. |
| `ZonedDateTime` | No | It needs a zone database, and the client's may not be the server's. The same text could then name two moments. No order, and no column holds the zone. |
| `DateTimeZone` | No | The same, and it is a class whose identity is a name. An application keeps the name, which is a string and is exposed already. |
| `YearMonth`, `AnnualDate` | Later | Both are ordered. Neither has a column type, so each needs a converter of the application's, and has been asked for by nobody. |
| `Interval`, `DateInterval` | No | Two values in one, with no order and no converter for its text. Two `Instant` members say the same and can be filtered. |
| `OffsetDate`, `OffsetTime` | No | No order and no column. |

A type that is not exposed is left out on both sides, as any other type Scry does not know. In a command's payload it refuses to start, and says which property.


### OffsetDateTime

NodaTime gives it no order and no `<`, because there are two to choose from: by moment, or by the wall clock. SQL Server's `datetimeoffset` has chosen the moment, for `=` as much as for `ORDER BY`. So:

- It can be projected, compared with `==`, looked for with `Contains`, grouped by, and ordered by.
- **Equality is the database's.** A row holding the same moment at another offset matches. NodaTime's own `==` would say it does not. This is what a `DateTimeOffset` member does already.
- `<` and `>` cannot be written, since C# has none for it.
- A page ordered by one has no cursor, for the same reason. It pages by offset, as any order Scry cannot seek past does.
- Over a [`[QueryablePoco]`](../docs/annotations.md#queryablepoco) source, ordering by one is refused, with the reason. In process there is no order to use.

An application that wants to page by it keeps an `Instant`.


## The database

Scry hands EF an expression and EF's provider writes the SQL, so what works is the provider's to say. These are published for EF Core 11, looked up on nuget.org on 2 January 2027:

| Route | Package | Version | Licence |
| --- | --- | --- | --- |
| SQL Server | `SimplerSoftware.EntityFrameworkCore.SqlServer.NodaTime` | 11.0.2 | Apache-2.0 |
| PostgreSQL | `Npgsql.EntityFrameworkCore.PostgreSQL.NodaTime` | 11.0.0 | PostgreSQL |
| Any | A `ValueConverter` of the application's own | | |

`EntityFrameworkCore.SqlServer.NodaTime`, the older community package, stops at EF Core 6.

A throwaway program ran the first and the third against LocalDB, over nullable and required members of each type. For PostgreSQL it only asked EF for the statement:

| | SQL Server plugin | Converter on SQL Server | PostgreSQL plugin, statement only |
| --- | --- | --- | --- |
| `==`, `<`, `<=`, `>`, `>=`, nullable or not | Runs | Runs | Translates |
| `IN` | Runs | Runs | Translates |
| `ORDER BY`, `GROUP BY`, `DISTINCT` | Runs | Runs | Translates |
| `MIN`, `MAX` | Runs | Runs | Translates |
| A `CASE` with null, which a mask is | Runs | Runs | Translates |
| A walk by cursor over keys 100 ns apart | Every row once | Every row once | Not run |
| `.Year`, `.Hour`, `.Date` | Runs | **Does not translate** | Translates |
| `PlusDays` | Runs | **Does not translate** | **Does not translate** |
| `Instant + Duration` | **Does not translate** | **Does not translate** | Translates |
| `.DayOfWeek` | **Does not translate** | **Does not translate** | Translates |

So comparing works everywhere and a part of a value does not. That is the line stage 1 is drawn along.

The suite now holds all of it: `Scry.NodaTime.Tests` runs the same queries, pages and commands over the plugin and over converters, and keeps the statements of all three routes as snapshots.

**PostgreSQL stays unproven.** Nothing on this machine runs one. What is not known from a run is how the plugin treats a value finer than a microsecond, and whether `timestamptz` takes an `OffsetDateTime` whose offset is not zero. Its documentation says it does not, so the docs say to give a captured one an offset of zero.


## The wire

*Recommended.* A constant is the value's ISO text, under the tag `String`:

| Type | Text |
| --- | --- |
| `Instant` | `2026-01-02T03:04:05.123456789Z` |
| `LocalDate` | `2026-01-02` |
| `LocalTime` | `03:04:05.123456789` |
| `LocalDateTime` | `2026-01-02T03:04:05.123456789` |
| `OffsetDateTime` | `2026-01-02T03:04:05.123456789+02:00`, and `Z` for an offset of zero |

Seconds are always there. A fraction is there only where it is not zero, without trailing zeros, up to nine digits. These are the forms NodaTime's own converters read, less the ones with a choice in them: an offset is always written with its minutes.

**No new tag.** `ClrTypeTag` says what the client held, and the server does not go by it: it parses the text into the type of the member beside it. A `TimeOnly`, a `TimeSpan` and a `DateTimeOffset` have no tag either, and travel as `String`. So what an older server or client does when it meets a new tag does not come up. An older server does not expose the member, and refuses a query that names one as it refuses any other unknown name.

**The set stays closed.** The text is parsed only into a type the schema says the member has, and the schema knows five. A `Duration` in a request is a text that meets no member of its type. Anything that does not parse is a 400 naming the value, as it is for a date today.

**Older clients.** A model that gains members has a new stamp, as for any member. A model with no NodaTime member has the stamp it had: the shared list is asked only about a type the other lists did not know.


### Calendars

A `LocalDate` can be in another calendar, and its year, month and day are then that calendar's. Written as above, the text would name a different day. So a value that is not in the ISO calendar is refused where it is written, in the client and in the server's answer, and the message says to call `WithCalendar(CalendarSystem.Iso)`. Converting it in silence was rejected: a value equal to nothing in the database is more often a mistake.


An offset can hold seconds too, which ISO 8601 has no text for and no column holds. Such an `OffsetDateTime` is refused in the same two places.


### Precision

NodaTime counts nanoseconds. `datetime2(7)`, `time(7)` and `datetimeoffset(7)` count 100 ns, and PostgreSQL's types count microseconds. A provider shortens a parameter to what its type holds, and says nothing. The program above showed it: `_.At < x`, where `x` is 50 ns past a row, leaves that row out.

Three rules keep a row from being skipped or repeated:

- **A cursor is exact.** Its key is read from the row and sealed with all nine digits. What the database gave, it takes back.
- **A constant finer than 100 ns is refused over a database**, as a 400 that says to round it. No column of any route holds one, so an `==` against it can only be wrong. So is a year before 1 or after 9999, which those columns do not hold either.
- **In process nothing is refused.** A POCO source compares to the nanosecond.

`SystemClock.Instance.GetCurrentInstant()` counts 100 ns on every platform .NET runs on, so the usual value passes. A column coarser than 100 ns (`datetime2(3)`, or any in PostgreSQL) behaves as it does for a `DateTime` member today. [Stage 4](#stages) would look at the column itself.


## Functions

*Recommended: none in stage 1.* `KnownFunction` is the only set of callable functions, and this adds nothing to it.

`.Year`, `.Month`, `.Day`, `.Hour`, `.Minute`, `.Second`, `.DayOfYear` and `.Date` have a function already, and a server that got one over a NodaTime member would even build it, since it finds the property by name. Whether it then ran would depend on the provider: under a converter it is a server fault. So stage 1 refuses them on both sides:

- The client throws `NotSupportedException` as the query is translated, and says that a NodaTime member is compared and not taken apart. The analyzer says nothing about them in stage 1.
- The server refuses every function but `In` over such a value, and arithmetic with one, as a 400. That is a rule of its own and not a gap in a list, so a function added later is refused until somebody decides.

What people want of `.Year` is mostly a range, and a range works: `_.Due >= new LocalDate(2026, 1, 1) && _.Due < new LocalDate(2027, 1, 1)`. It can use an index too, which `.Year` cannot.


## Exposed with nothing said

*Recommended otherwise, and changed.* A member of one of the five types is exposed because its class is opted in, as a `DateTime` member is. `[QueryIgnore]` hides it, and `[CommandIgnore]` keeps a command's property out of the payload.

This page first asked for an option, `options.UseNodaTime()`, without which a model with such a member refused to start. It was built, and taken out again before it was released. Its reason was an upgrade: a `LocalDate DateOfBirth` on a `[Queryable]` class is hidden in a release that does not know the type, and a package update would publish it. There is no application yet with a member it was told was hidden, and every new one would have paid a line for it.

The question comes back for any type Scry learns later, once there are applications to upgrade. It is then better answered once, for every type, than with an option for each.


## The readers that must agree

| Reader | What it gains |
| --- | --- |
| `MetadataModelReader` | `Classify` asks the shared list, with the reference's assembly. Commands go through the same method. |
| `Schema` | `IsScalar` and `ScalarDisplay` ask the same list by `Type`. |
| `ModelSynthesizer` | Nothing. It writes the display it is given. |
| `ModelDescriber` | Nothing. It takes the generator's displays. |
| `display.ts` | The five displays, by name. An unknown one fails generation, as now. |

The display is `global::NodaTime.Instant`, with a `?` where the member is nullable. A `[Masked]` member widens to it as any value type does. `LockstepTests` and its compiled models are the guard, over every type in and out of the set.


### The explorer

The explorer compiles the query in the browser, so it needs `NodaTime.dll` there: as a reference to compile against, and loaded, since the values a query captures are made by running it. The file is 534 KB, and 166 KB as Brotli.

It is carried in the `Scry.Server.Explorer` package and **not downloaded unless the server describes a NodaTime member**. A snippet then has `using NodaTime;` as it has `using System;`. So an explorer without NodaTime costs its users nothing, and the package is 166 KB larger. Making it a separate package was rejected: the host would have to know that the page needs a second one, and a page without it could not compile any query over the model.

The query builder's pane offers no filter for these members in stage 1. The editor does.


## TypeScript

A member becomes text with a name of its own, as the .NET dates do: `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime` and `OffsetDateTime`, each a branded string. The client takes no dependencies and gains none. `Temporal` has all five types and would be the better answer, but the oldest Node the client runs on does not have it, so it is left until it can be counted on.

- A row carries the server's text, all nine digits of it, where a `Date` would keep three.
- A constant is checked against the form and written in the one spelling, so that a request is the C# client's byte for byte. An `Instant` also takes a `Date`, which is one.
- The functions that read a part of a date do not accept them, which is a compile error.


## Everything else a scalar touches

| Where | What happens |
| --- | --- |
| Cursors | `CursorCodec` writes the same text as a constant, and `CanSeek` finds `>` on the first four types and not on `OffsetDateTime`. |
| The query renderer | Writes the constant as the NodaTime pattern that parses it, which is exact to the nanosecond. |
| `[Masked]` | Widens to the nullable and hides with a `CASE`, as for any value type. |
| `[Sensitive]` | Nothing to do: it goes by the member and never the type. |
| The disclosure audit | Records the JSON that was sent, so it records this text. A row's key may be one. |
| Client usage, trusted queries | Both keep the tag and not the value, so they have nothing to learn. |
| POCO sources | Work, with one refusal for the order of an `OffsetDateTime`. |
| Attachments | A key may be one, and is parsed by the same code as a constant. |
| Commands | The payload's serializer and the result's both get the converter. Nothing is refused for precision: what the handler stores is the handler's business. |
| The F# client | Nothing in it names a type. Tried: `>=`, `=`, `Contains` and the rest, written in F#, make the requests C# makes. No F# test covers it, since the sample's model has no such member. |
| MCP | An agent sees the display, and the text in the answers. The grammar says nothing of it, since it is one fixed text that every host serves, and a line more would change an answer that exists today. |
| Trimming | The converter is found through an attribute the trimmer follows, and NodaTime is itself trimmable. Tried: a trimmed program writes a constant of each type and reads a row of each, with NodaTime trimmed from 534 KB to 418. |


## Is it a general mechanism?

People ask for spatial types and strongly typed ids in the same breath. This is neither the start of a general mechanism nor in its way.

What it does leave behind is small and reusable: one table with a name, an assembly and a text form for each type, and one converter that goes by it. Another library's value types could be added to that table, provided each has one text, is read back from it exactly, and is compared by the database as it is in process.

- **Strongly typed ids** would not fit. They are the model's own types, so the client has no package to take them from. The generator would have to write them, as it does an enum, and the server would have to unwrap them. That is a different piece of work, which this one does not touch.
- **Spatial types** would not fit either. A `Geometry` has no order and no useful equality, and is used only through functions. It needs new entries in `KnownFunction`, and a text form is the least of it.
- **Letting a host register a type** is what this design avoids. A list that a host can add to is one the generator cannot see, and a client would then differ from its server.


## Security

- The set is closed in the same place as before: a request names no type, and the server makes one only from its own schema.
- Text is parsed by NodaTime's parser with a fixed pattern. It is bounded by the request's size, as any constant.
- No type is loaded by a name from a request. The converter's name comes from an attribute on a type the model already uses.
- A member that a model already had is exposed by the upgrade that brings this, unless `[QueryIgnore]` hides it. [Above](#exposed-with-nothing-said) says why that is accepted now.
- Every function over such a value is refused before it reaches EF Core, so that a request cannot pick one the provider fails on.


## Stages

1. **The five types, compared. Built.** The shared list, the wire, both clients, commands, cursors, masks, the explorer, TypeScript and the documentation.
2. **Parts of a value.** `.Year` and the rest, on the functions that exist already, and `PlusDays` and its kind. It needs to know what the provider translates, and a way to say that a converter's column cannot.
3. **More types.** `Duration` first, with a rule for its column. `YearMonth` and `AnnualDate` if somebody asks.
4. **Precision by column.** Round a constant to what its column holds, towards the side that keeps the filter true, in place of refusing it.


## What building it changed

- **The first branch of a `?:` no longer decides alone.** `_.Boards < early ? early : _.Boards` starts with a constant, and a constant that travels as text was read as a `string` before the other side was looked at. The query was refused. The other side now goes first. A `TimeOnly`, a `TimeSpan` and a `DateTimeOffset` were refused the same way, and are not any more.
- **Reading a member as text is refused as well.** `ToString()`, a concatenation and an interpolated string have a function that exists, and each database would have spelled the value its own way.
- **An offset with seconds** was not thought of.
- **No diagnostic for a client without the NodaTime package.** The generated file fails to compile, and names NodaTime where it does. The generator could look the package up and say so, and that is worth doing if it proves to puzzle people.
- **The MCP grammar gained no line**, for the reason in [the table](#everything-else-a-scalar-touches).
- **The option that turned it on was taken out**, for the reason [above](#exposed-with-nothing-said).
- **The tests are a project of their own** under `src`, and not in `IntegrationTests`, so that the plugins are referenced by one test project alone.
- **The explorer's page needed a list of what to fetch**, since a snippet is compiled against assemblies fetched once, before the server has described itself. They are now fetched after.


## Alternatives

| Alternative | Why not |
| --- | --- |
| A `Scry.NodaTime` package with a converter to register | The options are closed for a reason: a converter the host adds is one its clients do not have. |
| A tag for each type | A wire change, for a hint the server does not read. An older client or server would fail on it. |
| Mapping a member to `DateTime` or `DateOnly` on the wire | The client would not see the same types, and an `Instant` and a `LocalDateTime` would look alike. |
| `NodaTime.Serialization.SystemTextJson` | It is a dependency of every application, and its choices are made by its options and not by Scry. |
| Generating a client's own copies of the types | They would be equal to nothing else in the client's program that uses NodaTime. |
| Letting any type with a `TypeConverter` through | That is an open set. |


## Decided

The first was changed after it was built. The rest are the author's recommendations, built that way, and can still be changed.

1. **Off until the host says so?** Taken: no. It was built that way first, and taken out, since there is no application yet with a member it was told was hidden.
2. **A package?** Taken: no. It would have held nothing.
3. **Which types?** Taken: the five. `OffsetDateTime` is the one that could have gone the other way, since its equality is the database's and not NodaTime's. A `DateTimeOffset` member is in the same position and has been exposed from the start.
4. **Refuse a constant finer than 100 nanoseconds, or round it?** Taken: refuse. Rounding is right only when the side is chosen by the operator, which is stage 4.
5. **No parts of a value?** Taken: none at first. It is the first thing that will be asked for, and the one that depends on the provider.
