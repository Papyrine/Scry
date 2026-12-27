# Scry.Explorer.Ui

The query explorer's page: a Blazor WebAssembly app that compiles C# LINQ with Roslyn in the browser. This file is for contributors. What the explorer does and how a host maps it is in [docs/explorer.md](../../docs/explorer.md), and the document it reads is described in [docs/introspection.md](../../docs/introspection.md).

The non-UI logic lives in `Scry.Explorer.Core`: `ModelSynthesizer`, `RoslynWorkspace`, `SnippetExecutor`, `QueryBuilder`, `QueryPrinter`, `SchemaIndex`, the stores and the exporters. Anything that can be tested without a browser belongs there, and is tested in `Scry.Explorer.Tests`. This project is the shell around it.


## Building it

This project is in no solution. `Scry.Server.Explorer` is its only builder: the `EmbedExplorerUi` target publishes it in isolation and embeds the published `wwwroot` as manifest resources (`ExplorerAssets`), each asset as the Brotli copy the publish made of it. Building it from a solution as well would put two builds in one `obj` folder at once.

Do not publish it by hand. While this project targeted net10, `dotnet publish` on it set `TargetFramework` as a global property, which its restore carried down every project reference, and that rewrote the source generator's assets file with one target framework only. The next samples build then failed with `NETSDK1005`, and `dotnet restore src/Scry.slnx` repaired it. On net11 that has not reproduced, but `EmbedExplorerUi` is still the safe way: it restores without the property and sets it only on the publish.

The Roslyn packages stay on 5.12.0: read the comment in `src/Directory.Packages.props` before changing them. Roslyn runs here on the single-threaded wasm runtime, where versions have failed that work on the desktop. `dotnet test` on `src/` stays green when that happens, and only the explorer tests in `samples/Sample.Tests` fail, as timeouts.

`src/MonacoAssets.targets` prunes the Monaco files a C# editor never loads: the locale bundles and the TypeScript, CSS and HTML workers, about two thirds of what the package would otherwise embed. It is a denylist, because a denylist that misses a renamed file keeps it, which costs only bytes, where an allowlist would drop it and break the editor. The build fails when it drops any other number of files than it expects, so a Monaco upgrade that renames one is noticed either way. Every `basic-languages` grammar stays, since the content displayed decides which grammar Monaco asks for.


## How a run works

```mermaid
sequenceDiagram
    box Browser (Blazor WASM)
        participant UI as Explorer UI
        participant Synth as ModelSynthesizer
        participant Roslyn as RoslynWorkspace
        participant Exec as SnippetExecutor
    end
    participant Server

    UI->>Server: GET {Route}/introspect
    Server-->>UI: introspection document
    UI->>Synth: build query models from the document
    Synth->>Roslyn: same C# the generator emits
    Note over Roslyn: compiles in-browser —<br/>real IntelliSense + diagnostics
    UI->>Exec: user's LINQ snippet
    Note over Exec: compile, run against a capturing client,<br/>ToScryRequest (production translation)
    Exec-->>UI: serialized wire request
    UI->>Server: GET {QueryEndpoint}?q= (POST when too long or sensitive)
    Note over Server: validated like any other request
    Server-->>UI: rows + raw response
```

