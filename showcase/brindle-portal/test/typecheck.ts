// What the compiler says of the portal's source once its model is generated from another
// description: the source is copied to a folder of its own in the temp folder, the model is generated
// there by the same command `npm run generate` runs, and the copy is type-checked under the portal's
// own settings. Nothing in the portal's folder is written.

import { execFile } from "node:child_process";
import { cp, mkdtemp, rm, symlink, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";

const portal = join(import.meta.dirname, "..");
const generator = join(portal, "node_modules", "scry-client", "src", "codegen", "cli.ts");
const compiler = join(portal, "node_modules", "typescript", "bin", "tsc");
const generated = "scry.generated.ts";

interface Ran {
  code: number;
  output: string;
}

function run(script: string, args: string[], directory: string): Promise<Ran> {
  return new Promise((resolve, reject) => {
    execFile(process.execPath, [script, ...args], { cwd: directory, maxBuffer: 64 * 1024 * 1024 }, (error, stdout, stderr) => {
      if (error !== null &&
          typeof error.code !== "number") {
        reject(error);
        return;
      }

      resolve({ code: error === null ? 0 : error.code as number, output: `${stdout}${stderr}` });
    });
  });
}

// A diagnostic's first line, as the compiler writes it with --pretty false:
// src/pages/claim.ts(12,5): error TS2339: Property 'X' does not exist on type 'Y'.
const diagnostic = /^(.+?)\((\d+),\d+\): error TS\d+: (.*)$/;

function read(output: string, directory: string): string[] {
  const found: string[] = [];
  const lines = output
    .replaceAll("\r\n", "\n")
    .split("\n")
    .filter(_ => _.trim() !== "");
  for (const line of lines) {
    // The lines under a diagnostic that spell out why, which say nothing of where.
    if (line.startsWith(" ")) {
      continue;
    }

    const match = diagnostic.exec(line);
    if (match === null) {
      // A failure of the compiler itself, or of its settings, is not a finding about the source.
      throw new Error(`The type-check said something that is not a diagnostic of a file:\n${output}`);
    }

    const file = match[1]!.replaceAll("\\", "/");
    const message = match[3]!
      .replaceAll(directory, "")
      .replaceAll(directory.replaceAll("\\", "/"), "");
    found.push(`${file}:${match[2]}: ${message}`);
  }

  return found.sort();
}

/**
 * Every type error in the portal's source against the model the description generates, each as
 * `file:line: message` with the file relative to the portal's folder, in order.
 */
export async function diagnostics(description: string): Promise<string[]> {
  const directory = await mkdtemp(join(tmpdir(), "brindle-portal-contract-"));
  try {
    const source = join(directory, "src");
    await cp(join(portal, "src"), source, {
      recursive: true,
      filter: _ => !_.endsWith(generated)
    });

    // Packages are found by walking up from the importing file, which from the temp folder reaches
    // none. A link to the portal's own makes every import resolve as it does there.
    await symlink(join(portal, "node_modules"), join(directory, "node_modules"), "junction");
    await writeFile(
      join(directory, "tsconfig.json"),
      JSON.stringify({ extends: join(portal, "tsconfig.json"), include: ["src"] }));

    const wrote = await run(generator, ["--input", description, "--output", join(source, generated)], directory);
    if (wrote.code !== 0) {
      throw new Error(`No model could be generated from ${description}:\n${wrote.output}`);
    }

    const checked = await run(compiler, ["-p", ".", "--pretty", "false"], directory);
    const found = read(checked.output, directory);
    if (checked.code !== 0 &&
        found.length === 0) {
      throw new Error(`The type-check failed and named no file:\n${checked.output}`);
    }

    return found;
  } finally {
    // The link is removed, not followed: the portal's packages are left where they are.
    await rm(directory, { recursive: true, force: true });
  }
}
