# Row policies

A row policy narrows a source to the rows the caller is allowed to see, **before** any client operator is applied. It is the mechanism for tenant scoping, soft delete, and row-level security.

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L1150-L1158' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnablePolicy' title='Start of snippet'>anchor</a></sup>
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
<sup><a href='/IntegrationTests/HttpRoundTripTests.cs#L1245-L1255' title='Snippet source file'>snippet source</a> | <a href='#snippet-echoHeaderPolicy' title='Start of snippet'>anchor</a></sup>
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

    // The other half of the pair: an attachment declaring nothing, served as bytes and nothing said
    // about them.
    [Attachment]
    public byte[]? Resume { get; set; }

    public bool Visible { get; set; }

    public int? ManagerId { get; set; }
    public Person? Manager { get; set; }
}
```
<sup><a href='/IntegrationTests/AttachmentTests.cs#L458-L480' title='Snippet source file'>snippet source</a> | <a href='#snippet-returnableWithAttribute' title='Start of snippet'>anchor</a></sup>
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

Either form also applies to every opted-in type that derives from the named type. A policy is the only annotation that [inherits](annotations.md#inheritance), so a subclass cannot drop the policy its base carries. This matters because an opted-in subclass is a source in its own right, and can be queried without naming the base. Where several policies apply, they all narrow, base-most first. Registering a policy in code replaces the attribute on that same type, but leaves the policies that type inherits in place.

### Inheritance runs downwards only

The reverse does not hold, and the difference matters. A policy on a **derived** type is not in the base's chain, so it does not filter the base source. Given a policy on `Vehicle` and none on `Asset`, `Source<Vehicle>` hides the rows the policy filters out, but `Source<Asset>` returns and counts those same rows as assets. Only the members `Asset` itself exposes can be read that way: a derived type's own members stay unreachable until a query narrows to that type. Narrowing does apply the policy, so `Source<Asset>.OfType<Vehicle>` matches `Source<Vehicle>` exactly.

This is deliberate. Each source is its own authorization surface, and a policy filters the source it is attached to. If the rows of a hierarchy must be restricted however they are reached, put the policy on the **base**, so that every source below inherits it. A policy attached only to a subclass restricts that subclass's source and nothing above it.


## Ordering guarantee

The policy is applied to the source **first**, immediately after resolution and before any `Where`, `OrderBy`, `Skip`, `Take`, `GroupBy`, `Select`, or terminal from the client.

```
source → policy → client pipeline → projection → execute
```

This means a client filter can only ever **narrow** the authorized set. No client expression can widen it, reorder around it, or observe rows outside it. That includes `Count`, `Any` and aggregates, which all run over the policy-filtered sequence.

This test demonstrates it: the request carries no filter on `Active`, yet the inactive row never appears.

<!-- snippet: ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt -->
<a id='snippet-ExecutionTests.PolicyScopesRowsBeforeClientFilter.verified.txt'></a>
```txt
{
  "version": 2,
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
<sup><a href='/src/Scry.Tests/AsyncExecutionTests.cs#L176-L181' title='Snippet source file'>snippet source</a> | <a href='#snippet-deniedRowError' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The response is a 403 with one fixed message, `The query was denied by a server policy.`, which names no source, member, row, or policy. Returning an error already discloses that something matched; naming what matched would also disclose the shape of the policy. Clients throw `ScryPermissionException` for it on the query, stream, and batch paths alike. In a batch, the 403 is one entry's result and the other entries are answered normally. The 403 is never cached, and the outcome is recorded as `Denied` rather than as a failure, because a mode that discloses existence is worth being able to count.

### When it fires

For the two root positions, the request fails if an *erroring* policy denies a row that the caller could still see after every *hiding* policy has run. A row already hidden by another policy is therefore never reported. The error reports what this caller lost to this policy, not rows it was never going to see.

The rows checked are the ones the query requests, narrowed by the filters written before the first paging or flattening operator. So if a client filter excludes the denied row, there is nothing to report, but `Take(1)` does not exclude it. The outcome does not depend on where in the result the denied row happens to fall.

A source read alongside the root (a join's inner side, a set operand, or a membership set) is read as a list, so its own `RootList` mode applies there. The inner side and the operand are narrowed by their own filters. A membership set is checked whole, since its filter is applied where the set is built.

For the two navigation positions, the check is made on the relationship rather than on one query: does any row of the owner source, filtered by its own policies, reach a denied row through that navigation? A navigation is read per row, and which rows those are depends on the whole shape of the query, including filters written over the traversal itself. Narrowing by those filters would make the answer depend on the query in a way a caller could use to probe it. Checking too widely can fail a request that would have succeeded. Checking too narrowly would hide a row where the deployment asked for an error.

All of these checks run before anything executes, so a denied row never reaches a result, and a stream fails before its first byte. A [SQL preview](explorer.md) runs no query, so it denies nothing.

> [!WARNING]
> `Error` is a deliberate existence oracle: a 403 tells a caller that rows it may not see matched its query, which is exactly what hiding is there to withhold. Enable it only where a permission denial is not itself sensitive, and never on a source where the existence of a row is the secret. See [security.md](security.md).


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


## Instantiation

The policy type is resolved from the request's `IServiceProvider` first, so it can take constructor dependencies:

```cs
builder.Services.AddScoped<CallerDepartmentPolicy>();
```

If it is not registered, Scry falls back to `Activator.CreateInstance`, which requires a public parameterless constructor. If neither works the request fails:

```
Could not create policy 'CallerDepartmentPolicy'.
```

When executing through `ScryProcessor.Execute(request, db)` — the overload without a service provider — only the `Activator` path is available.


## Applies to every source kind

Policies work on entities, views, and POCO sources alike, since each is an `IQueryable<T>` by the time the policy sees it. For a POCO source the filter runs in memory; for the others it is translated to SQL.


## Attachment policies

An [`[Attachment]`](attachments.md) is the one thing a row policy cannot cover: its value is fetched by row key through a separate endpoint rather than returned by a query. It has its own check, and unlike a row policy, that check is **mandatory**: if a source exposes an attachment without one, the server refuses to start.

<!-- snippet: attachmentPolicyInterface -->
<a id='snippet-attachmentPolicyInterface'></a>
```cs
public interface IAttachmentPolicy<T>
{
    bool Authorize(ScryAttachmentContext context);
}
```
<sup><a href='/src/Scry.Server/IAttachmentPolicy.cs#L15-L20' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentPolicyInterface' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: attachmentContext -->
<a id='snippet-attachmentContext'></a>
```cs
public sealed class ScryAttachmentContext(
    IServiceProvider services,
    DbContext db,
    string member,
    IReadOnlyList<object> keyValues,
    IHeaderDictionary requestHeaders,
    IHeaderDictionary responseHeaders)
{
    /// <summary>Context for a processor hosted outside the HTTP endpoint, which has no headers.</summary>
    public ScryAttachmentContext(IServiceProvider services, DbContext db, string member, IReadOnlyList<object> keyValues) :
        this(services, db, member, keyValues, new HeaderDictionary(), new HeaderDictionary())
    {
    }

    /// <summary>The request-scoped service provider (e.g. for the current user/tenant).</summary>
    public IServiceProvider Services { get; } = services;

    /// <summary>The active <see cref="DbContext"/>.</summary>
    public DbContext Db { get; } = db;

    /// <summary>The attachment member being fetched, as the schema names it.</summary>
    public string Member { get; } = member;

    /// <summary>
    /// The primary key of the row the value hangs off, parsed into the key members' own CLR types and
    /// ordered by member name — the order the schema derives, not the order EF declares.
    /// </summary>
    /// <remarks>
    /// The row has not been read at this point, and may not exist: these are the key a caller asked
    /// for, not one taken from a row. Authorizing on them alone is the fast path; a decision needing
    /// the row itself can read it through <see cref="Db"/>.
    /// </remarks>
    public IReadOnlyList<object> KeyValues { get; } = keyValues;

    /// <summary>
    /// The headers the caller sent. Client-supplied and therefore untrusted — hint data, never an
    /// authorization input.
    /// </summary>
    public IHeaderDictionary RequestHeaders { get; } = requestHeaders;

    /// <summary>The headers of the response being built. Writes here reach the client.</summary>
    public IHeaderDictionary ResponseHeaders { get; } = responseHeaders;

    /// <summary>
    /// What this row's bytes will be served as. Starts as what <c>[Attachment(ContentType = ...)]</c>
    /// declared — null where it declared nothing, which is served as
    /// <see cref="AttachmentMedia.Default"/> — and assigning here overrides it for this fetch alone.
    /// </summary>
    /// <remarks>
    /// The hook for a column holding more than one kind of thing, where the type belongs to the row
    /// rather than to the member: read it off a sibling column through <see cref="Db"/>, keyed by
    /// <see cref="KeyValues"/>. Ignored when the fetch does not reach a 200 — a refused, missing, or
    /// null value carries no body to label.
    /// </remarks>
    public string? ContentType { get; set; }
}
```
<sup><a href='/src/Scry.Server/ScryAttachmentContext.cs#L7-L64' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentContext' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

<!-- snippet: attachmentPolicy -->
<a id='snippet-attachmentPolicy'></a>
```cs
public sealed class UnsealedContractsPolicy :
    IAttachmentPolicy<Contract>
{
    /// <summary>The seeded row this refuses, so a denial is exercised without needing a header.</summary>
    public const int SealedId = 3;

    public bool Authorize(ScryAttachmentContext context) =>
        context.KeyValues is not [SealedId];
}
```
<sup><a href='/src/Scry.Tests/TestModel.cs#L1138-L1148' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

An attachment policy is attached with `[AttachmentWith<TPolicy>]` or `ScryOptions.AddAttachmentPolicy<TEntity, TPolicy>()`. It is inherited down the base chain exactly as a row policy is, so a subclass cannot drop the check its base carries.

It differs from a row policy in three ways:

| | Row policy | Attachment policy |
| --- | --- | --- |
| Shape | Narrows an `IQueryable<T>` | Returns yes or no |
| How many apply | Every one in the chain, all narrowing | Exactly one: the nearest declaration |
| Optional | Yes | No |

Only one applies, rather than a chain, because the check is a decision, not a filter. Composing several would only raise the question of what a disagreement means.

**Both still apply.** The fetch looks up its row through the policy-filtered source, so an attachment cannot be fetched from a row that a query could not have returned. The attachment check narrows what is already authorized, as a client filter does. A refusal by either returns the same `404` as a row that does not exist; see [Security](attachments.md#security).

The check runs **before the database is touched**, so an unauthorized caller learns nothing, not even how long a lookup took. `KeyValues` holds the requested key, parsed into the key members' own types. It is a key, not a row, because the row has not been read and may not exist. A decision that needs the row itself can read it through `Db`.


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
// A row policy whose decision is too slow to run per row in SQL, so it runs in C# and
// the server remembers what it answered. Revision is what tells it a row has changed
// and needs deciding again — see /docs/policies.md and the /permissions page.
_.AddCachedPolicy<Order, long, RegionAccessPolicy>(_ => _.Revision);
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L73-L78' title='Snippet source file'>snippet source</a> | <a href='#snippet-addCachedPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

Underneath, the adapter is an ordinary `IReturnablePolicy<T>`, so everything on this page still applies. It applies at the root, at a join's inner side, at a narrowing, at a membership test and at a traversal. It narrows alongside any other policy on the chain, and it takes the same `DeniedRowHandling`.

### Keeping it current

A cache that decided too often would not be a cache; one that decided too rarely would return a row nobody had ruled on. Three things keep it current:

- **A new or changed row is decided on its first read.** Each scope records its watermark, the highest version it has decided so far, and the rows above the watermark are the ones still waiting for a decision. So an insert by any writer, including one that never went through this server, is correct the first time it is read, and no query has to rescan the table to make sure. **Index the version column**: every refresh runs one `WHERE version > @watermark` against it. A writer can take a version and commit after another writer's higher version has already been read. So the watermark does not move past a version until `options.CachedPolicySettle` (thirty seconds by default) after that version was first read. Until then, the rows above it are read again on each refresh, but decided again only if their version changed. A row committed late within that window is still decided on its first read. Set the window longer than the longest transaction that writes the version column.
- **No column can see a grant change**, so the host has to report it. `InvalidateRows` re-decides those rows for every caller; `InvalidateScope` forgets everything decided for one caller. Both take effect on the next read. That lag is what the cache accepts in exchange for the cost it avoids.
- **`Prime` decides rows before anyone reads them.** Call it right after writing the rows, so the work does not fall on whoever queries next.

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
<sup><a href='/samples/Sample.WebServer/Program.cs#L171-L183' title='Snippet source file'>snippet source</a> | <a href='#snippet-invalidateCachedPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

To prime, call `cache.Prime(scopeKey, rows, context)` alongside the write that produced the rows. `AddScry` registers `ScryPolicyCache` as a singleton, and it is also available as `ScryProcessor.PolicyCache`.

> [!WARNING]
> **Invalidating the policy is not enough if [conditional requests](caching.md) are on.** `QueryFreshness` watches the *database*, and the authorization data behind a cached policy usually lives somewhere else. A grant that changes outside the database does not change the freshness token, so a caller holding an `ETag` gets a `304` and keeps showing rows it no longer has access to. The query never runs, so the invalidation never reaches it.
>
> So everything a decision depends on has to be in `CacheScope`, the part of the ETag the host controls. The sample includes a version stamp in it that changes whenever a grant changes:
>
> ```cs
> _.CacheScope = _ => $"sample-{_.RequestServices.GetRequiredService<RegionGrants>().Version}";
> ```
>
> This is the rule caching.md already states: *anything a response varies by must be in the scope*. A cached policy is where the rule is easiest to miss, because what the response varies by is deliberately kept out of the database.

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

        // Named explicitly: Scry's async terminals and EF's are both in scope here, and they are
        // not the same method — this one has to run against the database.
        order.Revision = await EntityFrameworkQueryableExtensions.MaxAsync(data.Orders, _ => _.Revision) + 1;
        await data.SaveChangesAsync();
        return Results.NoContent();
    });
```
<sup><a href='/samples/Sample.WebServer/Program.cs#L185-L205' title='Snippet source file'>snippet source</a> | <a href='#snippet-cachedPolicyReadThrough' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`InvalidateRows<T>(keys)` is the narrower form of invalidation: it re-decides those rows in every scope, rather than emptying one scope entirely.

### The scope key

Decisions are cached per scope and shared by every request with the same scope key, so `ScopeKey` must identify the caller's authority and nothing else: two callers with the same key see the same rows. Resolve it from `context.Services`, never from `context.RequestHeaders`. A caller that chooses its own scope key chooses its own permissions.

### Cost and shape

A cold scope decides every row once. Deciding is serialized per scope, so a burst of requests pays the cost once rather than once per request. That cost grows with the size of the table, and it is paid **per scope key**. With a per-user scope, every caller the store has not seen reads and decides the whole table on their first query, so a thousand new callers pay it a thousand times. After that, every allowed key is sent to the database with each query, bound as a single parameter rather than written into the SQL. That suits an allow-list that is bounded per caller, not one that grows with the table.

Two options bound the two costs. `options.MaxCachedPolicyRows` bounds the work: with it set, a refresh counts the undecided rows before reading them, and a scope over the limit is refused after the count, without reading the rows. `options.MaxCachedPolicyKeys` bounds the result, so an allow-list that has quietly grown without bound produces an error message rather than a slow query. Neither is set by default.

Rows are decided over the raw set, not through the source's other policies. A decision is shared between callers, so if one caller's view narrowed the rows being decided, that view would be built into a decision that other callers then read. The other policies still apply to the query itself, where they belong.

By default, decisions are kept in `MemoryCachedPolicyStore`: in this process, for as long as it runs. Each server warms its own cache, and a restart decides every row again. Where that costs too much, implement `ICachedPolicyStore` and set `options.CachedPolicyStore`.

A custom store has one rule to follow beyond atomicity. Deciding can take long enough for the host to invalidate something in the meantime. So a scope carries a `Generation` that changes on every invalidation, and each round of deciding hands back the generation it read when it started. An update against an older generation comes from a round the host has overtaken:

- If the scope was forgotten since, the decisions describe rows the host said to forget, and the whole update is dropped.
- If rows were invalidated since, the decisions stand but resolve nothing pending, because the keys the host marked pending again are among the ones the round claims to have decided.

`Cleared` tells the two cases apart. It is the generation at which the scope was last forgotten. `InvalidateScope` writes it in the same step that empties the scope, and every later update and invalidation carries it unchanged. A store drops a round whose generation is below `Cleared`, whatever else the host has changed in the scope since. The adapter also reads `Cleared`, and drops what it cached of the scope from before the scope was forgotten. It then decides again, so the answer a query gets already reflects any invalidation the host made while the query ran. The shipped store does exactly this, and `MemoryCachedPolicyStoreTests` covers each case.

The type needs a single-member primary key, derived the way an [attachment's](attachments.md) key is and checked against the real key at startup. A POCO source or a keyless view has no key to file decisions under, so it is refused. The version column does not have to be exposed to clients: mark it `[QueryIgnore]` and it stays on the server.

One policy type serves one entity. Its decisions are filed under the type's name, so registering it against two entities, which the contravariant interface allows, is refused at startup. Otherwise one entity's allowed keys and watermark would stand in for the other's. To use a policy written against a base on two of its entities, write a subclass per entity (`sealed class VehicleAssetPolicy : AssetPolicy`) and register each against its own entity.


## What a policy is not

- **Not authentication or authorization.** Establish the caller's identity on the endpoint (`MapScry("/api/query").RequireAuthorization()`). A policy uses that identity; it does not verify it.
- **Not column security.** A policy filters *rows*. To hide a column from everyone, use `[QueryIgnore]`; see [Annotations](annotations.md). To hide its values from some callers, or on some rows, [mask it](masking.md).
- **Not a per-query hook.** It is applied uniformly to every query over that source. A client cannot opt out of it or influence it.
- **Not a query filter.** An EF query filter is the model's, and a host can let a query [read past it](query-filters.md) with `IgnoreQueryFilters()`. A policy is never lifted that way. Soft delete belongs in a query filter where an admin screen may ask to see deleted rows, and in a policy where no client ever may.
