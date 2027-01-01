# Row policies

A row policy narrows a source to the rows the caller is allowed to see, **before** any client operator is applied. It is the mechanism for tenant scoping and row-level security. Soft delete usually belongs in an EF [query filter](query-filters.md) instead; [What a policy is not](#what-a-policy-is-not) says when.

<!-- snippet: returnablePolicyInterface -->
<a id='snippet-returnablePolicyInterface'></a>
```cs
public interface IReturnablePolicy<T>
{
    IQueryable<T> Filter(IQueryable<T> source, ScryPolicyContext context);
}
```
<sup><a href='/src/Scry.Server/IReturnablePolicy.cs#L9-L14' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnablePolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Which mechanism

A row policy is one of seven ways a server decides what a caller may do. Each answers a different question:

| Mechanism | Decides | Declared | Runs | A refused caller sees |
| --- | --- | --- | --- | --- |
| [Row policy](#writing-a-policy), `IReturnablePolicy<T>` | Which rows of a source the caller may read | `[ReturnableWith<TPolicy>]` on the type, or `AddPolicy` | In the query, translated with it, before any client operator, wherever the source is reached | Fewer rows, or null through a navigation; a `403` where the policy is set to [`Error`](#what-a-denied-row-produces) |
| [Cached row policy](#when-the-decision-is-too-expensive-for-sql), `ICachedRowPolicy<T>` | The same, one row at a time in C# | `AddCachedPolicy`, with the column that shows a row changed | In C#, before the query runs, only for rows not yet decided in the caller's scope; the answers are remembered, and the query carries a test against the allowed keys | As a row policy |
| [Mask](masking.md), `IMaskPolicy<T>` | On which rows a member's value is shown to the caller | `[Masked]` or `[Masked<TPolicy>]` on the member; `AddMaskPolicy` replaces the policy | In the query, wherever the member is read: a filter, an ordering, a key or an aggregate as well as a projection | The value as null, a navigation as no row, a collection as no elements |
| [Query filter](query-filters.md), EF's `HasQueryFilter` and `IQueryFilterPolicy` | Rows the model hides by default, such as deleted or archived ones, and which callers may ask to see them | `HasQueryFilter` in the model; `AllowIgnoringQueryFilters` lets a query lift it | In every query EF composes; the lift policy once per query that lifts | The rows stay hidden; a refused lift is a `403` |
| [Capability](capabilities.md), `ICapabilityPolicy<T>` | Whether the caller may do something that is not a command, optionally per row | A `[Capability]` class in the model; `AddCapabilityPolicy` replaces its policy | When the capabilities document is asked for, and per row where a query reads `Can{X}` | `false` and a reason. A capability enforces nothing itself |
| [Attachment policy](attachments.md#the-policy), `IAttachmentPolicy<T>` | Whether the caller may fetch an attachment's value | `[AttachmentWith<TPolicy>]` or `AddAttachmentPolicy`; required for every attachment | On the attachment route, before the row is read | A `404`, the same as a row that does not exist |
| [Command policy](command-policies.md), `ICommandPolicy<T>` and `ICommandPayloadPolicy<T>` | Whether the caller may send a command, against which rows, and with what payload | `[Command(Policy = ...)]`, or `AddCommandPolicy` or `AddCommandPayloadPolicy` | On the command route, before the command is accepted; also when the capabilities document is asked for, and per row where a query reads `Can{Command}` | A `403` with the refusal; a `404` for a target it may not act on, or a `409` with the policy's reason |

A host-wide switch sits in front of every command policy: [`UseReadOnlyPolicy`](command-policies.md#a-server-that-takes-no-commands) refuses every command not marked `WhileReadOnly`, the same way for every caller.

### How they compose in a query

For each query, the server applies them in this order:

1. The validator checks the request against the allow-list and the limits. A rejected request goes no further.
2. Where the query starts with `ignoreQueryFilters`, the query-filter policy is asked. A refusal is a `403`.
3. The source is resolved through EF, so the model's query filters apply, less any the query lifts.
4. The source's row policies narrow it, base-most first. A cached policy is a test against the keys it allows.
5. The client's operators run over what is left.
6. Every member read is rebound: a masked member through its mask, a navigation into a policied source through that source's row policies, and a `Can{X}` or `WhyNot{X}` member through its policy.
7. Before the query runs, each cached policy decides the rows it has not yet decided, and a policy set to `Error` is checked for denied rows, which is a `403`.
8. The query runs, and each row is shaped into the response.

The same order as a flowchart:

```mermaid
flowchart TD
    V["A query that<br/>passed validation"] --> L{"Carries<br/>ignoreQueryFilters?"}
    L -- Yes --> Q{"Query-filter<br/>policy allows<br/>the caller?"}
    Q -- No --> D["403 Forbidden"]
    Q -- Yes --> S
    L -- No --> S["Resolves the source,<br/>EF query filters<br/>less any lifted"]
    S --> RP["Applies the row policies,<br/>base-most first.<br/>A cached one is<br/>key IN @allowed"]
    RP --> B["Rebinds each operator<br/>onto the model's<br/>CLR types"]
    B --> M{"Each member<br/>an operator<br/>reads"}
    M -- Masked --> MK["A CASE: null where<br/>its mask policy<br/>hides it"]
    M -- "A navigation or<br/>collection into a<br/>policied source" --> NV["Read through that<br/>source's row policies"]
    M -- "Can{X} or<br/>WhyNot{X}" --> CP["Decided by its policy,<br/>row by row"]
    M -- "Any other" --> P
    MK --> P["Brings cached policies<br/>up to date, then probes<br/>for denied rows where<br/>a policy says Error"]
    NV --> P
    CP --> P
    P -- "A denied row" --> D
    P -- "A cached-policy limit" --> E["500 ExecutionFailed"]
    P --> X["Executes through<br/>the provider, shaping<br/>each row with the<br/>projection plan"]
    X --> OK["200 with the result"]
```

A masked collection is filtered to no elements rather than read through a `CASE`; [Masked members](masking.md) says how a navigation and a collection are hidden.

A join's inner side, a set operand and a membership source are resolved the same way, steps 3 and 4 included. So each mechanism works within what the ones before it allowed: a client filter narrows within the row policies, a mask hides values within rows the policies allowed, and a capability is decided only for rows the caller can read. The attachment policy is not part of a query, and a command policy is only through `Can{Command}` and `WhyNot{Command}` (step 6). Each also runs on its own route: the attachment policy before the row is looked up through its source's row policies, and a command policy in the order [The order of the checks](command-policies.md#the-order-of-the-checks) gives.


## Writing a policy

<!-- snippet: returnablePolicy -->
<a id='snippet-returnablePolicy'></a>
```cs
/// <summary>A row policy that scopes <see cref="Employee"/> queries to active rows only.</summary>
public sealed class ActiveOnlyPolicy :
    IReturnablePolicy<Employee>
{
    public IQueryable<Employee> Filter(IQueryable<Employee> source, ScryPolicyContext context) =>
        source.Where(_ => _.Active);
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1158-L1166' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnablePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The `context` carries the request-scoped service provider, the active `DbContext`, and the call's HTTP headers:

<!-- snippet: policyContext -->
<a id='snippet-policyContext'></a>
```cs
public sealed class ScryPolicyContext(
    IServiceProvider services,
    DbContext db,
    IHeaderDictionary requestHeaders,
    IHeaderDictionary responseHeaders)
{
    /// <summary>Context for a processor hosted outside the HTTP endpoint, which has no headers.</summary>
    public ScryPolicyContext(IServiceProvider services, DbContext db) :
        this(services, db, new HeaderDictionary(), new HeaderDictionary())
    {
    }

    /// <summary>The request-scoped service provider (e.g. for the current user/tenant).</summary>
    public IServiceProvider Services { get; } = services;

    /// <summary>The active <see cref="DbContext"/>.</summary>
    public DbContext Db { get; } = db;

    /// <summary>
    /// The headers the caller sent. Client-supplied and therefore untrusted — hint data, never an
    /// authorization input.
    /// </summary>
    public IHeaderDictionary RequestHeaders { get; } = requestHeaders;

    /// <summary>The headers of the response being built. Writes here reach the client.</summary>
    public IHeaderDictionary ResponseHeaders { get; } = responseHeaders;
}
```
<sup><a href='/src/Scry.Server/ScryPolicyContext.cs#L7-L35' title='Snippet source file'>snippet source</a> | <a href='#snippet-policyContext' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A typical policy resolves what it needs from DI. This one reads the caller's department from a service that the host fills in from the authenticated principal, and returns only the employees in that department:

<!-- snippet: policyFromServices -->
<a id='snippet-policyFromServices'></a>
```cs
// The department the caller works in. A host fills it in from the authenticated principal.
public sealed class CallerDepartment
{
    public required string Name { get; init; }
}

public sealed class CallerDepartmentPolicy :
    IReturnablePolicy<Employee>
{
    public IQueryable<Employee> Filter(IQueryable<Employee> source, ScryPolicyContext context)
    {
        var department = context.Services.GetRequiredService<CallerDepartment>().Name;
        return source.Where(_ => _.Department!.Name == department);
    }
}
```
<sup><a href='/src/Scry.Tests/PolicyServiceTests.cs#L71-L87' title='Snippet source file'>snippet source</a> | <a href='#snippet-policyFromServices' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The returned `IQueryable<T>` is composed into the query, so the filter is translated to SQL along with everything else. It is not a post-filter over materialized rows.


## Reading and writing headers

`RequestHeaders` holds the headers the caller sent, and `ResponseHeaders` holds the headers of the response being built. When the query comes through `MapScry`, these are the live `HttpContext` dictionaries, so a write goes straight onto the response and does not need to be copied there. This policy filters nothing. It copies the caller's correlation header onto the response:

<!-- snippet: echoHeaderPolicy -->
<a id='snippet-echoHeaderPolicy'></a>
```cs
public sealed class EchoHeaderPolicy :
    IReturnablePolicy<Sample.Model.Order>
{
    public IQueryable<Sample.Model.Order> Filter(IQueryable<Sample.Model.Order> source, ScryPolicyContext context)
    {
        context.ResponseHeaders["X-Scry-Echo"] = context.RequestHeaders["X-Correlation"];
        return source;
    }
}
```
<sup><a href='/IntegrationTests/HttpRoundTripTests.cs#L1307-L1317' title='Snippet source file'>snippet source</a> | <a href='#snippet-echoHeaderPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

A policy runs while the query is being built, before the response starts, on both the query endpoint and the stream endpoint. On the stream endpoint the headers are fixed once the first row is written, and the policy has run by then. So a header write takes effect, except in two cases where the headers have already been sent:

- a live query's runs after the first;
- the entries of a batch answered after the batch began sending. A batch begins sending once its envelope passes `ResponseSpillThreshold`, on a model with no `[BinaryTransfer]` member.

A write in those cases is not made. An entry that needs `no-store`, such as one that projects a `[Sensitive]` member, still gets it: before the batch sends its first bytes, it marks the whole response `no-store` if any entry still to come could need it.

> [!WARNING]
> `RequestHeaders` is **attacker-controlled**. The client chooses every value in it, so a policy that scopes rows by a request header does not scope anything: an attacker can send a different value. Use it for correlation, tracing, and diagnostics. Take identity and tenancy from the authenticated principal via `context.Services`, as established by the [auth middleware](security.md#what-scry-does-not-do).

When `ScryProcessor` is [hosted directly](server.md#hosting-without-the-http-endpoint) rather than through the HTTP endpoint, both are empty dictionaries unless the caller supplies them. A policy that reads one gets nothing rather than failing.


## Registering a policy

By attribute, on the model. This type carries a row policy and an [attachment policy](#attachment-policies):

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
<sup><a href='/IntegrationTests/AttachmentTests.cs#L484-L505' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnableWithAttribute' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Or in code, which takes precedence over the attribute on the same type:

<!-- snippet: addPolicy -->
<a id='snippet-addPolicy'></a>
```cs
var response = Processor(_ => _.AddPolicy<Employee, ActiveOnlyPolicy>()).Execute(request, context);
```
<sup><a href='/src/Scry.Tests/ExecutionTests.cs#L192-L194' title='Snippet source file'>snippet source</a> | <a href='#snippet-addPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Code registration is the better fit when the policy lives in the server project and the model project should not reference it.

Either form also applies to every opted-in type that derives from the named type. An opt-in applies only to the type it is written on, but a policy [inherits](annotations.md#inheritance), so a subclass cannot drop the policy its base carries. This matters because an opted-in subclass is a source in its own right, and can be queried without naming the base. Where several policies apply, they all narrow, base-most first. Registering a policy in code replaces the attribute on that same type, but leaves the policies that type inherits in place.

### Inheritance runs downwards only

The reverse does not hold, and the difference matters. A policy on a **derived** type is not in the base's chain, so it does not filter the base source. Given a policy on `Vehicle` and none on `Asset`, `Source<Vehicle>` hides the rows the policy filters out, but `Source<Asset>` returns and counts those same rows as assets. Only the members `Asset` itself exposes can be read that way: a derived type's own members stay unreachable until a query narrows to that type. Narrowing does apply the policy, so `Source<Asset>.OfType<Vehicle>` matches `Source<Vehicle>` exactly.

This is deliberate. Each source is its own authorization surface, and a policy filters the source it is attached to. If the rows of a hierarchy must be restricted however they are reached, put the policy on the **base**, so that every source below inherits it. A policy attached only to a subclass restricts that subclass's source and nothing above it.

A filter over the base's members still runs against the rows the subclass's policy hides, so `Source<Asset>` can answer questions about a vehicle that no query of `Source<Vehicle>` could return. For that reason startup refuses a policy on a type where a source above it lacks that policy. It names every such policy at once, each with the topmost source lacking it, since a policy there covers every source between. A type that is not opted in is checked too. Nothing applies a policy on one, because it is not a source, but its rows are still read through the base.

The check is made in `EnsureReady`, against the live model. An entity's bases are the ones EF maps it under, since their sets hold its rows. A POCO's are the POCO sources reading the same registration, so one registered on its own has nothing above it.

To satisfy it, move the policy to the base, written to hide the same rows there, and remove it from the subclass. Startup compares which policies the two carry and not which rows they hide, so it still refuses a subclass that keeps its own policy under a base with a different one. Where the base does hide those rows, or reading them through it is intended, say so for the type that declares the policy:

```cs
options.AllowUnpolicedBaseSourcesOf<Vehicle>();
```

`AllowUnpolicedBaseSources = true` says it for every type, including those added later.


## Ordering guarantee

The policy is applied to the source **first**, immediately after resolution and before any `Where`, `OrderBy`, `Skip`, `Take`, `GroupBy`, `Select`, or terminal from the client, as the [flowchart](#how-they-compose-in-a-query) above shows.

This means a client filter can only ever **narrow** the authorized set. No client expression can widen it, reorder around it, or observe rows outside it. That includes `Count`, `Any` and aggregates, which all run over the policy-filtered sequence.

This test demonstrates it: the request carries no filter on `Active`, yet the inactive row never appears.

<!-- snippet: ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt -->
<a id='snippet-ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt'></a>
```txt
{
  "version": 1,
  "kind": "List",
  "payload": [
    {
      "name": "Aaron"
    },
    {
      "name": "Alice"
    },
    {
      "name": "Carol"
    }
  ],
  "stamp": "{scrubbed stamp}"
}
```
<sup><a href='/src/Scry.Tests/ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt#L1-L16' title='Snippet source file'>snippet source</a> | <a href='#snippet-ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->


## Reached through a navigation

A policy filters a *source*, and a navigation into that source is a second way to reach its rows. So a policy also applies at the traversal, not only where the source is the root:

<!-- snippet: navigationPolicy -->
<a id='snippet-navigationPolicy'></a>
```cs
class EngineeringOnlyPolicy :
    IReturnablePolicy<Department>
{
    public IQueryable<Department> Filter(IQueryable<Department> source, ScryPolicyContext context) =>
        source.Where(_ => _.Name == "Engineering");
}
```
<sup><a href='/src/Scry.Tests/NavigationPolicyTests.cs#L10-L17' title='Snippet source file'>snippet source</a> | <a href='#snippet-navigationPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`Employee.Department` navigates into `Department`, which the policy above filters. A member read through that navigation is read through the policy:

<!-- snippet: navigationPolicyQuery -->
<a id='snippet-navigationPolicyQuery'></a>
```cs
var rows = await client.Source<Employee>("Employee")
    .OrderBy(_ => _.Name)
    .Select(_ => new {_.Name, Department = (string?)_.Department!.Name})
    .ToListAsync();
```
<sup><a href='/src/Scry.Tests/NavigationPolicyTests.cs#L25-L30' title='Snippet source file'>snippet source</a> | <a href='#snippet-navigationPolicyQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An employee in a department the policy hides is still returned, because the query is on `Employee`, and `Employee` has no policy here. But its department reads as **null**.

That null is deliberate, and it is the point: it cannot be told apart from an absent optional navigation. The client learns that there is nothing to read, never that there is something it may not see.

The traversal is rewritten as a correlated subquery over the policy-filtered set, keyed on the navigation's foreign key, so it stays part of the single query that runs:

```sql
SELECT [e].[Name], (
    SELECT TOP(1) [d].[Name]
    FROM [Departments] AS [d]
    WHERE [d].[Name] = N'Engineering' AND [e].[DepartmentId] = [d].[Id])
FROM [Employees] AS [e]
```

This costs one subquery per *member read*, not per navigation. A projection naming three members of a policied navigation emits three subqueries, where a navigation without a policy is a single join. Measure the cost of a policy on a type that many queries navigate into.

### It applies wherever the path appears

This is not limited to projections. Every rooted member path is rebound in one place, so the policy applies to all of them:

| Where the traversal appears | What the policy does |
| --- | --- |
| A projection leaf, or a nested projection | The value reads as null |
| A `Where` predicate | Compares against nothing, so the row does not match |
| An `OrderBy` | Sorts as null |
| A `GroupBy` key | Hidden targets group together, under a null key |
| A join key, or a member of a join's projection | As above, per side |
| An aggregate's selector inside a collection subquery | Contributes nothing |

The predicate row matters most. A predicate runs in SQL, so without the policy at the traversal, `Where(_ => _.Department!.Name == "Sales")` would reveal, row by row, facts about departments that a direct query of `Department` could never return. That would be an oracle for hidden rows, even though nothing is projected. Applying the policy at the traversal closes it.

### Nullability

A value type read through a policied traversal is widened to its nullable form, because the policy can produce a null where the model says there is always a row. A client projecting `_.Department!.Id` therefore receives null rather than an `int` for a hidden department, and should project it as `int?`.

### Collections

By default, a `[QueryableCollection]` of a policied type is read **through the policy** (`CollectionNavigation = DeniedCollectionMode.Hide`), using the same correlated subquery as a reference navigation. `_.Lines.Count()` counts only the rows a direct query of `OrderLine` would return, `Sum` totals only those rows, `SelectMany` flattens to exactly those rows, and a [projected collection](querying.md#projected-collections) returns exactly those rows. `Error` fails the request instead; see [What a denied row produces](#what-a-denied-row-produces).

A host that prefers not to expose such a collection at all can set that per policy:

```cs
options.AddPolicy<OrderLine, BulkLinesOnlyPolicy>(new()
{
    CollectionNavigation = DeniedCollectionMode.Refuse
});
```

The server then refuses to start, with a message naming the collection (`Order.Lines`), the policy, and the fix (`CollectionNavigation = DeniedCollectionMode.Hide`). If any policy in the chain is set to `Refuse`, the member is refused, since the chain is only as readable as its least permissive link.

### The startup probe

Applying a policy at a traversal puts the policy's queryable inside a correlated subquery. A policy that works perfectly well as a root filter can still fail to translate there. So at startup the server translates every navigation into a policied source once, and refuses to start if one fails:

```
The row policy on 'Department' does not translate where 'Employee.Department' navigates into it. A
navigation into a policied source is read through that source's policy, which puts the policy's
queryable in a correlated subquery — so it has to be composable, not merely runnable at the root.
```

The probe resolves and runs each such policy once, outside a request, with no principal and with empty headers. If a policy cannot run under those conditions, turn the probe off:

```cs
options.ProbePoliciedNavigations = false;
```

This gives up only the startup check. The policy still applies at every traversal on every request.


## What a denied row produces

By default a denied row does not appear at all: it is absent from a list, missing from a single-row result, and null through a navigation. This is the only behaviour that discloses nothing, because a caller cannot tell a row it may not see from one that never existed.

Where that silence is worse than the disclosure, a policy can be set to fail the request instead. The choice is made per policy and per position, because a denial means something different depending on where it happens:

| Position | Default | `Error` |
| --- | --- | --- |
| `RootSingle` — `First`, `Single`, `Last` | the result is empty | HTTP 403 |
| `RootList` — lists, pages, streams, counts, aggregates | the row is missing | HTTP 403 |
| `Navigation` — a traversal into the source | the traversal reads null | HTTP 403 |
| `CollectionNavigation` — a `[QueryableCollection]` of it | `Hide`: the element is missing from the collection | HTTP 403 |

On the model:

```cs
[Queryable]
[ReturnableWith<ActiveOnlyPolicy>(RootList = DeniedRowMode.Error)]
public class Employee { ... }
```

Or in code:

<!-- snippet: deniedRowError -->
<a id='snippet-deniedRowError'></a>
```cs
options.AddPolicy<Employee, ActiveOnlyPolicy>(new()
{
    RootList = DeniedRowMode.Error
});
```
<sup><a href='/src/Scry.Tests/AsyncExecutionTests.cs#L213-L218' title='Snippet source file'>snippet source</a> | <a href='#snippet-deniedRowError' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The response is a 403 with one fixed message, `The query was denied by a server policy.`, which names no source, member, row, or policy. Returning an error already discloses that something matched; naming what matched would also disclose the shape of the policy. Clients throw `ScryPermissionException` for it on the query, stream, and batch paths alike. In a batch, the 403 is one entry's result and the other entries are answered normally. The 403 is never cached, and the outcome is recorded as `Denied` rather than as a failure, because a mode that discloses existence is worth being able to count.

### When it fires

For the two root positions, the request fails if an *erroring* policy denies a row that the caller could still see after every *hiding* policy has run. A row already hidden by another policy is therefore never reported. The error reports what this caller lost to this policy, not rows it was never going to see.

The rows checked are the ones the query requests, narrowed by the filters written before the first paging or flattening operator. So if a client filter excludes the denied row, there is nothing to report, but `Take(1)` does not exclude it. The outcome does not depend on where in the result the denied row happens to fall.

A source read alongside the root (a join's inner side, a set operand, or a membership set) is read as a list, so its own `RootList` mode applies there. The inner side and the operand are narrowed by their own filters. A membership set is checked whole, since its filter is applied where the set is built.

For the two navigation positions, the check is made on the relationship rather than on one query: does any row of the owner source, filtered by its own policies, reach a denied row through that navigation? A navigation is read per row, and which rows those are depends on the whole shape of the query, including filters written over the traversal itself. Narrowing by those filters would make the answer depend on the query in a way a caller could use to probe it. Checking too widely can fail a request that would have succeeded. Checking too narrowly would hide a row where the deployment asked for an error.

Each check is a query of its own, run before the query itself, so a denied row is never read into a result, and a stream fails before its first byte. The query itself still applies every policy, so a row written between the two statements is at worst hidden, never returned. A [SQL preview](explorer.md) runs neither, so it denies nothing.

> [!WARNING]
> `Error` is a deliberate existence oracle: a 403 tells a caller that rows it may not see matched its query, which is exactly what hiding is there to withhold. Enable it only where a permission denial is not itself sensitive, and never on a source where the existence of a row is the secret. See [security.md](security.md).


## Instantiation

The policy type is resolved from the request's `IServiceProvider` first, so it can take constructor dependencies:

```cs
builder.Services.AddScoped<CallerDepartmentPolicy>();
```

If it is not registered, Scry falls back to `Activator.CreateInstance`, which requires a public parameterless constructor. If neither works, `MapScry` refuses to start:

```
Row policy 'CallerDepartmentPolicy' on 'Employee' cannot be constructed: it is not registered with the service provider and has no parameterless constructor. Register it — services.AddScoped<CallerDepartmentPolicy>() — or give it one.
```

A host that calls `ScryProcessor` without `EnsureReady` skips that check, and every request that needs the policy fails instead.

When executing through `ScryProcessor.Execute(request, db)` — the overload without a service provider — only the `Activator` path is available.


## Applies to every source kind

Policies work on entities, views, and POCO sources alike, since each is an `IQueryable<T>` by the time the policy sees it. For a POCO source the filter runs in memory; for the others it is translated to SQL.


## Attachment policies

An [`[Attachment]`](attachments.md) is the one thing a row policy cannot cover: its value is fetched by row key through a separate endpoint rather than returned by a query. It has its own check, `IAttachmentPolicy<T>`, which is mandatory: a source that exposes an attachment without one refuses to start. Both apply to a fetch, since the row is looked up through the source's row policies. [The policy](attachments.md#the-policy) covers writing and attaching one, and how it differs from a row policy.


## When the decision is too expensive for SQL

Everything above assumes the policy can be written as a filter the database evaluates per row. Some permission logic cannot be written that way: it calls into domain code, walks a hierarchy, or consults another system. Running it inline would make every query pay for it.

`ICachedRowPolicy<T>` decides one row at a time in C# instead. The server caches the decisions per caller, and adds to the query a membership test over the keys that caller may see. The [sample](sample.md#a-policy-too-expensive-to-run-per-row) shows this end to end:

<!-- snippet: cachedRowPolicy -->
<a id='snippet-cachedRowPolicy'></a>
```cs
/// <summary>
/// Scopes <see cref="Order"/> to the regions the caller is granted. Written as a cached policy rather
/// than an ordinary <c>IReturnablePolicy</c> because the decision is a lookup against another system —
/// far too slow to run per row inside every query, and unchanging often enough to be worth remembering.
/// </summary>
public sealed class RegionAccessPolicy(RegionGrants grants) :
    ICachedRowPolicy<Order>
{
    /// <summary>
    /// Which set of answers this call belongs to. The sample has no sign-in, so there is one caller and
    /// one scope, exactly as <c>CacheScope</c> has one; a real app returns the tenant or the principal
    /// resolved from <c>context.Services</c>. Never from a request header — decisions are remembered
    /// per scope, so a caller choosing its own scope key is a caller choosing its own permissions.
    /// </summary>
    public string ScopeKey(ScryPolicyContext context) => "sample";

    /// <summary>
    /// The expensive part. It runs off the query path — for a row that is new, one whose
    /// <see cref="Order.Revision"/> has moved, and every row the first time a scope is read — and never
    /// again just because a query ran.
    /// </summary>
    public bool Allow(Order row, string scopeKey, ScryPolicyContext context) =>
        grants.Allows(scopeKey, row.Region);
}
```
<sup><a href='/samples/Sample.WebServer/RegionAccessPolicy.cs#L1-L26' title='Snippet source file'>snippet source</a> | <a href='#snippet-cachedRowPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Register it with the column that shows a row has changed:

<!-- snippet: addCachedPolicy -->
<a id='snippet-addCachedPolicy'></a>
```cs
// A row policy too slow to run per row in SQL: it runs in C#, and the server remembers
// what it answered. Revision tells it which rows changed and need deciding again.
_.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L80-L84' title='Snippet source file'>snippet source</a> | <a href='#snippet-addCachedPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Underneath, a cached policy is applied as an ordinary `IReturnablePolicy<T>`, so everything on this page still applies. It applies at the root, at a join's inner side, at a narrowing, at a membership test and at a traversal. It narrows alongside any other policy on the chain, and it takes the same `DeniedRowHandling`.

### Keeping it current

A cache that decided too often would not be a cache; one that decided too rarely would return a row nobody had ruled on. Three things keep it current:

- **A new or changed row is decided on its first read.** Each scope records a watermark, the highest version it has decided up to, and the rows above it are the ones still waiting for a decision. So a row inserted or changed by any writer, including one that never went through this server, is decided the first time it is read, and no query rescans the table. **Index the version column**: every refresh runs one `WHERE version > @watermark` against it.
- **A grant change has to be reported**, since no column can see it. `InvalidateRows<T>(keys)` re-decides those rows in every scope, and `InvalidateScope<T>(scopeKey)` forgets everything decided for one scope. Either takes effect on the next read, while a query already running keeps the answers it started with; that lag is what the cache accepts in exchange for the cost it avoids. Either also runs again every [live query](live-queries.md) that reads the entity.
- **`Prime` decides rows before anyone reads them.** Call it right after writing the rows, so the work does not fall on whoever queries next.

The first of the three needs no call. The sample changes a row's version, and the next query decides that row and no other:

<!-- snippet: cachedPolicyReadThrough -->
<a id='snippet-cachedPolicyReadThrough'></a>
```cs
// A row changed. Nobody tells the cache anything here: the next query sees a revision past the
// watermark this scope was decided up to, and decides that one row on the spot. An insert by
// any writer at all is correct on its first read for the same reason.
app.MapPost(
    "/api/orders/{id:int}/touch",
    async (int id, SampleContext data) =>
    {
        var order = await data.Orders.FindAsync(id);
        if (order is null)
        {
            return Results.NotFound();
        }

        order.Revision = await data.Orders.MaxAsync(_ => _.Revision) + 1;
        await data.SaveChangesAsync();
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L215-L233' title='Snippet source file'>snippet source</a> | <a href='#snippet-cachedPolicyReadThrough' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The watermark waits before it moves. A writer can take a version and commit after another writer's higher version has already been read, and a watermark moved straight past it would never decide the late row. So the watermark passes a version only `options.CachedPolicySettle` (thirty seconds by default) after a refresh first read it. Until then, the rows above the watermark are read again on each refresh, and decided again only where their version changed. Set the window longer than the longest transaction that writes the version column.

Invalidation is the one of the three that a host has to remember, because nothing else can detect the change. This is the sample's endpoint for it:

<!-- snippet: invalidateCachedPolicy -->
<a id='snippet-invalidateCachedPolicy'></a>
```cs
// A grant moved. Nothing about any order changed, so no version column could notice and no
// query would ever decide those rows again — the cache has to be told, and telling it is part
// of the authorization path rather than a cache optimization.
app.MapPost(
    "/api/grants/{region}",
    (string region, bool allowed, RegionGrants grants, ScryPolicyCache cache) =>
    {
        grants.Set("sample", region, allowed);
        cache.InvalidateScope<Order>("sample");
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L201-L213' title='Snippet source file'>snippet source</a> | <a href='#snippet-invalidateCachedPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`InvalidateRows<T>(keys)` is the narrower form, for a grant on particular rows. Each key has to be of the key member's own type (an `int` key is not matched by a `long`), and a call with one that is not throws an `ArgumentException` before anything is forgotten.

> [!WARNING]
> **Invalidating the policy is not enough if [conditional requests](caching.md) are on.** `QueryFreshness` watches the *database*, and the authorization data behind a cached policy usually lives somewhere else. A grant that changes outside the database does not change the freshness token, so a caller holding an `ETag` gets a `304` and keeps showing rows it no longer has access to. The query never runs, so the invalidation never reaches it.
>
> So everything a decision depends on has to be in `CacheScope`, the part of the ETag the host controls. The sample includes a version stamp in it that changes whenever a grant changes:
>
> ```cs
> _.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";
> ```
>
> This is the rule [caching.md](caching.md#when-cachescope-is-required) already states: *anything a response varies by must be in the scope*. A cached policy is where the rule is easiest to miss, because what the response varies by is deliberately kept out of the database.

To prime, call `cache.Prime(scopeKey, rows, context)` alongside the write that produced the rows. `AddScry` registers `ScryPolicyCache` as a singleton, and it is also available as `ScryProcessor.PolicyCache`.

Each primed row is remembered as decided at its version, so the next query decides it again only if it has changed since. That memory is per server. On a server that did not prime the row, the next query decides it as it would any new row.

### The scope key

Decisions are cached per scope and shared by every request with the same scope key, so `ScopeKey` must identify the caller's authority and nothing else: two callers with the same key see the same rows. Resolve it from `context.Services`, never from `context.RequestHeaders`. A caller that chooses its own scope key chooses its own permissions.

### Cost and shape

A cold scope decides every row once. Deciding is serialized per scope, so a burst of requests pays the cost once rather than once per request. That cost grows with the size of the table, and it is paid **per scope key**. With a per-user scope, every caller the store has not seen reads and decides the whole table on their first query, so a thousand new callers pay it a thousand times. After that, every allowed key is sent to the database with each query, bound as a single parameter rather than written into the SQL. That suits an allow-list that is bounded per caller, not one that grows with the table.

Two options bound the two costs. `options.MaxCachedPolicyRows` bounds the work: with it set, a refresh counts the undecided rows before reading them, and a scope over the limit is refused after the count, without reading the rows. `options.MaxCachedPolicyKeys` bounds the result, so an allow-list that has quietly grown without bound fails the query rather than slowing it. Either refusal reaches the caller as the ordinary `500` with its fixed message; the message naming the policy and the count goes to the [audit trail](observability.md#the-audit-hook) and the query's activity. Neither is set by default.

Rows are decided over the raw set, not through the source's other policies. A decision is shared between callers, so if one caller's view narrowed the rows being decided, that view would be built into a decision that other callers then read. The other policies still apply to the query itself, where they belong.

The type needs a single-member primary key, derived the way an [attachment's](attachments.md#how-the-key-is-derived) key is and checked against the real key at startup. A POCO source or a keyless view has no key to file decisions under, so it is refused. The version column does not have to be exposed to clients: mark it `[QueryIgnore]` and it stays on the server.

One policy type serves one entity. Its decisions are filed under the type's name, so registering it against two entities, which the contravariant interface allows, is refused at startup. Otherwise one entity's allowed keys and watermark would stand in for the other's. To use a policy written against a base on two of its entities, write a subclass per entity (`sealed class VehicleAssetPolicy : AssetPolicy`) and register each against its own entity.

By default, decisions are kept in `MemoryCachedPolicyStore`: in this process, for as long as it runs. Each server warms its own cache, and a restart decides every row again. Where that costs too much, implement `ICachedPolicyStore` and set `options.CachedPolicyStore`.

### Writing a store

A custom store has one rule to follow beyond atomicity. Deciding can take long enough for the host to invalidate something in the meantime. So a scope carries a `Generation` that changes on every invalidation, and each round of deciding hands back the generation it read when it started. An update against an older generation comes from a round the host has overtaken:

- If the scope was forgotten since, the decisions describe rows the host said to forget, and the whole update is dropped.
- If rows were invalidated since, the decisions stand but resolve nothing pending, because the keys the host marked pending again are among the ones the round claims to have decided.

`Cleared` tells the two cases apart. It is the generation at which the scope was last forgotten. `InvalidateScope` writes it in the same step that empties the scope, and every later update and invalidation carries it unchanged. A store drops a round whose generation is below `Cleared`, whatever else the host has changed in the scope since. The server also reads `Cleared`, and drops what it remembered of the scope from before the scope was forgotten. It then decides again, so the answer a query gets already reflects any invalidation the host made while the query ran. The shipped store does exactly this, and `MemoryCachedPolicyStoreTests` covers each case.


## What a policy is not

- **Not authentication or authorization.** Establish the caller's identity on the endpoint (`MapScry("/api/query").RequireAuthorization()`). A policy uses that identity; it does not verify it.
- **Not column security.** A policy filters *rows*. To hide a column from everyone, use `[QueryIgnore]`; see [Annotations](annotations.md). To hide its values from some callers, or on some rows, [mask it](masking.md).
- **Not a per-query hook.** It is applied uniformly to every query over that source. A client cannot opt out of it or influence it.
- **Not a query filter.** An EF query filter is the model's, and a host can let a query [read past it](query-filters.md) with `IgnoreQueryFilters()`. A policy is never lifted that way. Soft delete belongs in a query filter where an admin screen may ask to see deleted rows, and in a policy where no client ever may.
