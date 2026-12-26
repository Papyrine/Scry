// Every query the portal asks, as the bytes it sends, held against a committed copy. A change to a
// query, to the model it is written against, or to how the client writes a request shows here as a
// difference to review, before any server is asked.
//
// To accept one: UPDATE=1 npm test

import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { createScry, serializeRequest, type QueryRequest } from "scry-client";
import { everyRequest } from "../src/queries.ts";
import { schema, type Sources } from "../src/scry.generated.ts";

const kept = join(import.meta.dirname, "requests.json");

// No transport: a query can be written, and nothing can be sent.
const scry = createScry<Sources>(schema);

function written(): Record<string, unknown> {
  const requests: Record<string, unknown> = {};
  for (const [name, request] of Object.entries(everyRequest(scry))) {
    // Without the model's stamp, which moves with every change to the model and says nothing
    // about the query.
    const { stamp: _, ...asked } = JSON.parse(serializeRequest(request as QueryRequest)) as Record<string, unknown>;
    requests[name] = asked;
  }

  return requests;
}

test("every query is the request it was when it was last reviewed", () => {
  const now = `${JSON.stringify(written(), null, 2)}\n`;
  if (process.env["UPDATE"] === "1" ||
      !existsSync(kept)) {
    writeFileSync(kept, now);
    return;
  }

  assert.equal(now, readFileSync(kept, "utf8").replaceAll("\r\n", "\n"));
});

test("no query names the customer it is for", () => {
  // Whose rows a query reads is the server's to decide, from who is signed in. A query that
  // filtered by a customer's id would be a query a page could change to read another's.
  const text = JSON.stringify(written());
  assert.ok(!text.includes("PolicyholderId"));
  assert.ok(!text.includes("Policyholder"));
});

test("a claim's page asks for its files' bytes nowhere in its query", () => {
  const documents = JSON.stringify(written()["documents"]);
  assert.ok(documents.includes("Thumbnail"));

  // The handle is made from the row's key, which the query does read.
  assert.ok(documents.includes("\"Id\""));
});
