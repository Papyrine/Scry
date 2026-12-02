# Scry for TypeScript

The TypeScript client has two parts: a generator that writes typed models from a description of the server, and a client that sends the same request bytes as the C# client for the same query. It is published to npm as `scry-client`, from the build that `npm run build` writes into `dist/`. This folder's own `package.json` is private, because the source is never published.

[docs/typescript.md](../../docs/typescript.md) is the documentation. It covers [generating the model](../../docs/typescript.md#generating-the-model), with or without a running server, [writing queries](../../docs/typescript.md#writing-queries), and [developing the client](../../docs/typescript.md#developing-the-client): the tests, the fixtures the .NET side keeps for them, and the end-to-end run. Two samples run the client against `Sample.WebServer`: `samples/Sample.TypeScriptClient` on Node, and `samples/Sample.TypeScriptWeb` in a browser.

```bash
npm ci
npm run check
```

`check` type-checks the code and runs the tests. Tests that need a running server are skipped unless `SCRY_SERVER` points at one.

```bash
npm run build
npm run verify-package
```

`build` compiles the package that npm publishes into `dist/`. `verify-package` installs that package into a separate project and uses it the way an app would.
