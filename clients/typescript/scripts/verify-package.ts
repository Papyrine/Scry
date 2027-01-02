// Consumes the packed package as an app would, from a project of its own outside this repository,
// where nothing resolves to the source tree: installed from the tarball into node_modules, its
// command generating a model, its types checking code written against it, its runtime sending that
// code's request, its options answered by a real TanStack Query, and its Vite plugin generating a model as
// a real Vite build starts.
//
//   node scripts/verify-package.ts                    packs dist/ (npm run build first)
//   node scripts/verify-package.ts <tarball>          checks a tarball already packed, as CI does
//   node scripts/verify-package.ts --keep             leaves the consumer project for a look
//
// Not part of npm run check: it installs from the registry, Vite and TanStack Query at the versions this
// tree has.

import assert from "node:assert/strict";
import { execFileSync, execSync, type StdioOptions } from "node:child_process";
import { copyFile, mkdir, mkdtemp, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { parseArgs } from "node:util";

const root = join(import.meta.dirname, "..");
const repository = join(root, "..", "..");
const testModel = join(repository, "src", "Scry.Tests", "TypeScript", "introspection.verified.json");
const sampleModel = join(repository, "samples", "Sample.Tests", "UiSnapshotTests.ExplorerIntrospectionEndpoint.verified.txt");
const framings = join(repository, "src", "Scry.Tests", "TypeScript", "framings.verified.json");

const { values, positionals } = parseArgs({ options: { keep: { type: "boolean" } }, allowPositionals: true });
const consumer = await mkdtemp(join(tmpdir(), "scry-client-consumer-"));

// npm is a .cmd on Windows, which Node starts only through a shell, and a shell is handed one command
// line rather than arguments it would join unquoted.
function npm(args: readonly string[], cwd: string): string {
  const stdio: StdioOptions = ["ignore", "pipe", "inherit"];
  if (process.platform !== "win32") {
    return execFileSync("npm", args, { cwd, encoding: "utf8", stdio });
  }

  return execSync(["npm", ...args.map(_ => `"${_}"`)].join(" "), { cwd, encoding: "utf8", stdio });
}

function node(args: readonly string[], cwd: string): string {
  return execFileSync(process.execPath, args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "inherit"] });
}

function step(what: string): void {
  console.log(`== ${what}`);
}

