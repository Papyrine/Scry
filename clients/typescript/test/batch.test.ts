// A batch: queries collected, sent as one request, and each answered or refused on its own.

import { test } from "node:test";
import assert from "node:assert/strict";
import { inflateRawSync } from "node:zlib";
import { createBatch, createScry, eq, httpTransport, ScryRequestError } from "../src/index.ts";
import { schema, type Sources } from "./generated/test-model.ts";
import framings from "../../../src/Scry.Tests/TypeScript/framings.verified.json" with { type: "json" };

const endpoint = "https://scry.test/api/query";
const recorded = framings.find(_ => _.name === "A batch, one entry refused")!;

interface Seen {
  readonly method: string;
  readonly path: string;
  /** The batch as it was sent, out of the URL or the body. */
  readonly sent: string;
}

function client(respond: (seen: Seen) => Response) {
  const seen: Seen[] = [];
  const fetch = async (input: string | URL | Request, init?: RequestInit) => {
    const url = new URL(String(input));
    const query = url.searchParams.get("q");
    const sent = query === null ? String(init?.body) : inflateRawSync(Buffer.from(query, "base64url")).toString("utf8");
    const call = { method: init?.method ?? "GET", path: url.pathname, sent };
    seen.push(call);
    return respond(call);
  };
  const scry = createScry<Sources>(schema, { defaultProjection: "server", stamp: false, transport: httpTransport({ endpoint, fetch }) });
  return { scry, seen };
}

test("queries collected in a batch are sent as one request, each answered or refused on its own", async () => {
  const { scry, seen } = client(() => new Response(recorded.body, { headers: recorded.headers }));
  const batch = createBatch(scry);

  const rows = batch.add(_ => _.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toList());
  const refused = batch.add(_ => _.order.select(_ => ({ region: _.region })).toList());
  await batch.send();

  assert.deepEqual(await rows, [{ name: "Aaron" }, { name: "Alice" }, { name: "Carol" }]);
  await assert.rejects(refused, (error: unknown) => error instanceof ScryRequestError && error.code === "Validation" && error.status === 400);
  assert.equal(seen.length, 1);
  assert.equal(seen[0]!.method, "GET");
  assert.equal(seen[0]!.path, "/api/query/batch");
  assert.match(seen[0]!.sent, /^\{"version":1,"queries":\[\{"version":1,"root":"Employee",/);
});

test("an entry on no list of trusted queries is refused alone", async () => {
  const body = recorded.body!.replace('"code":"Validation"', '"code":"UnlistedQuery"');
  const { scry, seen } = client(() => new Response(body, { headers: recorded.headers }));
  const batch = createBatch(scry);

  const rows = batch.add(_ => _.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toList());
  const refused = batch.add(_ => _.order.select(_ => ({ region: _.region })).toList());
  await batch.send();

  assert.equal((await rows).length, 3);
  await assert.rejects(refused, (error: unknown) => error instanceof ScryRequestError && error.code === "UnlistedQuery" && error.status === 400);
  assert.equal(seen.length, 1);
});

// They travel in one URL, so what may not be in one keeps all of them out of it.
test("a batch with one query reading a sensitive member travels as a body", async () => {
  const { scry, seen } = client(() => new Response(recorded.body, { headers: recorded.headers }));
  const batch = createBatch(scry);

  batch.add(_ => _.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toList());
  batch.add(_ => _.employee.where(_ => eq(_.avatar, new Uint8Array([1, 2, 3]))).count());
  await batch.send();

  assert.deepEqual(seen.map(_ => _.method), ["POST"]);
});

// What is learned of URLs from one is learned for both: they are asked of one server, through one hop.
test("a batch whose URL is refused is asked again as a body, and nothing is asked as a URL after a 405", async () => {
  const { scry, seen } = client(_ => _.method === "GET" ? new Response("", { status: 405 }) : new Response(recorded.body, { headers: recorded.headers }));
  const send = async () => {
    const batch = createBatch(scry);
    const rows = batch.add(_ => _.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toList());
    batch.add(_ => _.order.select(_ => ({ region: _.region })).toList());
    await batch.send();
    return rows;
  };

  assert.equal((await send()).length, 3);
  assert.equal((await send()).length, 3);

  assert.deepEqual(seen.map(_ => _.method), ["GET", "POST", "POST"]);
  assert.equal(seen[1]!.sent, seen[0]!.sent);
});

test("a batch the server will only take as a body is asked again as one", async () => {
  const refusal = JSON.stringify({ error: "Send it in a body.", code: "Validation", requiresBody: true });
  const { scry, seen } = client(_ =>
    _.method === "GET"
      ? new Response(refusal, { status: 400, headers: { "Content-Type": "application/json", "Scry-Url-Limit": "4096" } })
      : new Response(recorded.body, { headers: recorded.headers }));
  const batch = createBatch(scry);

  const rows = batch.add(_ => _.employee.where(_ => _.active).orderBy(_ => _.name).select(_ => ({ name: _.name })).toList());
  batch.add(_ => _.order.select(_ => ({ region: _.region })).toList());
  await batch.send();

  assert.equal((await rows).length, 3);
  assert.deepEqual(seen.map(_ => _.method), ["GET", "POST"]);
});

test("a batch that fails to send fails every entry", async () => {
  const { scry } = client(() => new Response("", { status: 502 }));
  const batch = createBatch(scry);
  const count = batch.add(_ => _.employee.count());

  await assert.rejects(() => batch.send(), ScryRequestError);
  await assert.rejects(count, ScryRequestError);
});

test("a batch is used once, and an entry is one query's terminal", async () => {
  const { scry } = client(() => new Response(recorded.body, { headers: recorded.headers }));
  const batch = createBatch(scry);

  assert.throws(() => batch.add(() => Promise.resolve(1)), /one query ended by its terminal/);
  await batch.send();
  assert.throws(() => batch.add(_ => _.employee.count()), /has been sent/);
  await assert.rejects(() => batch.send(), /sent already/);
});
