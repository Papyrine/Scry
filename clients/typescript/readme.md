# Scry for TypeScript

The TypeScript client: a generator that writes typed models from a description of the server, and a client whose queries are the C# client's bytes for the same query. It is published to npm as `scry-client`, from what `npm run build` writes into `dist/`; this folder's own `package.json` is private, since the source is never published.

[docs/typescript.md](../../docs/typescript.md) documents it: [generating the model](../../docs/typescript.md#generating-the-model), with or without a running server, [writing queries](../../docs/typescript.md#writing-queries), and [developing the client](../../docs/typescript.md#developing-the-client), which covers its tests, the fixtures the .NET side keeps for them, and the end-to-end run. Two samples run it against `Sample.WebServer`: `samples/Sample.TypeScriptClient` on Node, and `samples/Sample.TypeScriptWeb` in a browser.

```bash
npm ci
npm run check
```

`check` type-checks and runs the tests. Those that need a running server are skipped unless `SCRY_SERVER` names one.

```bash
npm run build
npm run verify-package
```

`build` compiles the package npm publishes into `dist/`, and `verify-package` installs it into a project of its own and uses it as an app would.