try {
  let tarball = positionals[0];
  if (tarball === undefined) {
    step("Packing dist/");
    const packed = JSON.parse(npm(["pack", join(root, "dist"), "--pack-destination", consumer, "--json"], root)) as { filename: string }[];
    tarball = join(consumer, packed[0]!.filename);
  }

  tarball = resolve(tarball);
  const beside = await Promise.all(["vite", "@tanstack/query-core"].map(async name => {
    const { version } = JSON.parse(await readFile(join(root, "node_modules", name, "package.json"), "utf8")) as { version: string };
    return `${name}@${version}`;
  }));

  step(`Installing ${tarball}, ${beside.join(" and ")} into ${consumer}`);
  await writeFile(join(consumer, "package.json"), JSON.stringify({ name: "consumer", private: true, type: "module" }, null, 2));
  npm(["install", tarball, ...beside, "--no-audit", "--no-fund", "--prefer-offline"], consumer);
  const installed = JSON.parse(await readFile(join(consumer, "node_modules", "scry-client", "package.json"), "utf8")) as { version: string; private?: boolean };
  assert.equal(installed.private, undefined, "The packed package.json is not private.");
  const shipped = await readdir(join(consumer, "node_modules", "scry-client"), { recursive: true });
  assert.ok(!shipped.some(_ => _.endsWith(".ts") && !_.endsWith(".d.ts") && !_.endsWith(".d.mts")), "The package ships no TypeScript source.");

  // The bin the package declares, on the test model's description: the model the source tree's own
  // generator wrote, but for the module it takes its types from and the input it names.
  step("Generating a model with the installed scry-codegen");
  npm(["exec", "--offline", "--", "scry-codegen", "--input", testModel, "--output", "model.ts"], consumer);
  const generated = await readFile(join(consumer, "model.ts"), "utf8");
  const committed = await readFile(join(root, "test", "generated", "test-model.ts"), "utf8");
  const comparable = (text: string) => text
    .replace(/^\/\/ From: .*$/m, "// From:")
    .replace(/^\/\/ Schema stamp: .*$/m, "// Schema stamp:")
    .replace("\"../../src/runtime/index.ts\"", "\"scry-client\"");
  assert.equal(comparable(generated), comparable(committed), "The installed generator does not write what the source tree's does.");

  // Code written against the package: the declarations type-check it with no Node types at all, as a
  // browser app has none, and Node runs it, the package from node_modules as JavaScript.
  step("Type-checking and running code written against the package");
  await writeFile(join(consumer, "consumer.ts"), `import { createScry, serializeRequest } from "scry-client";
import { schema, type Sources } from "./model.ts";

const scry = createScry<Sources>(schema, { defaultProjection: "server", stamp: false });
const request = scry.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toRequest();
const names: { name: string }[] = [];
console.log(serializeRequest(request), names.length);
`);
  await writeFile(join(consumer, "cached.ts"), `import { QueryClient } from "@tanstack/query-core";
import { createScry } from "scry-client";
import { scryQuery } from "scry-client/tanstack";
import { schema, type Sources } from "./model.ts";

const scry = createScry<Sources>(schema, {
  transport: { query: async () => ({ text: JSON.stringify({ version: 1, kind: "List", payload: [{ name: "Alice" }] }) }) }
});
const rows: { name: string }[] = await new QueryClient().fetchQuery(scryQuery(scry, _ => _.employee.select(row => ({ name: row.name })).toList()));
console.log(rows.map(_ => _.name).join());
`);
  await writeFile(join(consumer, "tsconfig.json"), JSON.stringify({
    compilerOptions: {
      target: "esnext",
      module: "nodenext",
      moduleResolution: "nodenext",
      lib: ["esnext", "dom"],
      types: [],
      strict: true,
      exactOptionalPropertyTypes: true,
      noUncheckedIndexedAccess: true,
      noEmit: true,
      allowImportingTsExtensions: true,
      verbatimModuleSyntax: true
    },
    files: ["consumer.ts", "cached.ts", "model.ts"]
  }, null, 2));
  node([join(root, "node_modules", "typescript", "bin", "tsc"), "-p", consumer], consumer);
  const recorded = (JSON.parse((await readFile(framings, "utf8")).replace(/^﻿/, "")) as { name: string; requestBody?: string }[])
    .find(_ => _.name === "A list, as a body")!;
  assert.equal(node(["consumer.ts"], consumer).trim(), `${recorded.requestBody} 0`, "The installed client did not write the request the C# client sends.");
  assert.equal(node(["cached.ts"], consumer).trim(), "Alice", "The installed adapter's options were not answered through TanStack Query.");

  // The plugin as a Vite build loads it: from node_modules, which Vite leaves to Node.
  step("Building a page with the installed Vite plugin");
  await copyFile(sampleModel, join(consumer, "description.json"));
  await writeFile(join(consumer, "vite.config.ts"), `import { defineConfig } from "vite";
import { scry } from "scry-client/vite";

export default defineConfig({
  plugins: [scry({ input: "description.json", output: "src/scry.generated.ts" })]
});
`);
  await writeFile(join(consumer, "index.html"), `<!doctype html>
<html lang="en">
  <head><meta charset="utf-8" /><title>Consumer</title></head>
  <body><script type="module" src="/src/main.ts"></script></body>
</html>
`);
  await mkdir(join(consumer, "src"));
  await writeFile(join(consumer, "src", "main.ts"), `import { createScry, httpTransport } from "scry-client";
import { schema, type Sources } from "./scry.generated.ts";

const scry = createScry<Sources>(schema, { transport: httpTransport({ endpoint: "/api/query" }) });
document.body.textContent = JSON.stringify(scry.employee.select(_ => ({ name: _.name })).toRequest());
`);
  node([join(consumer, "node_modules", "vite", "bin", "vite.js"), "build", "--logLevel", "warn"], consumer);
  assert.match(await readFile(join(consumer, "src", "scry.generated.ts"), "utf8"), /^\/\/ Generated by scry-codegen\./);
  const assets = await readdir(join(consumer, "dist", "assets"));
  assert.ok(assets.some(_ => _.endsWith(".js")), "Vite built no script.");

  console.log(`The packed scry-client ${installed.version} installs, generates, type-checks, runs and builds.`);
} finally {
  if (values.keep === true) {
    console.log(`Kept ${consumer}`);
  } else {
    await rm(consumer, { recursive: true, force: true });
  }
}
