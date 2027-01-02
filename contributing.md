# Contributing


## Editing these docs

The markdown in this repository, `readme.md`, the pages under `/docs` and each package's `nuget-readme.md`, has its code blocks **generated in place**. Edit the `.md` files directly, then build `src/Scry.Tests`, which runs [MarkdownSnippets](https://github.com/SimonCropp/MarkdownSnippets) to overwrite the content inside each `snippet` region with the current source. Prose outside those regions is written by hand; only the snippet blocks are generated.

```bash
dotnet build src/Scry.Tests/Scry.Tests.csproj
```

Every code block sourced from the repo is pulled in with a `snippet: key` directive, where the key is defined in a real source file:

```cs
// begin-snippet: myKey
...code...
// end-snippet
```

This keeps the code in the documentation compiling and tested along with the code it describes. Never edit the text between a `snippet` directive and its `endSnippet`: change the source it comes from and rebuild.

Text that more than one page shares lives in `docs/includes/*.include.md`, and is written into each page that names it with an `include` directive. Edit the include file, not its copies.

The screenshots the docs show are the browser suite's Verify baselines (`samples/Sample.Tests/*.verified.png`). To change one, change the UI, let the test fail, and accept the received file.

The same build checks the prose, and fails on a page that uses one of the filler words its content validation lists.


## Keeping the readers aligned

Two components read the model's [annotations](docs/annotations.md) independently:

- `MetadataModelReader` in the source generator reads the model DLL's metadata through `System.Reflection.Metadata` at build time. It drives the generated client code.
- `Schema` in the server reads the loaded assembly by reflection at startup. It drives validation and introspection.

They must agree on which types and members are exposed, on which base type each model derives from, and on the C# type name each member gets. The server's introspection then describes exactly what the generator emitted, and the [query explorer](docs/explorer.md) can rebuild the same model in the browser from it. Where a change touches one reader, it touches the other.

Some rules are compiled into both from one file in `src/Shared/`:

| File | Rule |
| --- | --- |
| `SchemaStamp.cs` | The [schema stamp](docs/schema-versioning.md)'s hash. Its inputs are still gathered twice, by `ModelStamp` in the generator and by `Schema`. |
| `CSharpIdentifier.cs` | Which [source names](docs/annotations.md#naming-a-source) are allowed. |
| `CollectionShapes.cs` | The [collection types](docs/annotations.md#collections) a member can be declared as. |
| `BclEnums.cs` | The [BCL enums](docs/annotations.md#scalars) a member can be typed as. |
| `DocSummaries.cs`, `DocText.cs` | What the model's [comments](docs/source-generator.md#comments) say: whose are carried, which names a reference keeps, and the plain text of each. Each reader gives it the same declarations, found its own way. |

`LockstepTests` in `Scry.Tests` runs the generator's reader over the test model and compares the stamp and every member with the server's description. `CompiledLockstepTests` does the same over models compiled for the shapes the test model leaves out: generic bases, overrides through opted-in bases, members hidden with `new`, and overrides of members declared in another assembly. `DescribedCommentsTests` compares the two readers over a model with a comment in every place one can be.
