// Builds the package npm publishes, into dist/: the client compiled to JavaScript with its type
// declarations, the two fixture modules it imports from the .NET tree copied in, and a package.json
// and readme of its own. The source tree stays as it is, run as TypeScript by the tests and the
// samples, and is never published itself: its package.json is private.
//
//   node scripts/build.ts                    the version src/Directory.Build.props names
//   node scripts/build.ts --version 1.2.3    another, as CI passes the tag's
//
// Node strips types from no file under node_modules, so a package of TypeScript source would not run
// from an install, nor would the Vite plugin, which Vite's config loading leaves to Node.

import { execFileSync } from "node:child_process";
import { cp, mkdir, readFile, readdir, rm, writeFile } from "node:fs/promises";
import { dirname, join, relative, sep } from "node:path";
import { parseArgs } from "node:util";

const root = join(import.meta.dirname, "..");
const repository = join(root, "..", "..");
const staging = join(root, ".build");
const output = join(root, "dist");

// The modules the client imports from src/Scry.Tests/TypeScript, which a published package cannot
// reach: copied into fixtures/ beside the code, and every import of them pointed there.
const fixtures = ["wire", "bcl-enums"] as const;
const fixtureImport = /(["'])(?:\.\.\/)+src\/Scry\.Tests\/TypeScript\/([a-z-]+)\.verified\.mts\1/g;

const { values } = parseArgs({ options: { version: { type: "string" } } });
const version = values.version ?? await versionOfTheNuGetPackages();
if (!/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(version)) {
  throw new Error(`"${version}" is not a version npm takes.`);
}

await rm(staging, { recursive: true, force: true });
await rm(output, { recursive: true, force: true });
await cp(join(root, "src"), join(staging, "src"), { recursive: true });
await mkdir(join(staging, "src", "fixtures"));
for (const fixture of fixtures) {
  const text = await readFile(join(repository, "src", "Scry.Tests", "TypeScript", `${fixture}.verified.mts`), "utf8");
  // Verify writes a byte-order mark.
  await writeFile(join(staging, "src", "fixtures", `${fixture}.mts`), text.replace(/^﻿/, ""));
}

const pointed = new Set<string>();
for (const file of await sources(join(staging, "src"))) {
  const text = await readFile(file, "utf8");
  const rewritten = text.replace(fixtureImport, (_, quote: string, name: string) => {
    if (!(fixtures as readonly string[]).includes(name)) {
      throw new Error(`${relative(staging, file)} imports ${name}.verified.mts, which the build does not copy in.`);
    }

    pointed.add(name);
    let path = relative(dirname(file), join(staging, "src", "fixtures", `${name}.mts`)).split(sep).join("/");
    if (!path.startsWith(".")) {
      path = `./${path}`;
    }

    return `${quote}${path}${quote}`;
  });
  if (/["'][^"']*Scry\.Tests\/[^"']*["']/.test(rewritten)) {
    throw new Error(`${relative(staging, file)} still reaches into the .NET tree.`);
  }

  await writeFile(file, rewritten);
}

for (const fixture of fixtures) {
  if (!pointed.has(fixture)) {
    throw new Error(`Nothing imports ${fixture}.verified.mts any more: take it out of the build.`);
  }
}

// The checks the source tree type-checks under, emitting JavaScript and declarations, with each
// relative import's .ts written as .js in what is emitted.
await writeFile(join(staging, "tsconfig.json"), JSON.stringify({
  compilerOptions: {
    target: "es2022",
    module: "nodenext",
    moduleResolution: "nodenext",
    types: ["node"],
    strict: true,
    exactOptionalPropertyTypes: true,
    noUncheckedIndexedAccess: true,
    noImplicitOverride: true,
    noImplicitReturns: true,
    noFallthroughCasesInSwitch: true,
    erasableSyntaxOnly: true,
    verbatimModuleSyntax: true,
    rewriteRelativeImportExtensions: true,
    declaration: true,
    rootDir: "src",
    outDir: "../dist",
    typeRoots: ["../node_modules/@types"]
  },
  include: ["src"]
}, null, 2));
execFileSync(process.execPath, [join(root, "node_modules", "typescript", "bin", "tsc"), "-p", staging], { stdio: "inherit" });
await rm(staging, { recursive: true, force: true });

const source = JSON.parse(await readFile(join(root, "package.json"), "utf8")) as Record<string, unknown>;
await writeFile(join(output, "package.json"), `${JSON.stringify({
  name: source["name"],
  version,
  description: source["description"],
  license: "MIT",
  type: "module",
  repository: { type: "git", url: "git+https://github.com/WebScry/Scry.git", directory: "clients/typescript" },
  homepage: "https://github.com/WebScry/Scry/blob/main/docs/typescript.md",
  bugs: "https://github.com/WebScry/Scry/issues",
  keywords: ["scry", "linq", "query", "ef-core", "typescript", "vite-plugin", "tanstack-query"],
  // 22.18 is the first 22 with import.meta.main, which scry-codegen's entry point runs under: on an
  // earlier one the bin would exit successfully having written nothing.
  engines: { node: ">=22.18" },
  exports: {
    ".": { types: "./index.d.ts", default: "./index.js" },
    "./tanstack": { types: "./tanstack.d.ts", default: "./tanstack.js" },
    "./vite": { types: "./vite.d.ts", default: "./vite.js" },
    "./package.json": "./package.json"
  },
  bin: { "scry-codegen": "./codegen/cli.js" },
  peerDependencies: source["peerDependencies"],
  peerDependenciesMeta: source["peerDependenciesMeta"]
}, null, 2)}\n`);

await writeFile(join(output, "readme.md"), `# scry-client

The TypeScript client for [Scry](https://github.com/WebScry/Scry): typed queries against models generated from a Scry server's description, sent as the requests the C# client sends, with streams, batches, live queries, commands, binary parts and attachments. It includes \`scry-codegen\`, which generates the models, a Vite plugin, \`scry-client/vite\`, which generates them as an app builds, and \`scry-client/tanstack\`, which gives any of these queries to TanStack Query.

\`\`\`bash
npm install scry-client
npx scry-codegen --input <description file or URL> --output src/scry.generated.ts
\`\`\`

[docs/typescript.md](https://github.com/WebScry/Scry/blob/main/docs/typescript.md) documents it.
`);

console.log(`Built scry-client ${version} into ${relative(process.cwd(), output) || "."}.`);

// Every TypeScript file under a folder.
async function sources(folder: string): Promise<string[]> {
  const files: string[] = [];
  for (const entry of await readdir(folder, { withFileTypes: true, recursive: true })) {
    if (entry.isFile() &&
        /\.m?ts$/.test(entry.name)) {
      files.push(join(entry.parentPath, entry.name));
    }
  }

  return files;
}

// The npm package moves with the NuGet packages: the version src/Directory.Build.props gives them,
// which a tag overrides in CI for both.
async function versionOfTheNuGetPackages(): Promise<string> {
  const props = await readFile(join(repository, "src", "Directory.Build.props"), "utf8");
  const found = /<Version>([^<]+)<\/Version>/.exec(props);
  if (found === null) {
    throw new Error("src/Directory.Build.props names no <Version>.");
  }

  return found[1]!;
}
