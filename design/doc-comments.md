# Doc comments

**Status: built, 2 January 2027.** Every choice below was mine to recommend and nobody has been asked about one. Each is marked *Recommended, and taken*, so that it can be found and changed. [What building it changed](#what-building-it-changed) lists where the first version of this page was wrong.

Nothing here changes `WireFormat.Version`, the schema stamp, or the bytes of a query, an answer or a command. Only the description of a model changes, and only on a host that asks for it.


## The problem

A model's members are documented where they are declared, and the people who write queries never see it:

- **The generated client says nothing of what a member means.** `OrderQueryModel.Amount` has a type. Whether it includes tax is in a comment in a project the client does not reference.
- **The explorer says less.** Hover gives a full name, and the schema pane has a remark saying that Scry carries no descriptions.
- **The alternative is a second copy.** An attribute such as `[Description]` would repeat the comment, and the two would drift apart.

The compiler already writes the comments to a file beside the DLL that Scry already reads, so no new annotation is needed.


## The design in short

| Topic | Decision |
| --- | --- |
| Source of the text | `Model.xml` beside `Model.dll`, which `GenerateDocumentationFile` writes. |
| What is carried | The `<summary>`, as plain text. |
| Whose | Types and members the allow-list already shows. A reference to anything else loses its name. |
| The C# client | Always, where the file is there. |
| The description a server gives | Only with `options.DescribeComments`, which is off. |
| The stamp | Never. A comment is added after the stamp is computed, on both sides. |
| No file | The same output, byte for byte, as before. |
| A bad file | The same as no file. Nothing fails and nothing warns. |


## Where the text comes from

*Recommended, and taken.* The file is the model DLL's path with `.xml` in place of `.dll`. Both sides look there: the generator from `ScryModelDll`, the server from the model assembly's location. A server published as one file has no location, and looks in its base directory for the assembly's name.

Reading it never fails a build or a start:

| The file | What happens |
| --- | --- |
| Is not there | No comments. |
| Is not well-formed, or stops halfway | No comments at all. Half of them would look like a model only partly documented. |
| Has a comment for something the model no longer has | Ignored. |
| Has no comment for a member | That member has none. |
| Declares a DTD | Refused, as not well-formed. An entity is never expanded and no address is read. |

No diagnostic is raised. A warning would fail every client built with warnings as errors, and for text that changes nothing a client does. The docs have a list of what to check when nothing shows.

A malformed comment never gets this far: the compiler warns (CS1570), leaves it out of the file, and writes a remark in its place.


## Which tags

*Recommended, and taken.* Only `<summary>`. `<remarks>` is where a model's author explains how something is stored or why it is done so, which is written for the team and not for a client. `<value>` repeats the summary in nearly every model that has both.

The result is plain text, since it is read in four places with four markups. Paragraphs are kept apart and everything else is laid out as one line:

| In the summary | What is carried |
| --- | --- |
| Text, `<c>`, `<code>`, `<b>`, any other element | Its text. Whitespace runs become one space. |
| `<para>`, `<br/>` | A new paragraph. |
| `<list>` | Each item a paragraph starting `- `, as `term: description` where it has both. |
| `<see langword="null"/>` | `null`. |
| `<see href="…">label</see>` | The label, or the address where there is none. |
| `<see cref="…"/>`, `<seealso cref="…"/>` | The name a client knows it by, or `…`. See [What leaks](#what-leaks). |
| `<see cref="…">label</see>` | The label. It is the author's text. |
| `<paramref name="…"/>` | The name where the type has a visible member of it, or `…`. |
| `<typeparamref name="…"/>` | `…`. A client never sees a type parameter. |

A summary with nothing left in it is no comment.


### Inheriting a comment

*Recommended, and taken.* The compiler writes `<inheritdoc/>` down and does not follow it, so Scry does, within the model assembly:

- **A property** with no comment of its own, or with a bare `<inheritdoc/>`, takes the comment of the property it overrides, then of the interface property it implements. An editor does the same.
- **A type** with a bare `<inheritdoc/>` takes its base's, where the base is visible too. Without one it takes nothing, since a base's comment describes something else.
- **`<inheritdoc cref="…"/>`** is followed only to something visible.


### Hostile text

*Recommended, and taken.* A comment is the author's text in somebody else's source file, so it is written as data:

- In C#, each line starts with `///` and is escaped as XML. `U+0085`, `U+2028` and `U+2029` end a line in C# and are ordinary text in XML. They are whitespace here, and a run of whitespace is one space.
- Control characters, lone surrogates, and the bidirectional overrides that make source read in another order than it compiles are dropped.
- In TypeScript, `*/` is broken and `@` is written `\@`, so that a comment begins no JSDoc tag. A description can be read from any address, so the characters the other readers drop are dropped here again.
- In the explorer, hover is markdown, so every punctuation mark is escaped. Completion and the schema pane take plain text. The model the explorer compiles has no comments in it.


## What leaks

A comment is written by someone thinking of the people who read the model, and it goes to the people who read the client. Three rules, each enforced where the text is read:

1. **Only a visible thing has a comment.** The text is looked up for each type and member the finished surface has. A `[QueryIgnore]` member, a type not opted in and a hidden command property are never looked up.
2. **A reference to something hidden loses its name.** `<see cref="Employee.Salary"/>` becomes `…`. So does one the compiler could not resolve, since nobody can say what it names. What is visible is named as a client knows it: a source by its class, a command, capability or result by its wire name, a member as `Name` on its own type and `Type.Name` on another. The .NET types a member can have (`string`, `int`, `DateOnly` and the rest of that list), with their properties and fields, keep their names. No other type in `System` does, since a model can declare types of its own there.
3. **The server sends comments only where it is told to.**

*Recommended, and taken:* the option is `ScryOptions.DescribeComments`, and it is off. A description is served over HTTP to whoever the host lets read it. Turning on `GenerateDocumentationFile` for some other reason, such as a package's IntelliSense, should not change what that answers.

The C# client has no such switch. Its source is generated on the machines of people who build it, from a DLL they were given, beside an XML file they were given. Comments are not in the compiled assembly. They are in the client's own XML file, if it writes one.

No rule can read prose. A comment that says "hidden because it shows the margin" says so to everyone, and [security](../docs/security.md) tells the author to read theirs before turning this on.


## When the generator runs again

The generator reads a file the compiler does not watch. `ComputeScryStamp` hashes the DLL into `ScryModelStamp`, and a change to that property is what makes it read again.

A comment-only edit usually changes the DLL as well, but only through the checksum of its PDB, and not where there is none. So the XML is hashed too:

*Recommended, and taken.* `ScryModelStamp` is the DLL's hash, followed by the XML file's where there is one. With no XML the property is what it is today. The shipped `.targets` and each of the eight projects that write the wiring out carry the same change.

Reading again is not generating again. The comments are part of the extracted model, which is compared by value: an edit to a hidden member's comment reads the DLL once and stops there. An edit to a visible one runs the generation step, which writes every file, and the files it does not appear in come out as they were.


## The schema stamp

*Recommended, and taken.* A comment never moves it, so that correcting a spelling does not tell every deployed client that it is stale. This holds by where the comments are added rather than by a rule to remember:

- **The generator** hashes named parts of the extract (`ModelStamp`). The comment is a field of its own which that code does not read.
- **The server** computes the stamp from the surface, and adds comments to a description made from it afterwards (`Schema.Comments.cs`).

So two servers of one model describe it under one stamp, one with comments and one without. Anything that compares descriptions by stamp compares them without.


## What is written in the client

*Recommended, and taken.* The generator already writes summaries for some things. Which text leads depends on whether the generated thing *is* the model's or is only *about* it:

| Generated | With a comment in the model | With none |
| --- | --- | --- |
| A query model, a command, a result | The model's comment is the summary. What is written today moves to the remarks. | As today |
| The command's send method | The same. | As today |
| A source's entry point, a member, an enum and its values | The model's comment is the summary. | None, as today |
| `CanRenameEmployee`, `WhyNotRenameEmployee` | What is written today stays the summary, since it says what the member answers. The command's comment is in the remarks. | As today |

A comment of several paragraphs is written as `<para>` elements.


## The description

*Recommended, and taken.* Introspection gains one optional field, `Summary`, on a type, a member, an enum, a command, a result and a capability. It is written only where there is text, so a description without comments has the bytes it has today. An enum's values are strings in one list, so their comments are a second list, `Summaries`, in the same order, empty where a value has none. That is the shape `Constants` already has.

`scry-describe` writes the same description at build time, and gains `--comments` for the option it cannot see. Off by default for the same reason.

Four readers of a description must not see comments, and are given one without whatever the option says:

- **The usage store and the client check** keep one description per stamp and compare it with today's. A comment would read as a change.
- **The MCP adapter.** See [MCP](#mcp).
- **The stamp**, as above.


### The readers that must agree

| Reader | What it does |
| --- | --- |
| `MetadataModelReader` | Reads the comments into the extract, in a pass of its own over the finished extract. |
| `Schema` | Reads them into the description, in a pass of its own over the finished description. |
| `ModelDescriber` | Copies them out of the extract, where asked to. |
| `SchemaIndex` | Answers for them in the explorer, by type and member. `ModelSynthesizer` leaves them out of the source the explorer compiles. |
| The TypeScript generator | Writes them as JSDoc. |

The first two find the same things by different means: one decodes metadata, the other reflects. What they then do with the XML, which is most of the work, is one shared source file (`DocSummaries`). `DescribedCommentsTests` compares them byte for byte, through `ModelDescriber`, over a model with a comment in every place one can be.


## The explorer

*Recommended, and taken.*

- **Hover** shows the comment under the full name of what is hovered.
- **Completion** shows it beside the list, for the selected item.
- **The schema pane** shows a type's under its heading when it is opened, and a member's as the tooltip of its name. A line under every member would push the members off the screen, which is what the pane is for.

None of them comes from the C# the explorer compiles, which has no comments in it. Roslyn does not read documentation from source it was given without being asked to parse it, and the text would have to be escaped into XML and read back out for nothing. The name under the pointer is looked up in the description.


## TypeScript

*Recommended, and taken: build it.* The generator there already writes JSDoc for commands and obsolete members, from a function that takes a summary. The comments go through it, and never into the runtime `schema` object, which is shipped to browsers. The client's `schema` constant therefore does not change.

An enum's values are an array of literals, where an editor shows nothing for one element. They are listed in the enum's own comment. A `can…` or `whyNot…` member says what its command is for, after the command's name.


## Model packages

A package made by `dotnet pack` carries the XML at `lib/<framework>/`, beside the DLL, when `GenerateDocumentationFile` is on. That is where the generator looks, so a client of [a model package](../docs/model-package.md) needs nothing more. A package assembled from a `.nuspec` has to list the file.

A server that restores its model as a package does not get the file in its output by default. It needs `CopyDocumentationFilesFromPackages`.


## Inherited, generic, nested, split

| Shape | What happens |
| --- | --- |
| A member declared on a base that is not opted in | Carried to each type it is visible on, from the base's comment. The base's own name is hidden. |
| A generic base, `Entity<TKey>` | Found under its open form, as the compiler writes it. |
| A nested type | Found with `.` between the names, as the compiler writes it. |
| A positional record's properties | Found as properties. The compiler writes a `<param>` out as each property's summary. |
| A model split over several assemblies | Only the model DLL's own XML is read, since only its types are. A base in another assembly is refused or gives no members today, and that does not change. |


## MCP

*Recommended: not built here.* An agent would gain the most from this, since it has nothing but names to go by. What it would take:

- **The description itself.** `describe_schema` answers with the same description, and the one line that leaves comments out of it would go.
- **Size.** That answer goes into a context window. Brindle's description is about 50 KB and its comments would add to it. A tool that describes one source at a time may have to come first.
- **Trust.** To an agent a comment is an instruction that arrived with a tool's answer. It is the model author's own text, so it is no less trusted than the tool, but the docs would have to say that what is written there is read and may be acted on.
- **A switch.** `DescribeComments` says that people may read them in the explorer. Whether an agent may is a separate answer, so `ScryOptions.Mcp` or a setting beside it would have to ask.


## What building it changed

- **The explorer compiles no comments.** This page first had `ModelSynthesizer` write them into its source.
- **A `System` type is not enough to keep a name.** A model can declare types in that namespace, so it is now a closed list of the types a member can have.
- **Nothing in the generator regenerates one file.** It has one output step, so a visible edit runs all of it.
- **The disclosure audit records which description was sent.** It keeps the bytes of the schema a caller was sent, and there are now two of them: an agent's has no comments and the explorer's may.
- **A test project writes no XML by default.** A test over a model in the test assembly has to turn it on, or it passes with no comments to find.


## What is not covered

- `<remarks>`, `<value>`, `<example>` and `<exception>`.
- Comments in more than one language.
- A link from a comment in the generated client to the generated type it names. The name is text.
- A way to leave comments out of the C# client, other than not giving it the file.
