# Scry for TypeScript

The TypeScript client has two parts: a generator that writes typed models from a description of the server, and a client that sends the same request bytes as the C# client for the same query. It is published to npm as `scry-client`, from the build that `npm run build` writes into `dist/`. This folder's own `package.json` is private, because the source is never published.

[docs/typescript.md](../../docs/typescript.md) is the documentation for using it: [a quick start](../../docs/typescript.md#quick-start), [generating the model](../../docs/typescript.md#generating-the-model) with or without a running server, [writing queries](../../docs/typescript.md#writing-queries), and the two samples that run it against `Sample.WebServer`. This file is for working on the client itself.


## Running the tests

In this repository the client is TypeScript source, which Node 23.6 or later runs directly, so the tests and the samples need no build step.

```bash
npm ci
npm run check
```

`check` type-checks the code, including the type-level assertions in `test/types.ts`, and runs the tests. None of them need a server. They read fixtures that the .NET side keeps as Verify snapshots in `src/Scry.Tests/TypeScript`: the wire vocabulary, the test model's description, the request corpus, and each endpoint's HTTP exchanges. So a change on the .NET side shows up as a failing client test. Accept a changed snapshot as with any other, then update the client to match.

`test/corpus.test.ts` writes every query in the .NET `WireShapeTests` corpus in TypeScript and compares the bytes with what the C# client wrote. All of them match except three queries that C# writes in a way TypeScript cannot; `test/corpus-cases.ts` lists them and explains why. Every answer in the corpus is read back as well.

The models generated from the two fixture descriptions are committed under `test/generated`. After changing the generator, or after the .NET side accepts a new description, generate them again and review the diff as part of the generator change:

```bash
npm run fixtures
```


## Against a server

`test/server.test.ts` is the one deliberate exception to needing no server: an end-to-end test against a running `Sample.WebServer`. It generates the model from the server's introspection URL, which checks the generator against what a real server serves, then sends real queries, streams, batches, live queries, commands and attachment fetches through it. It is skipped unless `SCRY_SERVER` points at the server, which listens on port 5000 when started with `dotnet run --project samples/Sample.WebServer`:

```bash
SCRY_SERVER=http://localhost:5000 node --test test/server.test.ts
```

It writes to the sample's database, including commands and a bulk reprice, so anything that reads the seeded rows afterwards finds them changed. `Sample.WebServer` creates a fresh database each time it starts.

`samples/Sample.TypeScriptClient/integration.ps1` runs everything end to end, as CI's `build` job does after its test suites. It builds `Sample.WebServer`, whose build writes the description, and starts it. It then generates the client three times: from the build's description, from the description the server writes on startup, and from the introspection endpoint. All three must match, apart from the `// From:` line that names their source. Finally it runs the console sample, builds the browser sample with Vite and drives it headless, and runs the server tests, all against that server. Like the .NET suites, it needs LocalDB.

```powershell
./samples/Sample.TypeScriptClient/integration.ps1
```

The browser sample's test (`samples/Sample.TypeScriptWeb/test/browser.test.ts`) serves the pages with Vite's dev server and drives each one with `playwright-core`, in Edge or Chrome, whichever is installed (`playwright-core` downloads no browser of its own). This mirrors how the Blazor sample's tests drive its pages. A console error fails the test for the page that logged it, and the tests leave the data as they found it.


## The samples in CI

CI's TypeScript job has no .NET, so it generates each sample's model from the sample model's committed description (`npm run generate:snapshot`) rather than from a build, and type-checks the samples against it. Every TypeScript example in `docs/typescript.md` comes from one of the samples or from the client's own tests, so this compiles each of them. The stamp in that description is scrubbed, so a model generated from it reports itself stale against a real server.


## The published package

npm gets a compiled build, not the source. Node does not strip types from files under `node_modules`, so a TypeScript package would not run once installed. Neither would its Vite plugin, since Vite leaves a config's imports from `node_modules` for Node to load. `npm run build` compiles the client and its declarations into `dist/`. It also copies in the two modules the client imports from `src/Scry.Tests/TypeScript` (the wire vocabulary and the .NET base class library's enums), and writes the package's own `package.json` and readme. The version is the one `src/Directory.Build.props` sets for the NuGet packages, unless `--version` is passed. The source folder's `package.json` is marked private, so the source cannot be published by mistake.

```bash
npm run build
npm run verify-package
```

`verify-package` packs `dist/` and installs the tarball into a new project in a temporary folder, where nothing can resolve to this repository. It then checks five things: the installed `scry-codegen` writes the same model as the source generator; code written against the package type-checks without Node's types; Node runs that code, and it sends the same request as the C# client; a real TanStack Query answers the installed adapter's options; and a Vite build generates a model through the installed plugin. It installs Vite and TanStack Query from the registry, so it is not part of `check`.

CI's TypeScript job builds, packs and verifies the package on every run, and keeps the tarball. On a version tag, once the .NET suites, the end-to-end run and that job have passed, the `publish-npm` job publishes the tarball at the tag's version. Like the NuGet job, it uses trusted publishing: npm checks GitHub's token against the publisher configured for the package, so no token is stored, and the package carries provenance. A version that is already published is skipped, and a prerelease is published under the `next` tag. The trusted publisher is set up on npmjs.com, for this repository, the `build.yml` workflow and the `npm` environment.