1. On load the page fetches `{Route}/introspect`.
2. `ModelSynthesizer` turns that document into the same C# the design-time generator would emit: the enums, one query model per type, and a `ScryQuery` facade. It can, because every member's `typeDisplay` is the exact type the generator declares.
3. `RoslynWorkspace` compiles that source in the browser, once. It wraps the user's snippet in a method body, with the variable declarations first and the query as the return value. So the C# completion service offers members, and the diagnostics are real compiler diagnostics. Every completion, diagnostic pass and hover is an edit to that one compilation, not a separate build.
4. `SnippetExecutor` compiles the same snippet against the models. The models are compiled once per schema, so each run compiles only the snippet. It runs the snippet against a capturing client to build the LINQ expression tree, and calls the production `ToScryRequest`. So the wire request shown comes from the same translation the real client performs.
5. The request is sent to `QueryEndpoint` [as a URL](../../docs/wire-format.md#the-url-form) if it fits within the `queryUrlLimit` the document carries and compares no sensitive member against a constant, and as a body otherwise, the same choice `ScryClient` makes. The limit comes from the document rather than from a response header, because the page is built and embedded when Scry is, and can carry no value of its own for one deployment.

`SnippetExecutor` splits a trailing terminal off the snippet before running it. The collection-shaping terminals (`ToListAsync`, `ToList`, `ToAsyncEnumerable` and the rest) all become a list on the wire. `MinBy`, `MaxBy` and their `Async` forms become an ordering and a `First`, and `ElementAt` a `Skip` and a `First`, as the client expands them. `ToPageAsync` keeps its own wire operator. Every other scalar and element terminal maps to its wire operator from the lambda it was written with.

Before *Run* translates anything, it diagnoses the text as written (`EnsureCompiles`). A snippet the editor would underline therefore never runs, even where the executor could have translated part of it.

A command a Monaco action runs goes through `FromEditor`, which renders once it finishes. The same command on a button is rendered by the framework. Without `FromEditor`, `Ctrl+Enter` and the other keybindings would run with nothing shown.


## What the shell is built around

Each of these is asserted by the browser suite in `samples/Sample.Tests`:

- **One Monaco editor.** `UiSnapshotTests` asserts `getEditors().length == 1`, and many tests index `getEditors()[0]`. Read-only panes are a `<pre>` with `Highlight`, and tabs swap the editor's content rather than its model.
- **`wwwroot/js/scry.js` is a classic `window.scry = {…}` object**, loaded before `Blazor.start()`. Tests replace `scry.download` from Playwright, and the early load is what lets `OnInitialized` restore state synchronously through `IJSInProcessRuntime`. It is not an ES module, and holds no Monaco or language logic.
- **The wire request is a strip beside the query, not an output tab.** Several tests read `[data-testid='wire']` while the result table is showing, and Playwright reads a hidden element as empty.
- **Every flex ancestor of `.scry-editor` has `min-height: 0` and `min-width: 0`.** One missing link collapses Monaco to a sliver that cannot be clicked. `ExplorerEditorAcceptsTyping` is the guard.

Each split is one ratio applied as an inline `flex: {ratio} 1 0%` (`PaneState.Grow`), dragged from JavaScript (`scry.trackPointer`, coalesced to one interop call per animation frame) and saved. `App` is split across `App.razor.cs` (fields, boot, the editor, Run and SQL) and `App.Shell.cs` (tabs, panes, shortcuts, storage). Components under `Components/` each declare `@namespace Scry`, since the folder would otherwise put them in `Scry.Components`.


## Design notes

Decisions the user guide states without their reasons.

- **What the query builder writes.** Everything the builder writes compiles in the editor's workspace and translates into a wire request. `QueryBuilderTests.EverythingItWritesCompilesAndTranslates` writes every comparison on every member a filter can name, every sort, the paging and every column, and holds it to that.
- **`byte[]` in the suggested query.** It is recognised by its declared type, because introspection has no flag for `[BinaryTransfer]`: the attribute changes how a value is sent, not what a query can read.
- **Declarations before the query.** Only declarations are allowed there, so that the snippet reads as two parts: the values, then the query that reads them. The rule is about the snippet's shape, not a limit on what the browser runs.
- **Format.** A line is broken only where the break means something: the chain because each operator is a step, and a projection because each member is a column. The declarations are left alone because the button does not reindent the user's own code, and text that does not parse is reported rather than rewritten, because a formatter that guesses at a half-typed query only produces a differently half-typed one.
- **Script hashes, not a nonce.** The page's two inline scripts are allowed by hash. The page is built once per mapping and prefix: the base href is written in, the scripts are hashed from that same text, and the bytes get their `ETag`. A nonce would have to be generated into the page for every response, and every revalidation would then be a full download.


## The screenshots

The screenshots in `docs/explorer.md` and the readme are not files kept beside the docs. They are **Verify baselines**, and the markdown's `<img>` tags point straight at them. `ExplorerRun`, `ExplorerQueryBuilder` and `ExplorerIntelliSense` in `samples/Sample.Tests/UiScreenshotTests.cs` drive the live explorer with Playwright and capture them, so a change to the UI fails a test instead of leaving a stale picture in the docs:

```bash
dotnet test --solution samples/Scry.Samples.slnx --treenode-filter "/*/*/UiScreenshotTests/*"
```

Accepting the received file republishes the image: move `*.received.png` over `*.verified.png`, or accept it from the Verify diff tool. The fixture is `[Category("Browser")]` so that a run can leave it out. Pixel output depends on the environment, so expect a first run on a new OS or CI image to need its baselines seeded again.

These three use their own widths instead of the fixture's default. A shell divided into a rail, a schema pane, an editor and an output column needs a minimum width. Below it, the capture shows the shell squeezed to fit rather than the layout itself. So the run and query builder captures are **1400** wide, at the cost of some softening when a doc renderer scales them down. The IntelliSense capture is **1200** wide, and first moves the schema pane and most of the output column out of the way, through the same stored pane sizes the shell restores from. Otherwise, once those panes took their share, the editor would be narrower than the suggest widget, and neither pane is what that image is about. The run capture's query is broken across lines so it can be read in full without a horizontal scrollbar over it.

Two things in Monaco change on their own and would make two identical runs differ by a column of pixels, so both are settled before the capture: the caret is pinned solid, and the test removes the fade from Monaco's scrollbars, so every scrollbar is already in its final state.

The shell fills the viewport and scrolls inside its panes, so these are viewport captures, not full-page ones: there is nothing below the fold to stitch on.

The frame around each image comes from an `<img border="1">` in the markdown rather than from the pixels. A `style` attribute would not work there: GitHub's markdown sanitizer strips `style`, while `border` is on its allowed-attribute list.
