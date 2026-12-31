// What each released contract does to the portal's source. The model is generated from every
// release kept in showcase/contracts, the portal's real source is type-checked against each in turn,
// and what the compiler says is held against a committed copy. The release the portal is written
// against has nothing said of it; one that renamed or removed a member lists every line that read it,
// which is the work of moving the portal on to that release, found before a customer finds it.
//
// To accept one: UPDATE=1 npm test

import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { diagnostics } from "./typecheck.ts";

const kept = join(import.meta.dirname, "contract.json");
const contracts = join(import.meta.dirname, "..", "..", "contracts");

function releases(): string[] {
  return readdirSync(contracts)
    .filter(_ => /^v\d+$/.test(_) && existsSync(join(contracts, _, "description.json")))
    .sort((left, right) => Number(left.slice(1)) - Number(right.slice(1)));
}

test("every released contract breaks the portal's source where it did when last reviewed", async () => {
  const names = releases();
  assert.ok(names.length > 0, `No released contract was found in ${contracts}.`);

  // At once: each is a generator and a compiler in processes of their own.
  const found = await Promise.all(names.map(_ => diagnostics(join(contracts, _, "description.json"))));
  const said: Record<string, string[]> = {};
  names.forEach((name, index) => said[name] = found[index]!);

  const now = `${JSON.stringify(said, null, 2)}\n`;
  if (process.env["UPDATE"] === "1" ||
      !existsSync(kept)) {
    writeFileSync(kept, now);
    return;
  }

  assert.equal(now, readFileSync(kept, "utf8").replaceAll("\r\n", "\n"));
});
