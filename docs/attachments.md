# Attachments

A `byte[]` marked [`[Attachment]`](annotations.md#attachment) is a **claim check**. A query does not return the bytes. Instead, each row comes back with a handle that carries the row's key, and the handle fetches the bytes on demand through a separate endpoint.

```mermaid
sequenceDiagram
    participant Client
    participant Server
    participant Db as Database

    Client->>Server: a query over Contract
    Server->>Db: reads the rows, leaving Document out
    Db-->>Server: rows
    Server-->>Client: the rows, each with its key
    Note over Client: each row gets a handle<br/>holding the source, member and key
    Note over Client: later, and only for the rows that need it
    Client->>Server: POST {pattern}/attachment with the handle's three values
    Note over Server: the attachment policy decides,<br/>before any database read
    alt refused
        Server-->>Client: 404
    else allowed
        Server->>Db: reads Document by key, through the row policy
        Db-->>Server: the bytes, null, or no row
        Server-->>Client: 200 with the bytes, 204 for null, 404 for no row
    end
```

The point is to reduce what a query costs. A document or a full-size image sent with every row adds its cost to every row, whether or not anything looks at it. An attachment defers that cost until the value is actually needed, and pays it only for the rows that need it.

Its sibling, [`[BinaryTransfer]`](annotations.md#binarytransfer), makes the opposite trade: the value is still sent with the row, and only its encoding improves. The [comparison table](annotations.md#attachment) summarizes when to use which.

The [sample app](sample.md#photos-as-attachments) shows one end to end. Its home page draws employee photos from the handles the query returned. One employee has no photo, so the empty response can be seen next to the others.


## The model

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


## The policy

An attachment is the one thing a [row policy](policies.md) cannot cover, because its value is fetched by row key rather than returned by a query. So every attachment needs a check of its own, which decides whether the caller may fetch it:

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

This one refuses one seeded row:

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
<sup><a href='/src/Scry.Tests/TestModel.cs#L1156-L1166' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentPolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

The policy is registered by the `[AttachmentWith<TPolicy>]` attribute on the model above, or in code:

```cs
builder.Services.AddScry<SampleContext>(
    _ => _.AddAttachmentPolicy<Contract, UnsealedContractsPolicy>());
```

Where a type has both, the one registered in code wins. If a source exposes an attachment with neither, the server **refuses to start**. The endpoint is addressed by row key, so without a policy it would hand out the attachment of any row whose key can be guessed. The query endpoint has a default-deny allow-list between the caller and the data, but the attachment endpoint has nothing else to refuse the request.

A policy is inherited down the base chain exactly as a row policy is, so a subclass cannot drop the check its base carries.

`Authorize` is handed a `ScryAttachmentContext`:

| Member | Holds |
| --- | --- |
| `Services` | The request-scoped service provider, for the current user or tenant. |
| `Db` | The active `DbContext`. |
| `Member` | The attachment member being fetched, as the schema names it. |
| `KeyValues` | The key the caller asked for, parsed into the key members' own types and ordered by member name. The row has not been read at this point and may not exist. A decision that needs the row itself reads it through `Db`. |
| `RequestHeaders` | The headers the caller sent. The client chooses them, so they are hint data, never an authorization input. |
| `ResponseHeaders` | The headers of the response being built. A write here reaches the client whatever the status, a `404` included, so a header written only when refusing tells a refusal apart from a missing row. |
| `ContentType` | What this fetch is served as. It starts as the member's declared type, and assigning it overrides that for this fetch alone; see [Content type](#content-type). |

### How it differs from a row policy

| | Row policy | Attachment policy |
| --- | --- | --- |
| Shape | Narrows an `IQueryable<T>` | Returns yes or no |
| How many apply | Every one in the chain, all narrowing | Exactly one: the nearest declaration |
| Optional | Yes | No |

Only one applies, rather than a chain, because the check is a decision, not a filter. Composing several would only raise the question of what a disagreement means.

**Both still apply.** The fetch looks up its row through the policy-filtered source, so an attachment cannot be fetched from a row that a query could not have returned. The attachment check narrows what is already authorized, as a client filter does. A refusal by either returns the same `404` as a row that does not exist; see [Security](#security). [Which mechanism](policies.md#which-mechanism) compares it with the other kinds of policy.

### Fetching through a base source

The policy asked is the one that answers for the source the client names. It is asked before any row is read, so it cannot depend on the type of the row the key finds. Given an `[Attachment]` on `Contract`, a policy on `Contract` and a stricter one on `SignedContract`, a signed contract's document fetched from `SignedContract` is decided by the strict policy. The same document fetched from `Contract`, by the same key, is decided by the policy on `Contract` alone.

So startup refuses a policy on a type where a source above it exposes an attachment and is answered for by another policy. It names every such pair at once. The check is made in `EnsureReady`, against the live model: a type's bases are the ones EF maps it under, since their sets hold its rows. A type that is not opted in is checked too, because nothing asks a policy on one.

To satisfy it, have the base's policy decide for those rows as well, reading the row through `Db` where the key does not say, and remove the policy below it. Startup compares which policies answer and not what they decide. Where the base's policy already decides for those rows, or fetching them through it is intended, say so for the type that declares the policy:

```cs
options.AllowBaseAttachmentPolicyFor<SignedContract>();
```

A row policy has [the same rule](policies.md#inheritance-runs-downwards-only) and an option of its own, since letting a base source return a row is not letting it hand over the row's attachment.


## Querying

The generated member is a `ScryAttachment` rather than a `byte[]`, so a query cannot use the value at all. The sample's home page projects each employee's photo handle with the row:

<!-- snippet: clientAttachmentQuery -->
<a id='snippet-clientAttachmentQuery'></a>
```cs
// No bytes travel with this. Every row comes back holding a handle to its photo and the
// key that handle is redeemed by; the response is the same size whether the photos are
// eight bytes or eight megabytes.
photos = await Query
    .Employee
    .OrderBy(_ => _.Name)
    .Select(_ => new EmployeePhoto(_.Id, _.Name, _.Photo))
    .ToListAsync();
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L122-L131' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentQuery' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

and then opens each handle:

<!-- snippet: clientAttachmentOpen -->
<a id='snippet-clientAttachmentOpen'></a>
```cs
/// <summary>
/// Redeems one handle for its bytes, or null when the row holds no photo — a readable row with an
/// empty column, which the server answers with a 204 rather than by refusing. The caller owns the
/// stream and disposes it; a real photo would stream rather than land in memory whole, which this
/// one does only because it ends up in an <c>img</c> tag. The media type below is the one
/// <c>Employee.Photo</c> declares, and the one the fetch was served as.
/// </summary>
static async Task<string?> FaceAsync(ScryAttachment photo)
{
    await using var bytes = await photo.OpenAsync();
    if (bytes is null)
    {
        return null;
    }

    var buffer = new MemoryStream();
    await bytes.CopyToAsync(buffer);
    return $"data:image/svg+xml;base64,{Convert.ToBase64String(buffer.ToArray())}";
}
```
<sup><a href='/samples/Sample.WebClient/Pages/Index.razor.cs#L166-L186' title='Snippet source file'>snippet source</a> | <a href='#snippet-clientAttachmentOpen' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`OpenAsync` returns a `Stream`, or **null** when the stored value is null. The caller owns the stream and must dispose it. The response stays open until then, so the client streams a large value rather than loading it into memory all at once. The server does not: it reads the whole value from the database before sending it, so each fetch holds one value in the server's memory.

A handle contains only the source name, the member name, and the row's key, so it stays usable after the response it came from. A handle can be kept and opened much later. That grants no extra access, because every fetch is authorized again.

The TypeScript client opens a handle with `open()`; see [Binary members and attachments](typescript.md#binary-members-and-attachments).


## Projections must carry the key

An attachment is fetched **by its row's key**, so a projection that includes the handle must also include the key:

```cs
// Fine: Id is the key Contract is fetched by.
.Select(_ => new {_.Id, _.Document})

// Refused: nothing left to fetch by.
.Select(_ => new {_.Name, _.Document})
```

The same rule applies one navigation down, where the key is the navigation's own:

```cs
.Select(_ => new {_.Name, Parent = new {_.Parent!.Id, _.Parent!.Document}})
```

Breaking this rule is a **build error** (`SCRY113`), not a runtime one. The translator also rejects the query, in case it was composed in a way the analyzer could not read. Two related rules go with it:

- `SCRY114` — an attachment is not a value, so it cannot be filtered, ordered, grouped, or computed on.
- `SCRY115` — an attachment cannot be carried through `Distinct`, `SelectMany`, a join, a set operation, or a `GroupBy`. Each of these changes what a row is, so a key projected next to a handle no longer identifies one row of one source.

A query with no `Select` is always allowed, because the key members are part of the model.


## How the key is derived

The client is generated from the model assembly's **metadata**, which is read but never executed, so the generator cannot see `OnModelCreating`. Both sides therefore derive the key from what is declared on the type:

1. Every member marked `[Key]`.
2. Otherwise a member named `Id`.
3. Otherwise one named `{TypeName}Id`.

The key members are ordered by name, and the key values are sent in that order. Metadata does not expose a composite key's declared order, so that order cannot be the canonical one.

At startup the server compares the key it derived with the **real** EF primary key. If they differ, it refuses to start and names `[Key]` as the fix. That check makes the convention safe: a key configured through the fluent API cannot silently leave the client fetching by one key while the server uses another.


## Content type

A fetch is served with the content type the member declares, or `application/octet-stream` if it declares none:

```cs
[Attachment(ContentType = "image/png")]
public byte[]? Photo { get; set; }
```

This matters for one reason: a saved file's name comes from it. The [explorer](explorer.md) and the [debug sidecar](sidecar.md) both offer a download next to a fetched attachment, and both take the file extension from the content type, so the file is `.png` rather than `.bin`. The extension never comes from the bytes. A fixed map turns the declared type into an extension, and a type missing from that map gets `.bin`, because a wrong extension is worse than a generic one.

For a column that holds files of different types, the attachment policy sets the type per row instead. The policy sees the key in `KeyValues` before the row is read, so it can choose a type by key. This test policy sets one type for every row:

<!-- snippet: attachmentContentTypePolicy -->
<a id='snippet-attachmentContentTypePolicy'></a>
```cs
public sealed class RelabellingPolicy :
    IAttachmentPolicy<Contract>
{
    public bool Authorize(ScryAttachmentContext context)
    {
        context.ContentType = "image/png";
        return true;
    }
}
```
<sup><a href='/src/Scry.Tests/AttachmentFetchTests.cs#L153-L163' title='Snippet source file'>snippet source</a> | <a href='#snippet-attachmentContentTypePolicy' title='Start of snippet'>anchor</a></sup>
<!-- endSnippet -->

`ScryAttachmentContext.ContentType` starts as the member's declared type, and assigning to it overrides that type for this fetch only. Either way, the final type is returned on `ScryAttachmentResult.ContentType`, so a host's own transport serves the same type as the HTTP endpoint.

Three things about this are deliberate:

- **The declaration is the server's, never the caller's.** It is declared on the model, so no request can influence how a response is labelled.
- **`200`s are sent with `X-Content-Type-Options: nosniff`.** A declared type describes a *column*, but the bytes stored in it are whatever was written there. With this header, a mislabelled response is only a mislabelled file, rather than a browser guessing for itself what the content is.
- **A `200` is a download, never a document.** It carries `Content-Disposition: attachment` (with a file name taken from the member and the declared type) and `Content-Security-Policy: sandbox`, and the endpoint accepts only `application/json` bodies. The endpoint accepts no `GET`, but an HTML form can also make a browser navigate with `POST`, and a `text/plain` form field can be shaped as JSON. So refusing `GET` does not stop a type that a browser runs script in as a top-level document (`image/svg+xml`, `text/html`) from running on the API's origin with the credentials the browser sent. The three headers stop that. None of them affects a client that fetches the bytes programmatically, which is how every Scry client fetches them.

Any media type can be declared, including types a browser would run script in as a top-level document, such as `text/html` and `image/svg+xml`. The download headers above make them safe to serve, so no type is rejected because of what it is. A declared value that is not a `type/subtype` fails at startup instead of being served. A type that a policy sets through `ScryAttachmentContext.ContentType` is checked against the same rule when it is set, because it exists only once the policy runs. If it is not a media type, the fetch fails with an error that names the policy: the caller gets the fixed `500`, the audit trail gets the real message, and the value never becomes a response header.


## Security

Three checks stand between a caller and an attachment's bytes, and all of them apply:

1. **The attachment policy.** `IAttachmentPolicy<T>.Authorize` runs *before the database is touched*. It receives the member name, the parsed key values, the request services, and the headers. It is mandatory, as described above. Because it runs first, a refusal costs no database read, so it returns sooner than a missing row does. For a caller timing the responses, that is the only difference between the two `404`s below. A policy that decides on the key alone accepts that difference. A policy that must not reveal it reads the row itself through `Db` before deciding, so that both responses cost a lookup.
2. **The source's [row policy](policies.md).** The fetch finds its row through the same policy-filtered source that a query uses, so an attachment cannot be fetched from a row that a query could not have returned.
3. **Whatever guards the endpoint.** The attachment endpoint is mapped inside `MapScry`, so `.RequireAuthorization()` on the result of `MapScry` applies to it along with every other route `MapScry` maps. A deployment cannot guard the queries and leave the attachments open.

`ScryAttachmentContext.RequestHeaders` comes from the client and is therefore untrusted. Treat it as hint data, as for a row policy. Identity comes from the authenticated principal, resolved through `Services`.

**Refused, missing, and hidden get the same response.** A denial, a row that does not exist, and a row a policy filters out all return `404` with no body. Distinguishing them would turn the endpoint into an oracle for which rows exist, which is exactly what a caller with a guessed key wants to learn.

A null value gets a *different* response: `204`, meaning the row was readable and the column is empty.


## The wire

| Status | Meaning |
| --- | --- |
| `200` | The bytes, served as the content type the member declares, or `application/octet-stream` if it declares none. |
| `204` | The row was readable; the value is null. |
| `404` | Refused, absent, or hidden — deliberately indistinguishable. |
| `400` | A malformed request, an unknown source or member, the wrong number of key values, or one that does not parse. |
| `415` | The body was not sent as `application/json`. |
| `500` | `Attachment fetch failed.`, and nothing more. |

[Attachment retrieval](wire-format.md#attachment-retrieval) describes the request shape and the endpoint. Attachments add no operator, node or version to the query wire. A query cannot address an attachment member at any of the endpoints, and a hand-built request that names one is rejected with `400`.


## In the explorer

When the [query explorer](explorer.md#working-with-a-query) can identify a result's rows, it adds a column for each attachment. The column has a *fetch* link that sends the row's key, receives the bytes and saves them as a file. The explorer never materializes a row into a generated model, so it has no handle to open. Instead it builds the request from the key column, and refuses the same operators that a client's own plan refuses. Every fetch goes through the security checks above unchanged.


## Observability

An attachment fetch is audited like a query. Its [`ScryAuditEntry`](observability.md#the-audit-hook) has `Attachment` set instead of `Request`. A refused, absent or hidden row is still a successful outcome, with `Rows` of 0; a readable row has `Rows` of 1, whether its value was returned (`200`) or null (`204`). Nothing records which of the three refusals a withheld fetch was. The activity is named `scry.attachment {source}`, and both histograms tag it `scry.result_kind: attachment`.

A client trying key after key is the signal worth alerting on, and it never shows as a failure, since every fetch it makes is a `success`. Each withheld fetch has `Rows` of 0 on its audit entry and `scry.rows` of 0 on its activity. The metrics' buckets cannot separate them: the first bucket of `scry.server.query.rows` runs up to 1, so it holds withheld and served fetches alike. The histogram's count minus its sum, under `scry.result_kind: attachment`, is the number withheld. Over HTTP, ASP.NET Core's own `http.server.request.duration` metric also counts the `404`s on the attachment route.

When the [disclosure audit](disclosure-audit.md) is on, it records each fetch that found its row: the row, the member, the content type, and the value by its length and digest, or as null for a `204`. A withheld fetch sent nothing, so it is not recorded. The bytes themselves are kept only where the host sets `StoreBinaryContent`.


## What attachments do not do

**Range requests.** A fetch returns the whole value. There is no `Range` support, so an attachment cannot serve as a seekable video endpoint.

**Caching.** There is no `ETag`, no `Cache-Control`, and no support for conditional requests. Every open is a fetch, and every fetch is authorized. That is the conservative default, because the policy never sees a request served from a cache. Ordinary ASP.NET Core middleware can add caching where a deployment wants it.

**Uploads.** Attachments are read-only, like every query. A write is a [command](commands.md). A command's payload holds scalars, enums, `byte[]` values and lists of them, up to `MaxCommandBytes` (64 KB by default), and never a stream. So a large upload needs an ordinary endpoint, or a command that carries the location where the bytes were stored.

**Open a back door past the allow-list.** An attachment member is hidden from queries and can be reached only through its own endpoint. It is not a back door into an unexposed column: the member is allow-listed like any other, and `[QueryIgnore]` still hides it completely.

**Get checked at startup on a type EF does not map.** `[Queryable]` is allowed on a type with no `DbSet`, and the startup key check skips a type that is not in the EF model. So an attachment on such a type is caught only when a fetch reaches EF and fails, with a `500`.
