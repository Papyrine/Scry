# Scry.Annotations

Allow-list attributes for [Scry](https://github.com/WebScry/Scry). Apply them to a server-side EF Core model to control which types and properties are exposed to client-side queries, and to declare the commands and capabilities a client can use.

Opting in:

- `[Queryable]`: opts a table-backed EF Core entity into querying.
- `[QueryableView]`: opts a keyless EF Core entity (a database view) into querying.
- `[QueryablePoco]`: opts a non-persisted POCO into querying; the server supplies its rows.
- `[QueryableComplex]`: opts an EF Core complex type, such as a JSON-mapped value object, in as a member type, not a source of its own.
- `[QueryableCollection]`: opts a collection in for aggregation, flattening, and projection as a list one level deep.

Members:

- `[QueryIgnore]`: excludes a member from an opted-in type.
- `[Sensitive]`: keeps a member queryable, but keeps its values out of URLs and caches.
- `[Masked]`, `[Masked<TPolicy>]`: shows a member's values only to the callers, and on the rows, that a mask policy allows.
- `[BinaryTransfer]`: sends a `byte[]` as a raw multipart part instead of base64.
- `[Attachment]`: makes a `byte[]` a claim check, never returned by a query and fetched on demand by row key.
- `[PreviousNames("...")]`: keeps accepting the names a source, member, enum value, command or capability was previously exposed under.

Policies:

- `[ReturnableWith<TPolicy>]`: attaches a server-side row policy.
- `[AttachmentWith<TPolicy>]`: attaches the check that authorizes a type's attachments.

Commands and capabilities:

- `[Command]`: declares a command, a write a client sends, bound into this class on the server.
- `[CommandIgnore]`: keeps a command property out of the payload, so the server fills it.
- `[Capability]`: declares something a caller may or may not do that is not a command.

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

Nothing is exposed without an opt-in attribute, and the server re-validates every incoming query against the same attributes at runtime.

Docs: [Annotations](https://github.com/WebScry/Scry/blob/main/docs/annotations.md)
