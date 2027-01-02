# Files carried by a command

**Status, 2 January 2027.** Stage 1, a file on a command handled in the request that sent it, is built, and this page is corrected where building it showed it wrong. What is true of it for whoever uses it is in [Files](../docs/commands.md#files). The parts that send a file over a bus are planned here and not built.

Claims about Scry were checked against the code on this branch. Claims about `NServiceBus.Community.Attachments` were checked against its source at 19.9.0, and those about `NServiceBus.ClaimCheck` against its source at 2.0. What is only known from documentation says so.


## The problem

Files come down through [`[Attachment]` and `[BinaryTransfer]`](../docs/attachments.md). Going up, a command may carry a `byte[]` property, which is sent as base64 inside the command's JSON:

- **The body has one limit, for every command.** `ScryOptions.MaxCommandBytes` is 64 KiB by default. Raising it for one command that carries a document raises it for all of them.
- **It is held in memory**, as the body, as the parsed JSON and as the array.
- **It is kept.** The command mailbox stores the request's JSON (`CommandDetail.Request`), the audit trail is given it (`CommandRecord.Request`), and a label on another device is made from it. So the bytes are in all three.

So the docs send a larger file to an ordinary endpoint. That endpoint then repeats what a command already has: the policy, the target check, the validation, the outcome, the read-only switch and the limits.


## The design in short

| Topic | Decision |
| --- | --- |
| Declaring one | A property of type `ScryFile`, with `[CommandFile(maxBytes, contentTypes)]` on it. The size has no default. |
| Reading one | `await command.Photo.OpenAsync(cancel)`, a forward-only stream, once. |
| The body | `multipart/mixed`: the command's JSON, then each file's bytes as they are. |
| What is decided first | Everything a command can be refused for. The file is read by the handler, or not at all. |
| Arriving whole | A file's stream ends only where the file did. What the handler leaves unread is read and checked before anything is kept. |
| What is kept | The file's name, content type and length. Never its bytes. |
| Over a bus | An optional interface for dispatchers, which has to have stored the files before it returns. Until one exists, a bus claiming a command with a file stops the server from starting. |
| NServiceBus | `NServiceBus.Community.Attachments` for files. The claim check for a `byte[]` that only the queue is too small for. |
| A command with no file | The same bytes as today, and the same schema stamp. |
| `WireFormat.Version` | Unchanged. |


## 1. Declaring and reading a file

```cs
[Command(typeof(Employee))]
public class SetPhoto
{
    public int Id { get; set; }

    [CommandFile(5_000_000, "image/png", "image/jpeg")]
    public ScryFile Photo { get; set; } = null!;
}
```

`ScryFile` is a new type in `Scry.Annotations`, since the model declares it:

| Member | |
| --- | --- |
| `Name` | What the caller says the file is called. |
| `ContentType` | What the caller says it holds. One of the types declared, where the property names any. |
| `Length` | How long the caller says it is, or null. |
| `OpenAsync(cancel)` | Its bytes, as a stream. |

**Why a type and not an attribute on `Stream` or `byte[]`.** A file arrives with a name and a type, and a stream has neither. A `byte[]` is whole in memory by definition. A type of its own also keeps `byte[]` meaning what it means today, which matters because a model already has them.

**Why the size is required.** The limit is the one number that makes a file safe to accept, it differs for every property, and it belongs beside the property it is about. A default would be either too small to be of use or large enough to be a surprise. A `ScryFile` in a payload without the attribute, or the attribute on a payload property of another type, stops the server from starting, and the generator reports it in the build (`SCRY022`).

**Why the content types are optional.** They are a claim by the caller, so they catch a mistake and not an attack. An entry is `type/subtype`, or `type/*`. With none, any type is taken.

**Optional files.** `ScryFile?` may be left out, as any nullable payload property may. A `ScryFile` that is not nullable is required.

**Lists of files** are refused at startup for now. They need a name for each part and a limit on how many, and nothing in the first use asks for them. They are in [the stages](#10-stages).


### How it differs from `byte[]`

| | `byte[]` | `ScryFile` |
| --- | --- | --- |
| On the wire | Base64, in the command's JSON | Raw, after the JSON |
| Its limit | `MaxCommandBytes`, shared with the rest of the command | Its own |
| In memory | Whole, more than once | A buffer at a time |
| In the mailbox and the audit | The bytes | Its name, type and length |
| Over SignalR, MCP and a bus | Yes | No, for now |
| A validator or a rule can look inside | Yes | No |

Nothing about `byte[]` changes. It stays right for something small: an icon, a signature, a hash.


### Reading it

The stream reads the request's own body as it arrives. So it goes forward only, and it is read once:

- **Opening a file twice throws.** There is nothing to go back to. A handler that has to read twice copies to somewhere of its own, and decides where.
- **Files are read in order**, the order of their properties' names. Opening the second passes over the first, which can then no longer be opened.
- **Nothing before the handler may open one.** Four kinds of check are given the command with its files on it: an attribute on a property or on the class, the class's own `IValidatableObject` or `IAsyncValidatableObject`, a payload policy, and a validator, FluentValidation's rule sets included. Each sees a file's name, type and length, and opening one there throws. That holds for any check added later too, since a file is given something to open only once the command has been accepted (`CommandFiles.Attach`). It is what makes the next section's guarantee hold.
- **A handler that reads none is fine.** The rest of the body is read and dropped once it returns.

`ScryFile` has a public constructor taking the name, the type, the length and what opens it. So a handler is tested without a server, and a bus's worker can be given the same class with a different way of opening it.


## 2. The body

```
POST …/command
Content-Type: multipart/mixed; boundary=scry3f1c…

--scry3f1c…
Content-Type: application/json

{"version":1,"id":"…","command":"SetPhoto","payload":{"id":1,"photo":{"name":"me.png","contentType":"image/png","length":48213}}}
--scry3f1c…
Content-Type: application/octet-stream
Scry-File: photo

<the bytes>
--scry3f1c…--
```

- **The first part is the command**, the same `CommandRequest` a command with no file is. Where a file's property stands, the payload has a **description** of it: `name`, `contentType` and, where it is known, `length`.
- **Each described file then follows**, in ordinal order of property names, named by `Scry-File`.
- **The closing boundary** says that was all.

**Why the JSON is first.** Every check a command goes through (`ScryProcessor.Admit`) needs the JSON and nothing else: the read-only switch, the limits, the caller's policy, binding, whether the files came with it, what is said of each, the rules on the properties and then on the class, the target, the payload policy, the validators. With the JSON first, all of them are over before a file is read. For a refusal Scry reads the JSON part, and at most one 16 KB buffer of what follows it.

**Whether the files came with it is settled before any of the command's own rules is asked**, since a rule may wait, and a command sent in the wrong form is refused whatever a rule would say. What is said of each file is then checked in the same pass as the rules on the properties, so a form is told of every field at once. The rules on the class are asked where that pass found nothing.

**A check that waits** leaves the rest of the upload with its sender. Measured on a socket, with a rule that waited ten seconds over a 15 MB file: 1.2 MB left the sender in the first two seconds and nothing more until the rule answered, and the file then arrived whole. That 1.2 MB is Kestrel's own buffer (`MaxRequestBufferSize`, 1 MB) and the operating system's. Kestrel's minimum rate did not apply, since it is measured only while something is reading. What does change is that the rule may not hear that its sender has gone. With a 100 KB file it was cancelled at once. With 15 MB it was not told in twelve seconds, and the command then failed in its handler as cut short. So a check that calls something slow needs a limit of its own. It holds no place under `MaxPendingCommands`, as an asynchronous policy or validator never has.

**Why `multipart/mixed`.** `multipart/form-data` is one of the three content types that a page on another site can post without a [preflight](https://developer.mozilla.org/en-US/docs/Web/HTTP/Guides/CORS#simple_requests), and an HTML form can send it on its own. `todo.md`'s F3 is the same hole closed for `text/plain`. `multipart/mixed` is not one of the three, and no form can send it, so a browser asks first and a server that has not allowed the other site refuses. It is also the type Scry already answers with for `[BinaryTransfer]`. `multipart/form-data` is refused with a `415`.

**Why not one raw body with the JSON in a header.** Headers are bounded at 32 KB by Kestrel and less by proxies, they are logged, and one body could carry only one file.

**Why not a second request.** Upload first and name the file in the command: that is two steps, a place to keep a file nobody has claimed yet, and a policy for who may claim it. That is an application's design, not something for Scry to assume. Scry does not store files.

**When it is used.** A body that describes a file is multipart, and any other is plain JSON as today. Each form is refused where the other belongs, so there is one way to send a given command. A command whose optional file was left out is plain JSON.


### What does not change

- A command with no file goes out as the bytes it goes out as now.
- A model with no file keeps its schema stamp. The stamp covers a command's name and each property's name and type display (`StampCommandMembers`), so a `ScryFile` property moves it as any new property does, and nothing else can. A file's limits are in introspection and outside the stamp, since they change what is accepted and not what is generated.
- `WireFormat.Version` stays as it is. An older client has no command with a file in its generated model. A newer client sends one only for a command that an older server does not have, and is refused for that.


## 3. Limits

| What | Bounded by | Passed, a client sees |
| --- | --- | --- |
| The JSON part | `MaxCommandBytes`, as today | `413 PayloadTooLarge` |
| One file, as declared | Its `[CommandFile]` | `400 InvalidPayload`, an error on the property. Nothing was read. |
| One file, as it arrives | The same number | The command's outcome is `Failed`, with an error on the property |
| All of one command's files together | `ScryOptions.MaxCommandFileBytes`, new, 30,000,000 by default | The server does not start |
| The whole body, as declared | What the largest command with a file could need | `413 PayloadTooLarge`, before anything is read |

`MaxCommandFileBytes` is the host's side of the number. The model says what a file may be, and a model is often a shared package. The host says what it will take, and a model asking for more stops the server from starting with a message naming both. Its default is Kestrel's own limit for a body, so nothing is raised unasked. Where the host does ask for more, Scry raises Kestrel's limit for this request alone (`IHttpMaxRequestBodySizeFeature`), to exactly what the model could need. A `RequestSizeLimit` the host put on Scry's own endpoints is one it chose for them, so it is never raised. A limit in front of Kestrel, in IIS or a proxy, is the host's to raise.

**A name, a type and a length are claims by the caller**, and each is treated as one:

- **The length** is refused where it is over the limit, and is otherwise only what the bytes are held to. A file longer or shorter than it said fails the command.
- **The content type** has to be a bare `type/subtype`. It is compared with what the property takes, and says nothing about the bytes. A handler that minds reads the first of them.
- **The name** is refused unless it is one segment: no `/` or `\`, no control character, not `.` or `..`, no unpaired surrogate, none of the characters that reverse the direction of text (`photo\u202Egpj.exe`), and at most 255 characters. Refused and not cleaned, since a cleaned name is a different name, and two can become the same one. What is left is safe to show and still not safe to use as a path: `CON` and `a:b` both pass. The docs say to store a file under a name of the server's making.

An error about a file names the property and never repeats what was sent.

**Time.** A command holds its place among `MaxPendingCommands` and, where the host set one up, its transaction open, while its file arrives. Kestrel drops a body slower than 240 bytes a second. So a host that turns files on and expects slow connections raises the first and is careful with the second: a handler that copies the file out and then opens its own transaction holds neither for long.


## 4. Arriving whole

A file can be cut short by a lost connection, a proxy or a client that lied. A handler that copied half of it must not be taken as done:

- **A stream ends where its file did.** The read that would say *no more* first checks that the length is what was declared and, for the last file, that the closing boundary followed it and no part after that. (What may come after a closing boundary means nothing, by the format's own rules, and the reader passes over up to 16 KB of it.) Otherwise it throws. So whoever read to the end has the whole file.
- **After the handler returns, and before anything is kept**, what it left unread is read and checked the same way. Only then are its changes saved and its transaction committed.
- **A failure stays failed.** It is remembered apart from what the handler does with the exception. A handler or a library that swallows it, or wraps it in one of its own, changes nothing.

So a command completes only where everything it was sent with arrived. Where it did not, the outcome is `Failed` with an error on the property, and a command transaction is rolled back. Without one, a handler that saved for itself before it had read the file to the end has saved. What a handler wrote elsewhere, such as half a blob, is its own to clear up, as for any other failure.

A command that fails or is refused does not read the rest.


## 5. The seam for a bus

A file cannot travel in a message, and the request it is arriving on is over by the time a worker runs. So it has to be stored somewhere by the time the message is sent, and Scry is not the one to store it.

```cs
public interface ICommandFileDispatcher :
    ICommandDispatcher
{
    Task Dispatch(CommandEnvelope envelope, IReadOnlyList<CommandFile> files, Cancel cancel);
}
```

- **What it is handed**: the envelope as now, and the files in the order they can be read, each with its property's name and its `ScryFile`.
- **What it promises**: that every file has been read to its end and stored by the time it returns, and that the message leaves after the last one. Since a stream ends only where its file did, one that read them all knows they arrived whole.
- **How it says that it can**: by implementing the interface. A command with a file that is claimed by a dispatcher without it stops the server from starting (`EnsureCommandsDispatchable`, which already knows which dispatcher claims which command). Found at startup and not at the first upload, like every other command with nobody to handle it.

An interface of its own, and not a member with a default on `ICommandDispatcher`, so that a dispatcher written before files existed is still one that cannot carry them. It is added with its first implementation, in stage 2. Until then the refusal covers every dispatcher, and the message says to leave that command to a handler in the request.


## 6. NServiceBus, with the Attachments library

`NServiceBus.Community.Attachments` adds an attachment to a message's `SendOptions` by name, and streams it into SQL Server, a file share or Azure Blob Storage.

**Packages.** The library's types are in a namespace per store (`NServiceBus.Attachments.Sql`, `.FileShare`, `.AzureBlob`), and nothing is shared between them. So:

- `Scry.Server.NServiceBus` gains an interface of two methods: write these files for this `SendOptions`, and open this one for this handler. It takes no dependency. With none registered, the dispatcher claims no command with a file.
- `Scry.Server.NServiceBus.Attachments.Sql` implements it, and is the only package that references `NServiceBus.Community.Attachments.Sql`. The other two stores are the same file compiled against another namespace, as the library itself does it.

**Naming.** The attachment is named for the property (`photo`). The caller's file name goes in the attachment's metadata, with the content type and the length, and is never a name in the store.

**Sending.** The files are added with the library's `Add(AttachmentFactory)`, which runs them one after another in the order given. `AddStream` keeps them in a dictionary, whose order is nobody's promise, and here the order matters. The command's `ScryFile` property is set to null on the message, so that no serializer meets it, and the description travels as the metadata.

**What the worker writes.** A behaviour puts a `ScryFile` back on the message before its handler runs, opening the attachment by name. So the handler is the same as in the request:

```cs
await using var photo = await message.Photo.OpenAsync(context.CancellationToken);
```

On a worker it opens a fresh read each time, so a retry reads it again from the start. `context.Attachments()` still works for whoever prefers it.

**A file whose message was not sent.** The library saves in its send behaviour, on a connection of its own, and commits before the message goes to the transport. Where the send then fails, the file is left with no message that names it, and its cleanup task removes it once its time to keep has passed. So an orphan costs space for ten days, by default, and nothing else.

**A message whose file is gone.** It cannot come from sending. It comes from the time to keep: ten days by default, or twice the message's time to be received. Immediate and delayed retries fit inside that with room. A message sat in an error queue for a fortnight does not, and neither does one deferred for longer. The attachment is then not found, and the message fails again. So the time to keep has to be longer than the longest a message may wait, error queue included. The adapter takes it as a setting with no default of its own, so that whoever configures one meets the question.

**The SQL transaction.** On the worker it is there already: over the SQL Server transport, the library deletes a handled message's attachments in the transport's own transaction. On the server it is not. `IMessageSession.Send` has no handler around it, so the library always opens its own connection, and the file is not part of a transaction that `UseCommandTransaction` began. The message is not either, so the two still agree with each other. Joining them needs [a change in the library](#changes-that-would-help-in-the-attachments-library).


### Changes that would help in the Attachments library

Each was found by reading the source. The first two matter most.

1. **Let a send outside a handler use a transaction the caller has.** Something like `options.Attachments().UseTransaction(sqlTransaction)`. `SendBehavior` looks for `SqlAttachmentState`, which only `ReceiveBehavior` sets, and otherwise opens and commits its own.
2. **Remove a part-written attachment on a file share.** `Persister.Create` makes the folder and the data file first, and `Save` leaves both where the source stream then throws. SQL Server rolls back and a blob is never committed, so only this store keeps half a file. An upload cut short by its sender is an ordinary event here and not a rare one.
3. **Remove what was saved where the send fails.** With no ambient transaction, a failure after the save leaves an orphan. Deleting it on the way out would be the best that can be done, and the cleanup task still covers a process that died.
4. **One interface for the three stores.** `IMessageAttachments` and `IOutgoingAttachments` are declared once for each namespace. A shared base would let one adapter cover all three.
5. **An exception type for an attachment that is not found.** It is a plain `Exception` today. With a type, an endpoint can send a message whose file has expired straight to the error queue, in place of spending its retries.


## 7. NServiceBus, with its own claim check

`NServiceBus.ClaimCheck` is the former DataBus. It takes a property out of the message as it is sent, and puts it back as it is received.

**What works today, with no change to Scry.** A command with a `byte[]` property, over an endpoint with a convention that names it:

```cs
endpoint.UseClaimCheck<FileShareClaimCheck, SystemJsonClaimCheckSerializer>().BasePath(folder);
endpoint.Conventions().DefiningClaimCheckPropertiesAs(_ => _.PropertyType == typeof(byte[]));
```

`NServiceBusDispatcher` sends the bound command as it is, and the send behaviour reads the property, stores it, sets it to null and puts the key in a header. The worker's endpoint puts it back before the handler. Nothing of that is Scry's. `ClaimCheckProperty<byte[]>` cannot be used: the schema refuses a payload property that is not a value.

`NServiceBusCommandTests.ClaimCheck.cs` proves it, over the learning transport, whose messages are at most 64 KB: 200,000 bytes arrive whole and the command completes with its result, and without the claim check the same command fails as it is dispatched. [Bytes the queue has no room for](../docs/commands-nservicebus.md#bytes-the-queue-has-no-room-for) documents it.

**What it is for.** It makes the message fit the queue, and only that. The bytes still arrive as base64 inside `MaxCommandBytes`, are still held whole on both sides (the source serializes to a `MemoryStream`), and are still in the mailbox. Nothing is ever removed from the file share: the implementation has a `TODO` where that would be.

**Can a streamed file go through it?** Not as a property. The send behaviour reads a value and serializes it, so the whole of it is in memory by then. But `IClaimCheck`, which is public and in the container, is `Put(Stream, …)` and `Get(key)`, both streams. An implementation of the two-method interface in [the section above](#6-nservicebus-with-the-attachments-library) over it is some twenty lines. It would have the claim check's storage and its lack of any cleanup.

**Which to use:**

| | |
| --- | --- |
| A file, of any size | `ScryFile`, with the Attachments library |
| A `byte[]` under `MaxCommandBytes` that is too large for the queue | The claim check |
| A file, where the claim check's store is already run and cleaned by something | `ScryFile`, with `IClaimCheck` behind the interface |


## 8. What is kept

The description in the JSON is all that is ever kept, because the JSON is all that is ever kept: `CommandRecord.Request` is what the audit trail, the mailbox's payload and a label on another device read. The bytes are never in it, so there is nothing to strip and nothing to forget to strip.

| Where | What it has of a file |
| --- | --- |
| The command mailbox | The property, `name`, `contentType`, `length` |
| `IScryAuditor` | The same |
| A label on another device | The same, as an upload with nothing to send |
| The logs and the traces | Nothing. They have the command's name. |
| The disclosure audit | Nothing. It records what was sent to a caller. |
| The sidecar | The JSON part |

A file's name can be personal (`smith-divorce.pdf`). It is as personal as anything else in a payload, and the mailbox's and the audit trail's docs say so about payloads. The docs for files say it again.

[Client usage](../docs/client-usage.md) keeps a command as its name and its property names, so a file adds its property's name and nothing else. What a file may be is in the description that is saved for each client version, so the check against a changed model says where a limit was lowered or a type taken away. The stamp does not show either.


## 9. Other transports

**SignalR and MCP refuse a command with a file**, as a payload the server will not take (`Validation`), in words that say to send it over HTTP. Both call the public `ScryProcessor.SendCommand`, which is where it is refused, so a transport that an application wrote over the same method refuses it too. Neither has a way to send bytes after a message that is worth inventing for this: SignalR's default message is 32 KB, and an agent has no file to stream.

The C# client refuses before it sends, over a SignalR transport. A client that uses the hub for its live queries and has files to send makes a second `ScryClient` over HTTP.

MCP's description of the schema leaves out a command that has to carry a file. One whose files may all be left out is listed without them, since an agent can send it so.


## 10. Lost, repeated and cancelled

| What happens | What becomes of it |
| --- | --- |
| The connection is lost while the file is being sent | The command fails on the server, as in [section 4](#4-arriving-whole), and keeps nothing. The sender sees a failed request. |
| The answer is lost after the file was sent | As today: `Unknown`, or asked for again by id where there is a mailbox. The file is not sent again. |
| The sender cancels while the file is being sent | The send is stopped, and the command fails as for a lost connection |
| The sender cancels after that | As today: it stops waiting, and the command goes on |
| The sender tries again | A new command with a new id. The client never does it unasked. |

**Cancelling while sending differs from today**, where a cancel never stops the request. It has to. The file is read from the caller's own stream, and a caller that has been handed back control will dispose it.

**Waiting.** `CommandWait` (3 seconds by default) says how long a send waits before it answers `Pending`. For a command with a file it is counted from when the file has been sent, for the same reason, and because a slow upload is not a slow server. A browser cannot say when that is, so the TypeScript client counts from the start as it does now. It sends a `Blob`, which the browser owns from then on.

**Sending twice.** A `ScryUpload` over a path or an array opens afresh each time. One over a stream can be sent once where the stream cannot seek.

**A refusal during a large upload.** Over HTTP/1.1 .NET's client sends its whole body before it reads the answer. Kestrel answers, goes on reading for about five seconds and then closes the connection. So a refused upload that takes longer than that reaches the sender as a broken connection, with the reason lost. Measured on one machine, with a 20 MB file and .NET's `HttpClient`: an upload of one second was told the refusal after 1.2 seconds, and one of twelve ended after 7.1 with `HttpRequestException`. HTTP/2 is not expected to have this, and was not tried. The commonest case is a file that is too large, so both clients are generated with each file's limits and refuse it before sending anything, with the outcome the server would have given.


## The clients

**C#.** The generated command has a `ScryUpload` where the server's has a `ScryFile`:

```cs
await client.Commands.SetPhoto(new()
{
    Id = 1,
    Photo = ScryUpload.FromFile("me.png", "image/png")
});
```

It is made from a path, an array or a stream. In Blazor, `IBrowserFile.OpenReadStream` gives the stream. A browser's `HttpClient` holds a request's body in memory unless the host opts in to streaming one (`SetBrowserRequestStreamingEnabled`, which needs HTTP/2), and that is the host's to set.

**TypeScript.** The property takes a `File`, or a `Blob` with a name. The body is a `Blob` made of the parts, so the browser reads the file from disk as it sends.

**The readers of a model that have to agree** (`MetadataModelReader`, `Schema`, `ModelSynthesizer`, `ModelDescriber` and the TypeScript generator's `display.ts`) each learn one more type, `ScryUpload`, and one more object on a payload property in introspection, `file`, holding `maxBytes` and `contentTypes`. It is written only where there is one.


## 11. Stages

**Stage 1, this branch.** Everything above but sections 5 to 7: a file on a command handled in its request, both clients, the refusals, and the sample.

| Stage | What | Needs |
| --- | --- | --- |
| 2 | `ICommandFileDispatcher`, the interface in `Scry.Server.NServiceBus`, and `Scry.Server.NServiceBus.Attachments.Sql` | Library changes 1 and 3 are worth having first and not required. SQL Server in `Scry.Backplane.Tests`, as LocalDB. |
| 3 | The file share and Azure Blob stores | Stage 2. Library change 2 for the file share. Azurite for a test of the last, so Docker or an install on the build machine. |
| 4 | Rebus | Stage 2's seam. Its data bus stores a stream and hands back an id, from its documentation. |
| 5 | Wolverine and MassTransit | What the session scoping them finds |
| 6 | Lists of files, and progress while sending | A use that asks for them |
| 7 | A document added to a claim, in Brindle | A new release of its contract: a folder under `showcase/contracts`, the shipped stamp, and the portal's recorded requests |

**Why the sample and not the showcase, for stage 1.** Brindle's contract is released as files and replayed, so a new command there is a release and not an addition. Its deployment is also open to anyone, who could then store files on it. Both are decisions of their own.

**Not planned:** resuming an upload, scanning one, and storing one. An application that needs any of them has an endpoint or a store made for it.


## Decisions left for the user

| | Question | Recommended |
| --- | --- | --- |
| 1 | The names `ScryFile`, `ScryUpload`, `[CommandFile]` and `MaxCommandFileBytes` | Keep them. They are public from the first release. |
| 2 | `MaxCommandFileBytes` of 30,000,000 by default | Keep it. It is Kestrel's own, so turning files on raises nothing. |
| 3 | Which stores stage 2 ships | SQL Server alone. It is the one that can share a transaction, and the other two are the same file later. |
| 4 | Which library changes come first | 1 and 2. The third is covered by the cleanup task, and the fourth only saves Scry two small packages. |
| 5 | Whether to ship the claim check's store behind the interface | No. Show it in the docs, and say that nothing cleans it. |
| 6 | Whether Brindle gets a document upload | Yes, with its next contract release, for signed-in staff, and switched off on the public deployment. |
