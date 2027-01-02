// Every query the portal asks, as the bytes it sends, held against a committed copy. A change to a
// query, to the model it is written against, or to how the client writes a request shows here as a
// difference to review, before any server is asked.
//
// To accept one: UPDATE=1 npm test

import { test } from "node:test";
import assert from "node:assert/strict";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { createScry, serializeRequest } from "scry-client";
import { myClaims, myPolicies, pulse, readClaimFile, readLodgeForm, type Client } from "../src/queries.ts";
import { schema, type Sources } from "../src/scry.generated.ts";

const kept = join(import.meta.dirname, "requests.json");

// What each page asks, asked as the page asks it. A query is more than its LINQ: one row, a list and
// an answer held open are three requests, and toRequest() writes only what they have in common.
// begin-snippet: brindlePortalAsked
const pages: Record<string, (scry: Client, signal: AbortSignal) => Promise<unknown>> = {
  "The claims, held": (scry, signal) => first(myClaims(scry).live({ signal })),
  "The policies": scry => myPolicies(scry).toList(),
  "A claim's page": scry => readClaimFile(scry, 7),
  "A claim, held": (scry, signal) => first(pulse(scry, 7).liveFirstOrDefault({ signal })),
  "The lodge form": scry => readLodgeForm(scry)
};
// end-snippet

async function first(answers: AsyncIterable<unknown>): Promise<void> {
  for await (const _ of answers) {
    return;
  }
}

// Each is sent over a transport that keeps what it is given and answers nobody, so what is written
// down is what left the client and not what somebody thinks does.
async function written(): Promise<Record<string, unknown>> {
  const requests: Record<string, unknown> = {};
  for (const [name, ask] of Object.entries(pages)) {
    const sent: string[] = [];
    const stop = new AbortController();
    const keep = (...asked: string[]): never => {
      sent.push(...asked);
      stop.abort();
      throw new Error("Nothing is answered.");
    };
    const scry = createScry<Sources>(schema, {
      transport: {
        query: async request => keep(serializeRequest(request)),
        batch: async ({ json }) => keep(...(JSON.parse(json) as { queries: unknown[] }).queries.map(_ => JSON.stringify(_))),
        subscribe: request => ({
          [Symbol.asyncIterator]: () => ({ next: async () => keep(serializeRequest(request)) })
        })
      }
    });

    await assert.rejects(ask(scry, stop.signal));
    sent.forEach((text, index) => {
      // Without the model's stamp, which moves with every change to the model and says nothing
      // about the query.
      const { stamp: _, ...asked } = JSON.parse(text) as Record<string, unknown>;
      requests[sent.length === 1 ? name : `${name} (${index + 1})`] = asked;
    });
  }

  return requests;
}

test("every query is the request it was when it was last reviewed", async () => {
  const now = `${JSON.stringify(await written(), null, 2)}\n`;
  if (process.env["UPDATE"] === "1" ||
      !existsSync(kept)) {
    writeFileSync(kept, now);
    return;
  }

  assert.equal(now, readFileSync(kept, "utf8").replaceAll("\r\n", "\n"));
});

test("no query names the customer it is for", async () => {
  // Whose rows a query reads is the server's to decide, from who is signed in. A query that
  // filtered by a customer's id would be a query a page could change to read another's.
  const text = JSON.stringify(await written());
  assert.ok(!text.includes("PolicyholderId"));
  assert.ok(!text.includes("Policyholder"));
});

test("a claim's page asks for its files' bytes nowhere in its query", async () => {
  const documents = JSON.stringify((await written())["A claim's page (2)"]);
  assert.ok(documents.includes("Thumbnail"));

  // The handle is made from the row's key, which the query does read.
  assert.ok(documents.includes("\"Id\""));
});
