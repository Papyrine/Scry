# Annotations

`Scry.Annotations` contains the attributes that define the allow-list. They are applied to the **server** EF model. Both the source generator and the server runtime read the same attributes and derive the same surface from them.

The model is **default-deny**: a type without any of the opt-in attributes is invisible to clients, and a request that names it is rejected as an unknown source. A type opts in with exactly one of them. A type with two is rejected by the generator (`SCRY008`) and at server startup, since otherwise the two sides would classify it differently.

| Attribute | Target | Effect |
| --- | --- | --- |
| [`[Queryable]`](#queryable) | class, struct | Opts a table-backed EF Core entity into client querying. |
| [`[QueryableView]`](#queryableview) | class, struct | Opts a keyless EF Core entity (a database view) into client querying. |
| [`[QueryablePoco]`](#queryablepoco) | class, struct | Opts a non-persisted POCO into client querying; the server supplies the data. |
| [`[QueryableComplex]`](#queryablecomplex) | class, struct | Opts an EF complex type (e.g. a JSON-mapped value object) in as a traversable member type, not a root source. |
| [`[ReturnableWith<TPolicy>]`](#returnablewith) | class, struct | Attaches a server-side row policy, and optionally sets [what a denied row produces](policies.md#what-a-denied-row-produces). |
| [`[QueryableCollection]`](#collections) | property | Opts a collection in for aggregation, flattening, and projection as a list. |
| [`[QueryIgnore]`](#queryignore) | property, field | Excludes a member from an opted-in type. |
| [`[Sensitive]`](#sensitive) | property, class, struct | Keeps a member queryable, but keeps its values out of URLs and caches. |
| [`[Masked]`, `[Masked<TPolicy>]`](#masked) | property | Shows a member's values only to the callers, and on the rows, that a mask policy allows. |
| [`[BinaryTransfer]`](#binarytransfer) | property, field | Sends a `byte[]` as a raw multipart part instead of base64. |
| [`[Attachment]`](#attachment) | property, field | Makes a `byte[]` a claim check: never returned by a query, fetched on demand by row key. The optional `ContentType` sets the media type of the bytes. |
| [`[AttachmentWith<TPolicy>]`](#attachmentwith) | class, struct | Attaches the check that authorizes this type's attachments. Required when the type exposes an attachment. |
| [`[Command]`](#command) | class | Declares a command: a write a client sends, bound into this class on the server. |
| [`[Capability]`](#capability) | class | Declares something a caller may or may not do that is not a command. |
| [`[CommandIgnore]`](#commandignore) | property | Keeps a command property out of the payload, so the server fills it. |
| [`[CommandFile]`](#commandfile) | property | Says what a command's file takes: its largest size, and its content types. Required on a `ScryFile`. |
| [`[PreviousNames("...")]`](#renaming) | class, struct, property, field | Keeps accepting the names a source, member, enum value, command or capability was previously exposed under. |

Three attributes from outside `Scry.Annotations` are read as well: EF Core's `[Keyless]`, which makes a `[Queryable]` type a view ([`[Queryable]`](#queryable)); DataAnnotations' `[Key]`, which names the key an attachment is fetched by and a targeted command carries ([`[Attachment]`](#attachment)); and `[Obsolete]`, which the generator copies onto the client ([`[Obsolete]`](#obsolete)). The server also checks DataAnnotations validation attributes on a command's properties ([Declaring a command](commands.md#declaring-a-command)).

The diagram shows how the generator and the server classify a type from these attributes, and the refusals that decide what it is. Only an attribute written on the type itself counts, never one on a base ([Inheritance](#inheritance)). The source name has checks of its own ([Naming a source](#naming-a-source)), and `MapScry` compares the result with the EF model ([`[QueryableComplex]`](#queryablecomplex)):

```mermaid
flowchart TD
    T[Type in the model assembly] --> O{"Opt-in attributes<br/>written on the type itself?"}
    O -- None --> I[Invisible to clients]
    O -- "More than one: SCRY008" --> G["Refused by the generator<br/>and at server startup"]
    O -- "Command or Capability" --> CC["Not a source:<br/>a command or a capability"]
    O -- "Queryable, QueryableView,<br/>QueryablePoco or QueryableComplex" --> GN{Open generic type?}
    GN -- "Yes: SCRY018" --> G
    GN -- No --> K{Which one?}
    K -- Queryable --> KL{"Keyless, on the type<br/>or on a base?"}
    KL -- No --> E[Entity source]
    KL -- "Yes, in the model assembly" --> V[View source]
    KL -- "Only on a base in<br/>another assembly" --> S[Refused at server startup]
    K -- QueryableView --> V
    K -- QueryablePoco --> P{"Rows registered with<br/>AddPocoSource, for the<br/>type or a base?"}
    P -- Yes --> PS[POCO source]
    P -- No --> S
    K -- QueryableComplex --> C["Member type, not a source:<br/>reached through a navigation"]
```

Commands and capabilities have checks of their own, under [`[Command]`](#command) and [`[Capability]`](#capability). A type is also refused at startup for an attribute that does not fit what it became: `[PreviousNames]` on a type that has no wire name ([Renaming](#renaming)), and a row policy on a `[QueryableComplex]` type.


## `[Queryable]`

<!-- snippet: queryableEntity -->
<a id='snippet-queryableEntity'></a>
```cs
/// <summary>Someone who works here, or did.</summary>
[Queryable]
public class Employee
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Status Status { get; set; }

    /// <summary>False once they have left.</summary>
    public bool Active { get; set; }

    /// <summary>The day they started.</summary>
    public DateOnly Created { get; set; }

    public int? ManagerId { get; set; }

    /// <summary>Who they report to, or <see langword="null"/> for someone who reports to nobody.</summary>
    public Employee? Manager { get; set; }

    public int DepartmentId { get; set; }
    public Department? Department { get; set; }

    // Never returned by a query: a client fetches the bytes by row key, under a check the server registers.
    [Attachment(ContentType = "image/svg+xml")]
    public byte[]? Photo { get; set; }

    // Never exposed to clients.
    [QueryIgnore]
    public decimal Salary { get; set; }

    // Queryable, but its values never travel in a URL or sit in a cache.
    [Sensitive]
    public string Password { get; set; } = "";
}
```
<sup><a href='/samples/Sample.Model/Entities/Employee.cs#L3-L38' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableEntity' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The source name exposed to clients defaults to the **type name**, here `Employee`. This name appears as the `root` of a wire request, as the property name on the generated `ScryQuery`, and in the introspection output. `Name` sets another, and keeps it fixed when the type is renamed ([Naming a source](#naming-a-source)).

If the type also has EF Core's `[Keyless]`, Scry classifies it as a view rather than an entity. As in EF, `[Keyless]` on a base type counts too, but only on a base in the model assembly. If only a base in another assembly carries it, the server refuses to start until the type repeats the attribute. Views and entities are resolved the same way (`DbContext.Set<T>()`); introspection reports the difference so tooling can label it.


### Inheritance

**`[Queryable]` is never inherited.** It applies only to the type it is written on, so a derived type must opt in itself:

<!-- snippet: queryableHierarchy -->
<a id='snippet-queryableHierarchy'></a>
```cs
[Queryable]
public class Asset
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

[Queryable]
public class Vehicle : Asset
{
    public int Wheels { get; set; }
}

[Queryable]
public class Building : Asset
{
    public int Floors { get; set; }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L422-L441' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableHierarchy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This is default-deny applied to the hierarchy: adding a subclass to the model exposes nothing until the subclass is annotated. A type that is not opted in is unreachable: it has no wire name, its members cannot be read, and no query can narrow to it. Its own descendants stay reachable if they opted in, because a derived type's base, as clients see it, is its nearest ancestor that opted in.

The members of a base that did not opt in are handled differently. When the base is in the model assembly, every opted-in type that derives from it exposes the base's members as its own, as if it declared them: reflection reads inherited members, and the generator reads the base's metadata the same way. This also works for a generic base, read with the type arguments the derived type supplies. `Order : Entity<int>` exposes `Entity`'s `Id` as an `int`, and a base that passes its own type parameter on to its base passes on the argument it was given. The generator cannot read a base in another assembly, generic or not, so a member inherited from one is refused at startup rather than exposed to a client that could never see it.

An override counts as one member, described by its most derived declaration. It carries the attributes of every declaration it overrides, as reflection's inherited-attribute lookup reads them. That includes the declaration on an opted-in base, so a member hidden on the base stays hidden on every type that derives from it. A member that hides another with `new`, virtual or not, overrides nothing. It is a new member and carries none of the attributes of the member it hides. Below an *opted-in* base, however, the derived query model inherits the base's member instead of declaring its own. So hiding a member with one of a different type, such as `new string Code` over the base's `int Code`, is refused at startup, and reported by the generator as `SCRY001`: the client would read the base's type while the server returns the derived type's.

The generator can merge only the declarations in the model assembly. So an override of a member declared in another assembly must repeat any `[QueryIgnore]`, `[Sensitive]`, `[Masked]`, `[Attachment]`, `[QueryableCollection]`, `[Key]`, `[CommandIgnore]` or `[CommandFile]` on that declaration. If it does not, the server refuses to start, with an error naming the attribute to repeat. This is refused rather than ignored on purpose: each of these attributes restricts something, and ignoring one would expose what its author meant to hide. The alternative is to hide the member by overriding it with `[QueryIgnore]`; the attributes on the other assembly's declaration are then not read at all.

A generic type cannot opt in itself, because a client cannot name its members until its type parameters are filled in. The generator rejects one (`SCRY018`), and so does the server. The types that derive from it opt in instead.

An opted-in derived type is a source of its own (`Query.Vehicle`), *and* a type that a query rooted at the base can narrow to with [`OfType`](querying.md#narrowing-to-a-derived-type). Its generated model inherits the base's model and declares only the members the CLR type declares. So the base's members can be read before and after the narrowing, and the derived type's members only after.

A [`[ReturnableWith]`](#returnablewith) policy *is* inherited, on purpose: a subclass cannot drop the policy its base carries. When both carry one, both apply, starting from the top of the hierarchy. A policy registered in code with `AddPolicy` is inherited the same way. This matters because a derived type is a source itself, and a client can query it without naming the base at all.


## `[QueryableView]`

For a keyless entity mapped to a database view:

<!-- snippet: queryableView -->
<a id='snippet-queryableView'></a>
```cs
/// <summary>How many people work in each department.</summary>
/// <remarks>A keyless EF Core entity mapped to a database view.</remarks>
[QueryableView]
public class EmployeeSummary
{
    public string Department { get; set; } = "";
    public int Headcount { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Entities/EmployeeSummary.cs#L3-L12' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableView' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

paired with the usual EF configuration on the context:

<!-- snippet: dbContext -->
<a id='snippet-dbContext'></a>
```cs
public DbSet<Department> Departments => Set<Department>();
public DbSet<Employee> Employees => Set<Employee>();
public DbSet<Order> Orders => Set<Order>();
public DbSet<EmployeeSummary> EmployeeSummaries => Set<EmployeeSummary>();
public DbSet<Asset> Assets => Set<Asset>();

protected override void OnModelCreating(ModelBuilder builder)
{
    builder.Entity<EmployeeSummary>()
        .HasNoKey()
        .ToView("EmployeeSummary");

    // Table-per-hierarchy: the derived types share the base table and are told apart by a
    // discriminator, which is what OfType narrows on.
    builder.Entity<Vehicle>();
    builder.Entity<Building>();
}
```
<sup><a href='/samples/Sample.Model/SampleContext.cs#L6-L24' title='Snippet source file'>snippet source</a> | <a href='#snippet-dbContext' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[QueryableView]` is equivalent to putting `[Queryable]` on a type that EF has marked `[Keyless]`. Use it when the keyless configuration is in `OnModelCreating` rather than on the type.


## `[QueryablePoco]`

For a type that is not part of the persisted model at all:

<!-- snippet: queryablePoco -->
<a id='snippet-queryablePoco'></a>
```cs
/// <summary>A day the offices are closed.</summary>
/// <remarks>A POCO that is not part of the persisted model.</remarks>
[QueryablePoco]
public class Holiday
{
    public string Name { get; set; } = "";
    public DateOnly Date { get; set; }

    public static IEnumerable<Holiday> Seed() =>
    [
        new()
        {
            Name = "New Year",
            Date = new(2026, 1, 1)
        },
        new()
        {
            Name = "Workers Day",
            Date = new(2026, 5, 1)
        },
        new()
        {
            Name = "Christmas",
            Date = new(2026, 12, 25)
        }
    ];
}
```
<sup><a href='/samples/Sample.Model/Entities/Holiday.cs#L3-L31' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryablePoco' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The server must supply the data:

<!-- snippet: pocoSourceRegistration -->
<a id='snippet-pocoSourceRegistration'></a>
```cs
// Holiday is a [QueryablePoco]: it has no table, so the server is given its rows.
_.AddPocoSource(Holiday.Seed());
```
<sup><a href='/samples/Sample.WebServer/MinimalRegistration.cs#L15-L18' title='Snippet source file'>snippet source</a> | <a href='#snippet-pocoSourceRegistration' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The registered sequence is wrapped with `AsQueryable()`, so the pipeline runs in memory over LINQ to<!-- include: poco-in-memory. path: /docs/includes/poco-in-memory.include.md -->
Objects, with the same validation, shaping, and limits as a database source. Text operations run
ordinally there: prefix and suffix tests, searches, case conversion, three-way comparison, and text
that is ordered, sought past by a cursor, or aggregated by `Min`, `Max` or a string join. So, as with a
database source, the answer does not depend on the request's culture.<!-- endInclude -->

Registration is **mandatory**. `AddScry` throws at startup if a `[QueryablePoco]` type has no registered source:

```
POCO source 'Holiday' has no data registered. Call options.AddPocoSource<Holiday>(...).
```

See [Server](server.md#poco-sources) for the per-request factory overload.


## `[QueryableComplex]`

For an EF Core **complex type**, a value object with no key of its own, typically mapped to a JSON column:

<!-- snippet: queryableComplex -->
<a id='snippet-queryableComplex'></a>
```cs
[QueryableComplex]
[Sensitive]
public class Address
{
    public string City { get; set; } = "";
    public string Country { get; set; } = "";

    [QueryIgnore]
    public string Zip { get; set; } = "";
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L385-L396' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableComplex' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

paired with the usual EF mapping on the owning entity:

<!-- snippet: complexToJson -->
<a id='snippet-complexToJson'></a>
```cs
builder.Entity<Employee>()
    .ComplexProperty(_ => _.Address)
    .ToJson();
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1397-L1401' title='Snippet source file'>snippet source</a> | <a href='#snippet-complexToJson' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A complex type is **not a root source**: it produces no property on the generated `ScryQuery` and no server resolver. It can be reached only by navigating into it from an opted-in entity, view or POCO, for example `Employee.Address.City`. Its members follow the same exposure rules as any other type's (`[QueryIgnore]` still hides the `Zip` property), and the path depth is limited by `MaxNavigationDepth`, as for any navigation. Scry does not depend on how EF stores the type, whether as a JSON column or as separate columns: the server rebinds the member path onto EF, which translates it either way.

Because it is a member type rather than a source, `[QueryableComplex]` takes no `Name`.

A complex type can also be used as a **collection**, a JSON array of value objects. It is exposed like any other collection, by opting the member in with [`[QueryableCollection]`](#collections):

<!-- snippet: queryableComplexCollection -->
<a id='snippet-queryableComplexCollection'></a>
```cs
// A JSON array of value objects: a complex-type collection mapped into one column. Aggregable and
// flattenable exactly like a collection of entities — the element type being [QueryableComplex]
// rather than a source changes nothing about how a client queries it.
[QueryableCollection]
public List<Address> PreviousAddresses { get; set; } = [];
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L71-L77' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableComplexCollection' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: complexCollectionToJson -->
<a id='snippet-complexCollectionToJson'></a>
```cs
builder.Entity<Employee>()
    .ComplexCollection(_ => _.PreviousAddresses)
    .ToJson();
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1403-L1407' title='Snippet source file'>snippet source</a> | <a href='#snippet-complexCollectionToJson' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

To a client, a collection of a complex type looks the same as a collection of a source: the array can be aggregated and flattened exactly like a collection of entities, and the wire request is identical to one over a collection navigation. Because a complex type is never a source, it cannot have a [row policy](policies.md). Attaching one is refused at startup rather than silently ignored, since a policy that cannot run would look like protection it does not give:

```
'Address' is [QueryableComplex] and carries a row policy, which cannot apply: a policy filters a source, and a complex type is a member type with no source of its own. Filter on the type that owns it instead.
```

The generator and the server both read this attribute, but neither can see EF's `OnModelCreating`, so neither can *infer* which types are complex; the attribute tells them. To catch a mistake early, `MapScry` checks the annotations against the live EF model at startup. It throws if a `[Queryable]` type is actually a complex type, or a `[QueryableComplex]` type is actually a mapped entity:

```
'Address' is marked [Queryable]/[QueryableView] but is an EF complex type in SampleContext. Use [QueryableComplex].
```


## `[ReturnableWith]`

<!-- snippet: returnableWithAttribute -->
<a id='snippet-returnableWithAttribute'></a>
```cs
[Queryable]
[ReturnableWith<VisiblePeopleOnlyPolicy>]
[AttachmentWith<PhotoPolicy>]
public class Person
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    [Attachment(ContentType = "image/png")]
    public byte[]? Photo { get; set; }

    // No content type declared, so a fetch is served as application/octet-stream.
    [Attachment]
    public byte[]? Resume { get; set; }

    public bool Visible { get; set; }

    public int? ManagerId { get; set; }
    public Person? Manager { get; set; }
}
```
<sup><a href='/IntegrationTests/AttachmentTests.cs#L485-L506' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnableWithAttribute' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Names an `IReturnablePolicy<T>` implementation that the server applies to the source **before** any client operator. It is server-only: the generator ignores it and the client never sees it. It is inherited, so a derived type is filtered by its base's policy as well as its own ([Inheritance](#inheritance)). See [Row policies](policies.md).

Four properties set what a row the policy denies produces, by where the query meets it: `RootSingle`, `RootList` and `Navigation`, each a `DeniedRowMode`, and `CollectionNavigation`, a `DeniedCollectionMode`. All four default to `Hide`. See [What a denied row produces](policies.md#what-a-denied-row-produces).

A policy registered in code via `ScryOptions.AddPolicy<TEntity, TPolicy>()` takes precedence over the attribute on the same type.


## Which members are exposed

A member of an opted-in type is exposed when **all** of the following are true:

- It is a property (fields are never exposed).
- It has a **public instance getter**.
- It takes no index parameters.
- It does not carry `[QueryIgnore]`.
- Its type is either a **scalar**, a **reference navigation to another opted-in type**, a **`[QueryableComplex]` type** (optionally `Nullable<>`), or a **collection carrying `[QueryableCollection]`** whose element is an opted-in type or a scalar.

Everything else is excluded without an error, and the member does not appear. Two kinds of member stop the server at startup instead:

- **A member the generator cannot see all of**, such as one inherited from a base in another assembly, one typed as an enum declared in one, or an override that does not repeat an attribute only the other assembly's declaration carries, as [Not exposed](#not-exposed) lists. The generator cannot see what is wrong, so it reports nothing.
- **A misplaced `[PreviousNames]`, `[BinaryTransfer]` or `[Attachment]`**: any of the three on an excluded property, `[BinaryTransfer]` or `[Attachment]` on anything but a `byte[]`, or the two together on one member. The generator reports the attachment cases too: on anything but a `byte[]` as `SCRY004`, and together with `[BinaryTransfer]` as `SCRY006`.

Neither the generator nor the server reads a field, except an enum's values. So `[QueryIgnore]`, `[BinaryTransfer]` and `[Attachment]`, which C# accepts on a field, do nothing there and are not refused, and neither is `[PreviousNames]` on a field that is not an enum value. The field stays unexposed either way.

The diagram follows one member through the checks made while its type is read:

```mermaid
flowchart TD
    M[Property of an opted-in type] --> Q1{"Public instance getter,<br/>no index parameters,<br/>no QueryIgnore?"}
    Q1 -- No --> QX{"Carries PreviousNames,<br/>BinaryTransfer or Attachment?"}
    QX -- No --> X[Excluded, no error]
    QX -- Yes --> R[Refused at server startup]
    Q1 -- Yes --> Q2{Can the generator<br/>see all of it?}
    Q2 -- "No: inherited from a base in another<br/>assembly, typed as an enum declared in one,<br/>or an attribute only that assembly's<br/>declaration carries" --> R
    Q2 -- Yes --> QB{"BinaryTransfer or Attachment<br/>on anything but a byte[],<br/>or both on one member?"}
    QB -- "Yes, and for an attachment<br/>SCRY004 or SCRY006" --> R
    QB -- No --> Q3{Member type?}
    Q3 -- "byte[] with Attachment" --> A["Exposed as attachment<br/>a handle, fetched by row key"]
    Q3 -- "Any other scalar" --> S["Exposed as scalar<br/>predicates, ordering, keys,<br/>aggregates, projection leaves"]
    Q3 -- "Opted-in type, or<br/>QueryableComplex type" --> N["Exposed as navigation<br/>traversable in a member path"]
    Q3 -- "Collection with<br/>QueryableCollection" --> Q5{"Declared as one of the<br/>recognized collection types?"}
    Q5 -- No --> R
    Q5 -- Yes --> Q6{"Element opted in<br/>or a scalar?"}
    Q6 -- Yes --> C["Exposed as collection<br/>aggregable, projectable as a list<br/>flattenable unless it holds values"]
    Q6 -- No --> QX
    Q3 -- Anything else --> QX
```

An exposed member can still be refused at startup:

- An attachment needs a `[Queryable]` entity with a derivable key (the generator reports these as `SCRY005` and `SCRY007`), an [attachment policy](#attachmentwith), and, where it declares a `ContentType`, one of the form `type/subtype`.
- A member that hides an opted-in base's member with `new` has to keep its type. The generator reports this as `SCRY001` ([Inheritance](#inheritance)).
- A [`[Masked]`](#masked) member needs a mask policy, and cannot be a key, an attachment or a complex member.
- A collection is refused when its element's row policy is set to refuse being read through a collection ([Collections](#collections)).


### Scalars

`bool`, `char`, `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal`, `string`, `DateTime`, `DateOnly`, `TimeOnly`, `DateTimeOffset`, `TimeSpan`, `Guid`, `byte[]`, any `enum` declared in the model assembly, and the BCL enums `DayOfWeek`, `DateTimeKind`, and `HttpStatusCode` — plus the `Nullable<>` form of each value type. `nint` and `nuint` are not on the list: their width depends on the machine, so there is no single type a client could be generated with. A member of either type is left out on both sides.

An `enum` from the model that an exposed member, a command's payload or a command's result uses is re-emitted into the generated client code (as `ScryEnums.g.cs`), so the client can compare against it without referencing the model. The enum members' values, the underlying type, and `[Flags]` are copied across, so each enum member means the same on both sides. That includes a combined flag, which is sent by name and resolved through those values.

`DayOfWeek`, `DateTimeKind`, and `System.Net.HttpStatusCode` are not re-emitted. Every client already has them, so a member of one of these types is generated with the BCL type itself (`global::System.DayOfWeek`, `global::System.Net.HttpStatusCode`), and introspection lists no enum for it. The server parses a constant for such a member against the real enum, by name or by number, and refuses any value the enum does not define. It returns values by name. The set is closed: the generator sees only a reference to a type it cannot look inside, so it accepts exactly the names it was given, and the server refuses every other enum declared outside the model, whether in the BCL or not.

`HttpStatusCode` has two traits the other two do not:

- **Some values have two names.** `Redirect` and `Found` are both 302, as are `Ambiguous` and `MultipleChoices` (300), `Moved` and `MovedPermanently` (301), `RedirectMethod` and `SeeOther` (303), and `RedirectKeepVerb` and `TemporaryRedirect` (307). A query can use either name and gets the same rows, but a result contains whichever name the runtime gives the value, which is not necessarily the one the row was written with.
- **It grows.** New runtimes add codes (.NET 5 added `EarlyHints` and `MisdirectedRequest`, among others). Values are returned by name, so a client on a runtime that lacks a code the server returns cannot read that row. A client and server released together, as Scry assumes, run on the same runtime. The case to watch is a client pinned to an older runtime.

Five types of [NodaTime](nodatime.md) are scalars as well: `Instant`, `LocalDate`, `LocalTime`, `LocalDateTime` and `OffsetDateTime`. They are known by name, as the BCL enums are, and a query compares and returns one without taking it apart.

Scalars can be used in predicates, ordering keys, group keys, aggregate selectors, and projection leaves.


### Navigations

A property whose type is another opted-in type is a **reference navigation**. It can be traversed in a member path (`e.Manager.Name`) and projected into, up to `MaxNavigationDepth` segments (default 4). A `[QueryableComplex]` member behaves the same way for traversal (`e.Address.City`); the only difference is at the type level: a complex type is never a root source.

A navigation cannot itself be used as a value: it cannot be compared, ordered by, grouped by, or used as a projection leaf. A projection that names one is rejected with `Projection member must reference a scalar value.`


### Collections

A property whose type is a collection of another opted-in type is a **collection navigation**. Unlike every other member, it stays invisible, even on an exposed type, until it is opted in:

<!-- snippet: queryableCollection -->
<a id='snippet-queryableCollection'></a>
```cs
// Opted in: a client can ask how many lines an order has, or what they total, or return the values
// it names of each line as a list in the row — and nothing deeper than that one list.
[QueryableCollection]
public List<OrderLine> Lines { get; set; } = [];
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L624-L629' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryableCollection' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An exposed collection is **aggregable, and projectable as a list**. A client can query it with `Any`, `All`, `Count`, `Sum`, `Average`, `Min` or `Max`, which the database runs as a correlated subquery and which can appear anywhere a value can. The client can also return its elements as a list inside the row, each element either one value or one object of values. A collection can never be traversed in a member path, ordered by, or returned inside another list or a nested object. See [subqueries](querying.md#collection-subqueries) and [projected collections](querying.md#projected-collections).

The element type must be opted in itself. If it has a [row policy](policies.md), the collection is read through that policy, so an aggregate counts, and a projected collection returns, only the rows a direct query of the element source would have returned. If the policy's [`CollectionNavigation`](policies.md#collections) is set to `Refuse`, the server refuses to start instead, and names the member and the fix.

The element can be a source type or a [`[QueryableComplex]`](#queryablecomplex) type. A collection of a complex type is a **JSON array of value objects**, and behaves identically: how it is stored is up to EF, and none of that reaches the wire.

The collection must be declared as one of a closed set of types that the generator recognizes by name: a one-dimensional array, `List<T>`, `HashSet<T>`, `Collection<T>`, `ObservableCollection<T>`, or one of the `ICollection<T>`, `IEnumerable<T>`, `IList<T>`, `IReadOnlyCollection<T>`, `IReadOnlyList<T>`, and `ISet<T>` interfaces. Any other collection type with `[QueryableCollection]` is refused at startup, with an error naming the member, since a client could never see it.


### Collections of values

The element can also be a [**scalar**](#scalars). This is an EF **primitive collection**, which the provider stores as a JSON column:

<!-- snippet: queryablePrimitiveCollection -->
<a id='snippet-queryablePrimitiveCollection'></a>
```cs
// EF primitive collections — collections of values, which the provider stores as a JSON column.
// They opt in like any other collection; what differs is that their elements are values, so a
// question about them reads the element itself rather than a member of it.
[QueryableCollection]
public List<string> Tags { get; set; } = [];

[QueryableCollection]
public List<int> Scores { get; set; } = [];
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L631-L640' title='Snippet source file'>snippet source</a> | <a href='#snippet-queryablePrimitiveCollection' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

It is opted in the same way and supports the same operations. The one difference is that its elements are values with no members, so a query reads the element *itself*: `_.Tags.Contains("urgent")`, `_.Tags.Any(tag => tag.StartsWith("ex"))`, `_.Scores.Sum()`. See [collections of values](querying.md#collections-of-values).

There is one thing it cannot do, because a bare value is not a row:

- **It cannot be flattened.** `SelectMany` over it is rejected, because the rows it would produce have no members for a following projection, ordering or grouping to name.

It can still be [projected as a list](querying.md#projected-collections): `_.Tags.ToList()` returns the values as they are.

An `enum` element type is re-emitted to clients like any other exposed enum, even when the collection is the only member that uses it.


### Not exposed

- **Collections without `[QueryableCollection]`**, whatever their element type.
- **Collections whose element is neither an opted-in type nor a scalar.** A `List<T>` of a plain POCO stays invisible even with `[QueryableCollection]`.
- **Complex types that are not themselves opted in.** Adding `[QueryableComplex]` to the target type makes it traversable.
- **A type outside the [scalars](#scalars)**, such as `object`, a spatial type, or one of NodaTime's [outside the five](nodatime.md#types-left-out).
- **Write-only or non-public properties, indexers, and fields.**
- **What the generator could not read**: a member inherited from a base in another assembly (generic or not), an enum declared in another assembly (other than the [BCL enums](#scalars) every client already has), an attribute that only another assembly's declaration of an overridden member carries, or a collection type outside the set above. Each is refused at startup, with an error naming the member, rather than exposed to a client that would then report itself stale.


## `[QueryIgnore]`

```cs
[QueryIgnore]
public decimal Salary { get; set; }
```

An ignored member is excluded in two places:

- The source generator never emits it, so client code cannot name it and there is no IntelliSense entry for it.
- The server's schema never registers it, so a hand-crafted request naming it is rejected with `Property 'Salary' is not allow-listed on 'Employee'.`

It is also left out of the default projection: a query with no `Select` returns every allow-listed scalar, and `Salary` is not one of them.

To warn clients before removing a member, deprecate it first with [`[Obsolete]`](#obsolete).


## `[Sensitive]`

```cs
[Sensitive]
public string Password { get; set; } = "";
```

Marks a member that stays queryable, but whose values must not be written to a log or stored in a cache. [`[QueryIgnore]`](#queryignore) hides a member completely; `[Sensitive]` keeps it queryable and blocks the two ways its values could leak.

| | Rule | Why |
| --- | --- | --- |
| A constant compared against it | the query is sent as a `POST` body | a URL is written to the access log of every hop it passes through, and to the `Referer` header of the page's next request |
| It appears in the result | the response is sent with `Cache-Control: no-store` and no `ETag` | a storable response is written to the caller's disk, where it outlives the session that requested it |

Using the member in other ways, such as ordering by it or comparing it with another column, changes nothing: no value is sent in the URL and none comes back.

A [batch](batching.md) is one request with one response, so either rule applied to one of its queries applies to all of them. Send a query that returns a marked member on its own where the rest of the batch is worth [caching](caching.md).

The member appears in the result when the result contains one of its values. A `Min`, a `Max` or a `string.Join` of the member returns values from the rows, so the response is `no-store`. A `Count`, a `Sum` or an `Average` reduces them to a figure that no row contained, so the response is not `no-store`. A query with no `Select` returns every member of the row type it ends on (the derived type after an `OfType`, the collection's element after a `SelectMany`), so a marked member of that type is in the result whether or not the query named it.

The [audit trail](observability.md#the-audit-hook) is the one place where the constant is written on purpose. An `IScryAuditor` receives the request as sent, flagged `Sensitive`, because the auditor belongs to the host and its purpose is to read the query. An auditor that forwards entries somewhere such a value must not go can use the flag to redact or drop them.

The client chooses whether to send a query as a URL or as a body, and the server enforces the rule. A client generated before the member was marked reads its own model, finds nothing sensitive, and sends the query as a URL. The server refuses it with a flag, and the client responds by sending the same request again as a body. This costs one extra round trip and needs no code change. [Which transport a query gets](caching.md#which-transport-a-query-gets) shows this retry beside the client's other choices.

The refusal cannot undo the first leak, since every hop logged the URL before the request reached the server. What it does ensure is that the answer is never cached under that URL, and that a client that gets it wrong finds out: it is refused, sends the request again as a body, and reports itself stale, because marking a member changes the schema stamp. The second rule needs no cooperation from the client at all.

On a type, `[Sensitive]` covers every member read from that type, including members reached by navigating into it from another type. That is how a [`[QueryableComplex]`](#queryablecomplex) type is marked.

Marking a member **changes the [schema stamp](schema-versioning.md)**, unlike [`[Obsolete]`](#obsolete), and for the opposite reason: it changes what an already-deployed client is allowed to do, and changing the stamp is what makes that client report itself stale.

Fields are not a valid target. Nothing in Scry reads fields (the generator and the server both read properties), so the attribute on a field would look like protection while doing nothing.

A refusal message says only what to do, never which member is sensitive. Naming the member would answer "which of these columns is the sensitive one?" for anyone who sent the query. See [Caching](caching.md#the-sharp-edges).


## `[Masked]`

<!-- snippet: maskedMembers -->
<a id='snippet-maskedMembers'></a>
```cs
[Masked<PayPolicy>]
public decimal Rate { get; set; }

[Masked<PayPolicy>]
public string? BankAccount { get; set; }
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L202-L208' title='Snippet source file'>snippet source</a> | <a href='#snippet-maskedMembers' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Marks a member that only some callers may read, on only some rows, as an `IMaskPolicy<T>` decides. Where the policy does not show it, the member reads as null (a navigation as no row, a collection as no elements) wherever a query reads it, so a filter or an aggregate over it says nothing a returned value would not. [`[QueryIgnore]`](#queryignore) hides a member from everyone; `[Masked]` hides its values from every caller its policy does not show them to.

A non-nullable value type, such as `decimal`, is generated as its nullable form (`decimal?`), so it can hold the null that a hidden value reads as. Marking one therefore **changes the [schema stamp](schema-versioning.md)**. A `string` or a `byte[]` is generated as `string?` or `byte[]?`, which leaves the stamp as it was. A bare `[Masked]` names no policy, and the host attaches one in code. The host can attach a policy only to a member the model marks. A key, an attachment and a complex member cannot be masked. See [Masked members](masking.md).


## `[BinaryTransfer]`

<!-- snippet: binaryTransferMember -->
<a id='snippet-binaryTransferMember'></a>
```cs
// Travels as a raw multipart part in HTTP responses instead of base64 in the JSON payload, and —
// being a photograph of a person — is never written to a cache that outlives the session reading it.
[BinaryTransfer]
[Sensitive]
public byte[] Avatar { get; set; } = [];
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L59-L65' title='Snippet source file'>snippet source</a> | <a href='#snippet-binaryTransferMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A `byte[]` member's values are normally sent as base64 strings inside the JSON payload, which adds 33% to their size and an encode and decode on each end. `[BinaryTransfer]` opts a member out of that: over HTTP, its values are sent as raw `multipart/mixed` parts next to the JSON, on the query, stream and batch endpoints. See [Binary transfer](wire-format.md#binary-transfer) for the format.

It is a transfer encoding, not a shape change:

- The generated client, validation surface, introspection, and [schema stamp](schema-versioning.md) are exactly the same as without the attribute. Adding or removing it is never a schema change that a client can see, and the member can still be filtered, ordered by and projected like any other scalar.
- Every non-HTTP transport (`ScryProcessor` hosted directly) keeps inline base64.
- The client reads both forms, so the server model can add the attribute at any time.

Only a `byte[]` member exposed to clients can carry it. On anything else, it fails server startup, as a misplaced `[PreviousNames]` does.


## `[Attachment]`

<!-- snippet: attachmentMember -->
<a id='snippet-attachmentMember'></a>
```cs
[Queryable]
[AttachmentWith<UnsealedContractsPolicy>]
public class Contract
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    // Never read by a query. A client sees a handle and fetches the bytes by this row's key, and the
    // declared content type is what that fetch is served as.
    [Attachment(ContentType = "application/pdf")]
    public byte[]? Document { get; set; }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L807-L820' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`[Attachment]` is the other way to expose a `byte[]`, with the opposite trade-off from `[BinaryTransfer]`: the query never reads the value at all. Instead, the client gets a handle containing the row's key, and exchanges it for the bytes with a second request if and when it needs them. See [Attachments](attachments.md).

It **is** a shape change, and that is the whole difference between the two:

| | `[BinaryTransfer]` | `[Attachment]` |
| --- | --- | --- |
| Client member type | `byte[]`, unchanged | `ScryAttachment` |
| Read by the query | Yes | Never |
| Transferred | With every row that projects it | Only when the handle is opened |
| Schema stamp | Unchanged | Changes, because the surface really did change |
| Filterable, orderable, projectable as a value | Yes | No |
| Authorization | The source's row policy | That, **and** a mandatory `IAttachmentPolicy<T>` |

Use `[BinaryTransfer]` when the bytes are needed with the row and only the encoding is worth improving, such as a thumbnail on every row of a list. Use `[Attachment]` when they usually are not needed: a document, a full-size image, or anything large enough that fetching it for every row is a cost worth avoiding.

The constraints are checked twice, by the generator when it builds the client's query models and again at server startup:

- Only a `byte[]` member (`SCRY004`).
- Only on a `[Queryable]` entity, since a view or a POCO has no primary key to fetch by (`SCRY005`).
- Never together with `[BinaryTransfer]`, since the combination asks for the value to be both fetched and not fetched (`SCRY006`).
- The row's key must be derivable: from `[Key]` where present, otherwise a member named `Id`, otherwise `{TypeName}Id` (`SCRY007`).
- The type must have an [attachment policy](attachments.md#the-policy), or the server refuses to start.

`ContentType` is optional and sets the media type of the bytes. The fetch is served with that type, and tooling uses it to name a download. Without it, the bytes are served as `application/octet-stream`, which identifies them only as bytes. A value that is not of the form `type/subtype` fails server startup. An override of an attachment member is served with the content type of the declaration it overrides, unless the override has its own `[Attachment]`. See [Content type](attachments.md#content-type).


## `[AttachmentWith]`

Names the `IAttachmentPolicy<T>` that authorizes this type's `[Attachment]` members. The `Contract` class in the [`[Attachment]`](#attachment) example above names its check this way. Like [`[ReturnableWith]`](#returnablewith), it is server-only and inherited: a subclass cannot drop the check its base carries. `ScryOptions.AddAttachmentPolicy<TEntity, TPolicy>()` does the same in code, and takes precedence over the attribute on the same type.

Unlike row policies, a type has exactly one attachment check. The check is a yes/no decision rather than a filter, so the nearest declaration decides; combining several would only raise the question of what a disagreement means. Row policies still apply as well; see [Attachments](attachments.md#security). A policy on a subclass is not asked of a fetch [through a base source](attachments.md#fetching-through-a-base-source), so the server refuses to start where the two differ.


## `[Command]`

<!-- snippet: commandMessages -->
<a id='snippet-commandMessages'></a>
```cs
/// <summary>Deletes one employee — an inactive one, by the sample's policy.</summary>
[Command(typeof(Employee))]
public class DeleteEmployee
{
    public int Id { get; set; }
}

/// <summary>Renames one employee. A name containing "slow" takes a while, to show a command going pending.</summary>
[Command(typeof(Employee))]
public class RenameEmployee
{
    public int Id { get; set; }

    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";
}

/// <summary>Deactivates or reactivates one employee: what makes a row deletable, and deletable again.</summary>
[Command(typeof(Employee))]
public class SetEmployeeActive
{
    public int Id { get; set; }
    public bool Active { get; set; }
}

/// <summary>Hires an employee, answering with the new row's id.</summary>
[Command(Result = typeof(EmployeeCreated))]
public class CreateEmployee
{
    [StringLength(100, MinimumLength = 1)]
    public string Name { get; set; } = "";

    public int DepartmentId { get; set; }
    public Status Status { get; set; }
}

public class EmployeeCreated
{
    public int Id { get; set; }
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L3-L44' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandMessages' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Declares a [command](commands.md): a write that the client sends through the generated `Query.Commands` and that the server binds into this class. Its public read-write properties are its payload: scalars, enums, `byte[]`, nullable versions of those, lists of those, and [files](#commandfile). The payload includes properties inherited from a base in the model assembly, generic or not, in the same way as a source's members ([Inheritance](#inheritance)).

- The type, if given, is the opted-in `[Queryable]` entity the command acts on. A view, a POCO or a complex type has no key to read the row by, so the generator rejects one (`SCRY009`). The command carries the target's key in a property named like the key member or `{Target}{Key}`. The target's query model gets two members computed from the command's policy: a `bool` named `Can{Command}`, and a `string?` named `WhyNot{Command}` that holds the reason when the answer is no.
- `Name` renames the command on the wire. A renamed command keeps answering to its old name where the class lists it in `[PreviousNames]` ([Renaming](#renaming)).
- `Result` names the class the command returns. It must be declared in the model assembly and must not be generic, open or closed; the generator rejects a generic one (`SCRY015`), and so does the server. It may derive from a generic base.
- `Policy` names an `ICommandPolicy<TCommand>` or `ICommandPolicy<TCommand, TEntity>`. Like [`[ReturnableWith]`](#returnablewith), it is server-only: the generator ignores it. `ScryOptions.AddCommandPolicy` takes precedence over it.
- `IgnoreQueryFilters` finds a targeted command's row past the model's query filters, for a restore whose row a soft-delete filter hides. Only the filters the host lets queries lift are lifted. See [Restoring a row](query-filters.md#restoring-a-row).
- `WhileReadOnly` lets the command be sent while the host's read-only policy refuses commands. See [A server that takes no commands](command-policies.md#a-server-that-takes-no-commands). Like `Policy`, both are server-only.

The class is bound into a new instance on the server, so it must be a concrete class with a public parameterless constructor: not abstract, not generic, not a struct (`SCRY017`). `[Command]` is not inherited: a class that derives from a command is a command only if it carries the attribute itself.

A command class is not a source: it adds nothing to the query surface, and a type cannot be both a command and a source.


## `[Capability]`

<!-- snippet: targetedCapability -->
<a id='snippet-targetedCapability'></a>
```cs
[Capability(typeof(Board), Policy = typeof(PinPolicy))]
public class Pin;
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L323-L326' title='Snippet source file'>snippet source</a> | <a href='#snippet-targetedCapability' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Declares a [capability](capabilities.md): something a caller may or may not do that is not a command. The client reads it the same way as a command's capability, but never sends it. Only the class name matters: Scry reads none of its members.

- The type, if given, is the opted-in `[Queryable]` entity the capability is decided for, row by row (`SCRY020` otherwise). Its query model gets `Can{Capability}` and `WhyNot{Capability}`, as a targeted command's does.
- `Name` renames the capability. A capability and a command share one set of names, and a renamed one keeps answering to its old name where the class lists it in `[PreviousNames]` ([Renaming](#renaming)).
- `Policy` names an `ICapabilityPolicy<TCapability>` or `ICapabilityPolicy<TCapability, TEntity>`. It is server-only, and `ScryOptions.AddCapabilityPolicy` takes precedence over it. A capability with neither refuses to start.

A capability class is not a source and not a command, and a type cannot be more than one of the three. Like `[Command]`, `[Capability]` is not inherited.


## `[CommandIgnore]`

Keeps a command property out of the payload so that the server can fill it: a client cannot send it, and the generated command class does not include it. A command property with `[QueryIgnore]` instead is refused, since that attribute hides a member of a *source*. An override of a property declared in another assembly must repeat the attribute, as with the source attributes ([Inheritance](#inheritance)).


## `[CommandFile]`

<!-- snippet: commandFileMessage -->
<a id='snippet-commandFileMessage'></a>
```cs
/// <summary>Gives one employee a photo. Its bytes follow the command, and are never inside it.</summary>
[Command(typeof(Employee))]
public class SetEmployeePhoto
{
    public int Id { get; set; }

    [CommandFile(200_000, "image/svg+xml")]
    public ScryFile Photo { get; set; } = null!;
}
```
<sup><a href='/samples/Sample.Model/Commands/EmployeeCommands.cs#L46-L56' title='Snippet source file'>snippet source</a> | <a href='#snippet-commandFileMessage' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Says what a command's [file](commands.md#files) takes: the most bytes it may have, and then the content types it may be sent as, each as `type/subtype` or `type/*`. With none named, any is taken. It goes on a property of the type `ScryFile`, and every `ScryFile` in a payload has to have one. The generator reports one without the other, a size that is not above zero and a content type that is not one (`SCRY022`), and the server refuses to start for the same reasons.

The generated command's property is a `ScryUpload`, and holds the same limits, so that a client refuses a file the server would. Changing them does not change the [schema stamp](wire-format.md#schema-stamp), since the server always goes by its own. So a client generated before a size was raised goes on refusing the larger files until it is generated again, and is not told it is stale.


## Naming a source

The source name is part of the **wire contract**. Without a fixed name, renaming the CLR type would change the `root` of every request and break clients that are already deployed. So `[Queryable]`, `[QueryableView]` and `[QueryablePoco]` each take a `Name`, which keeps the wire name fixed when the CLR type is renamed:

<!-- snippet: namedSource -->
<a id='snippet-namedSource'></a>
```cs
/// <summary>
/// Exposed to clients as 'Region', so the CLR type can be renamed without changing the wire
/// contract. Adopting Name was itself a wire rename — it had been exposed as 'SalesRegion' — so the
/// old name is carried as a previous name. Has no DbSet; it exists to pin the naming behaviour.
/// </summary>
[Queryable(Name = "Region")]
[PreviousNames("SalesRegion")]
public class SalesRegion
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L691-L704' title='Snippet source file'>snippet source</a> | <a href='#snippet-namedSource' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Name` does not help when the **wire name itself** has to change; for that, see [Renaming](#renaming).

The generated entry point uses the configured name, while the **model class name is still derived from the CLR type**:

<!-- snippet: GeneratorTests.NamedSources#ScryQuery.g.verified.cs -->
<a id='snippet-GeneratorTests.NamedSources#ScryQuery.g.verified.cs'></a>
```cs
//HintName: ScryQuery.g.cs
// <auto-generated/>
#nullable enable
#pragma warning disable CS0612, CS0618
global using global::Scry.Linq;
namespace Scry.Generated;

/// <summary>Entry point for writing LINQ queries against the allow-listed sources.</summary>
public sealed class ScryQuery
{
    /// <summary>
    /// A hash of the queryable surface this client was generated against. Attached to each
    /// request so the server can identify a client generated against a different model.
    /// </summary>
    public const string SchemaStamp = "wD-O0DfMZ_zvEg8p";

    global::Scry.ScryClient client;

    public ScryQuery(global::Scry.ScryClient client)
    {
        this.client = client;
        client.SchemaStamp = SchemaStamp;
    }

    public global::System.Linq.IQueryable<EmployeeQueryModel> Staff =>
        client.Source<EmployeeQueryModel>("Staff", ["Id", "Name"]);

    public global::System.Linq.IQueryable<EmployeeSummaryQueryModel> Headcount =>
        client.Source<EmployeeSummaryQueryModel>("Headcount", ["Total"]);

    public global::System.Linq.IQueryable<HolidayQueryModel> PublicHoliday =>
        client.Source<HolidayQueryModel>("PublicHoliday", ["Name"]);

    public global::System.Linq.IQueryable<OrderQueryModel> Order =>
        client.Source<OrderQueryModel>("Order", ["Amount"]);
}
```
<sup><a href='/src/Scry.SourceGenerator.Tests/GeneratorTests.NamedSources%23ScryQuery.g.verified.cs#L1-L36' title='Snippet source file'>snippet source</a> | <a href='#snippet-GeneratorTests.NamedSources#ScryQuery.g.verified.cs' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

This split is deliberate. `Name` controls the public names; `{Type}QueryModel` stays tied to the type so that the server's introspection output and the generator's output match exactly. That is what lets the [explorer](explorer.md) synthesize an identical model.

The server derives the same names: its introspection lists this source as `Region`, with the model `SalesRegionQueryModel`, and lists no `SalesRegion` source.

Details:

- A blank or whitespace-only `Name` is treated as unset and falls back to the type name.
- Names are compared ordinally and case-sensitively.
- Two sources with the same name are an error on both sides: the generator reports `SCRY002` and emits nothing, and the server throws `Duplicate queryable source name '...'` at startup. Two types with the same name in different namespaces also collide when neither sets `Name`, on both the source name and the type name, so the next point applies to them as well.
- Two opted-in types with the same *type* name are refused even when their source names differ, for example `[Queryable(Name = "SalesOrder")] Sales.Order` next to `[Queryable(Name = "PurchaseOrder")] Purchasing.Order`, or two `[QueryableComplex] Address` types. A query model is named `{Type}QueryModel` after the CLR type, so the client would declare `OrderQueryModel` twice. The generator reports this as `SCRY002` too, and the server throws at startup, naming both types; the fix is to rename one.
- **A name has to be writable as a C# property name.** It is more than a wire name: it is also the property name on the generated `ScryQuery` and on the model the explorer synthesizes from introspection. So a name that C# cannot express there is refused rather than emitted. That rules out spaces, punctuation, a leading digit, and the reserved keywords (`class`, `string`, `int`, …). Contextual keywords are allowed: `record`, `var`, and `where` are all legal property names, so they are legal source names. Unicode letters are allowed too, by the same rule the language uses. Members and enum values are different: one named with a reserved keyword is emitted with a verbatim `@` prefix, and its wire name stays without the prefix.

  As with a duplicate, both sides refuse such a name: the generator reports `SCRY003` and emits nothing, and the server throws at startup. So the mistake is caught whichever side is built first. A verbatim `@` prefix does not get around the rule: the wire name would then contain an `@` that is not part of the name.

  This rule applies only to the *current* name. A [`[PreviousNames]`](#renaming) entry is only a wire name (the generator never emits one), so the rule does not apply to it.


## Renaming

Five kinds of name appear on the wire, and renaming any of them breaks a client that has not been regenerated:

| Wire name | Appears as | Renamed by |
| --- | --- | --- |
| Source | `root` of a request | renaming the CLR type, or changing/adopting/dropping `Name` |
| Member | segments of a member path, and projection keys | renaming the property |
| Enum value | an enum constant's value | renaming the enum member |
| Command | the `command` of a command request, an entry of the capabilities document, and `Can{Name}` and `WhyNot{Name}` on a targeted one's target | renaming the class, or changing/adopting/dropping `Name` |
| Capability | an entry of the capabilities document, and the same two members on a targeted one's target | the same |

`[PreviousNames]` gives each of them a migration window. The server keeps accepting the old name, so deployed clients keep working until they are replaced by regenerated ones.

On a source, it is used alongside `Name`. The [example above](#naming-a-source) was exposed as `SalesRegion` before it adopted `Name = "Region"`, so it lists the old name. Previous names belong only to the source they are written on. An opted-in type that derives from it has its own wire name and inherits none of the base's previous names, so the old name still resolves only to the base.

On a member:

<!-- snippet: previousNamesMember -->
<a id='snippet-previousNamesMember'></a>
```cs
// Renamed from 'FullName'; the previous name still resolves for clients generated before it.
[PreviousNames("FullName")]
public string Name { get; set; } = "";
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L41-L45' title='Snippet source file'>snippet source</a> | <a href='#snippet-previousNamesMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On an enum value:

<!-- snippet: previousNamesEnumValue -->
<a id='snippet-previousNamesEnumValue'></a>
```cs
public enum Status
{
    FullTime,
    PartTime,

    // Renamed from 'Freelancer'; enum value names are sent on the wire as constants, so clients
    // generated before the rename keep resolving.
    [PreviousNames("Freelancer")]
    Contractor
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L3-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-previousNamesEnumValue' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

On a command or a capability, on its class:

<!-- snippet: renamedCommand -->
<a id='snippet-renamedCommand'></a>
```cs
[Command(typeof(Shift), Policy = typeof(CloseShiftPolicy))]
[PreviousNames("ShutShift")]
public class CloseShift
{
    public int Id { get; set; }
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1006-L1013' title='Snippet source file'>snippet source</a> | <a href='#snippet-renamedCommand' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A client generated before the rename is then still served in each place it uses the old name:

- **Sending.** A command sent as `ShutShift` is `CloseShift`: the same class, policies, validators and handler.
- **Asking what the caller may do.** The capabilities document lists a renamed command or capability under each name it answers to, decided once. That request carries nothing saying which client is asking, so the server cannot choose one name for it.
- **Reading a row.** A targeted one's `CanShutShift` and `WhyNotShutShift` are aliases of `CanCloseShift` and `WhyNotCloseShift` on its target and every type deriving from it, so a query with no `Select`, which reads them, is still answered.

Three things keep the name they were given. An audit entry, a mailbox entry and the `scry.command` metric tag hold the name the client sent, so a renamed command is counted under both until its clients have refreshed. What a bus calls the message is the bus's own: one that names a message for its class needs the old class name registered with it, in its own configuration. And a payload property is bound by its name, which nothing bridges: rename one by adding the new property and reading either.

`[PreviousNames]` is deliberately **server-side only**. Generated clients never send a previous name, and previous names are excluded from introspection and from the [schema stamp](wire-format.md#schema-stamp). So a rename still changes the stamp and is still reported as drift. That is the intent: the stale client is detected and prompted to reload ([Schema versioning](schema-versioning.md#detecting-a-stale-client)) while its in-flight queries keep succeeding, rather than failing first and being diagnosed afterwards.


### The response side

Accepting an old name is not enough on its own: the response must also use keys the old client can read. Response keys always come from the **request's** projection, and a generated client always sends one. The entry point passes its scalar member names to `Source` (visible in the [generated entry point above](#naming-a-source)), so a query with no `Select` still projects them explicitly.

So the client names its own columns on every request, and the server returns those names exactly as sent; it never substitutes its own. A member rename therefore works in both directions without the server having to work out which version of the client sent the request.

The server's own default projection is still used for a request that names no members, such as one built by hand or sent by any caller that is not generated. Those callers have no fixed model to match, so they get the current names.

**Enum values are handled differently.** A renamed value in a *result* is serialized under its current name, because unlike a key, a value cannot be written under two names. Instead, the mapping is sent separately. When the request's stamp differs from the server's, the response includes [`enumAliases`](wire-format.md#response) (current name → previous names, taken directly from `[PreviousNames]`). The client's enum reader then maps a name it does not know to a previous name it does know. The payload stays canonical, and no aliases are sent when the stamps match.

If a name still cannot be resolved, because the value was renamed without a `[PreviousNames]` entry or was removed, the client throws `ScryStaleClientException` rather than a bare `JsonException`, so the failure names its cause. The fix is to regenerate the client, or reload the deployed app.

Entries are meant to be **pruned** once deployed clients have been updated. Keeping them forever builds up exactly the compatibility debt that the one-surface-at-a-time design avoids. [Client usage](client-usage.md#what-can-be-taken-away) reports which of them a client still asks for.

Once pruned, treat a retired name as **retired for good**, and do not reuse it for something else. Every other mistake here shows up as an error: an unknown name causes a rejected query or a `ScryStaleClientException`. Reuse is the one mistake that produces *no error at all*. A client old enough to still send the retired name gets whatever now has that name, and a reused enum value name maps an old client's row to the wrong member, with no error anywhere. The startup checks cannot catch this, because by then nothing records that the name ever meant something else.

Details:

- Previous names are the previous *wire* names, not previous CLR names. A CLR type renamed behind a fixed `Name` never changed its wire name and needs no entry.
- They are compared ordinally and case-sensitively, like every other name on the wire.
- The server throws at startup if a previous name is blank, collides with a current source, member, enum value, command or capability, duplicates another previous name in the same scope, or is applied to something with no wire name of its own: a `[QueryableComplex]` type, a `[QueryIgnore]`d property, or a type with no opt-in attribute. Commands and capabilities are one scope, as they share one set of names, and a previous name whose `Can` or `WhyNot` member the target already answers to is refused too.
- A renamed enum value with no matching entry is rejected as an invalid query (`'X' is not a value of enum 'Y'`), not reported as a server fault.


## `[Obsolete]`

`ObsoleteAttribute` on a model type or an exposed member:

<!-- snippet: obsoleteMember -->
<a id='snippet-obsoleteMember'></a>
```cs
// Deprecated rather than removed: still queryable, still validated, still executed — clients are
// only warned, at their next rebuild. [QueryIgnore] is what takes it off the surface for good.
[Obsolete("Counts open roles too; use the Region rollup.")]
public int Headcount { get; set; }
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L715-L720' title='Snippet source file'>snippet source</a> | <a href='#snippet-obsoleteMember' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The client never references the model assembly, so on its own a deprecation would not reach the client. Instead, the generator copies it onto the generated query model, the member, and the `ScryQuery` entry point, so a query that uses a deprecated source or member gets a warning where it is written.

A member that overrides a deprecated member is deprecated too, as in C#, where a use of an override binds to the declaration it overrides. The nearest deprecation along the override chain is the one copied. A type's deprecation applies only to that type: a type that derives from a deprecated type is not deprecated unless it is marked itself.

`[Obsolete]` warns clients for a while before `[QueryIgnore]` removes the member. Use the two in sequence:

| | Server behaviour | Client behaviour |
| --- | --- | --- |
| `[Obsolete]` | Unchanged — still allow-listed, still validated, still executed | Compiles, with a warning |
| `[QueryIgnore]` | Removed from the schema; a request naming it is rejected | Not emitted at all; cannot be named |

Because it is advisory, three things follow:

- **The `error: true` flag is deliberately dropped.** `[Obsolete("...", error: true)]` on the model still reaches the client as a plain warning. Making it break the client build would misrepresent the server, which executes the query either way, and the client author's only way to unblock themselves would be to suppress it. `[QueryIgnore]` is the hard stop, and the server enforces it.
- **It stays out of the [schema stamp](schema-versioning.md).** Deprecating something leaves the queryable surface exactly as it was, so the stamp does not change and no deployed client is reported as stale. Clients learn about it at their next rebuild, which is the point of a deprecation window.
- **Generated files suppress `CS0612`/`CS0618` internally.** A deprecated model type is still referenced by every navigation to it and by its own entry point. That is generated code the consumer cannot edit, so without the suppression `TreatWarningsAsErrors` would fail the build. Uses in the consumer's own query code are outside those files and still warn.

The [explorer](explorer.md) shows the same deprecations: it rebuilds the models from introspection, which includes the message for each source, type, and member.


## Comments

A documentation comment is not an annotation, but it is read from the model along with them. Where the model's project has `GenerateDocumentationFile` on, the `<summary>` of each thing a client can see is written on what is generated from it ([Comments](source-generator.md#comments)). The allow-list decides whose: the comment on a `[QueryIgnore]`d member, a type that is not opted in or a `[CommandIgnore]`d property is never read, and a `<see cref="…"/>` that names one is written as `…`.

So a comment on an opted-in type has two sets of readers. What is meant for the people who maintain the model belongs in `<remarks>`, or in an ordinary `//` comment, and neither is carried.


## Keeping the two readers aligned

The generator reads these attributes from the model DLL's metadata at build time, and the server reads them by reflection at startup. Scry's tests hold the two to the same surface. The server's reading is the one every request is checked against, whatever the client was generated against. [contributing.md](../contributing.md#keeping-the-readers-aligned) says how the two are kept in step.
