// What the client makes of the wire version a server says it writes: in a header on every response, and
// in the body of an answer, where one newer than this client reads is refused.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createBatch, createCommands, createScry, httpTransport, schemaStatus, ScryRequestError, ScryWireError, type Transport } from "../src/index.ts";
import { schema, type Commands, type Sources } from "./generated/test-model.ts";
import { WireFormat } from "../src/wire.ts";

const endpoint = "https://scry.test/api/query";
const newer = WireFormat.Version + 1;
const json = { "Content-Type": "application/json" };

type Told = { readonly client: string; readonly server: string; readonly serverWireVersion: number };

// What a server on this client's model answers, naming the version given and written in another.
function answer(advertised: string | undefined, written: number = WireFormat.Version): Response {
  return new Response(JSON.stringify({ version: written, kind: "Scalar", payload: 3, stamp: schema.stamp }), { headers: said(advertised) });
}

function said(advertised: string | undefined): Record<string, string> {
  return {
    ...json,
    [WireFormat.SchemaStampHeader]: schema.stamp,
    [WireFormat.UrlLimitHeader]: "4096",
    ...(advertised === undefined ? {} : { [WireFormat.VersionHeader]: advertised })
  };
}

function client(respond: () => Response, transport: Transport = httpTransport({ endpoint, fetch: async () => respond() })) {
  const told: Told[] = [];
  const scry = createScry<Sources>(schema, { transport, retry: () => undefined, onSchemaStale: _ => told.push(_) });
  return { scry, told };
}

const behind: readonly Told[] = [{ client: schema.stamp, server: schema.stamp, serverWireVersion: newer }];

test("a server that names no version is taken to be on version 1", async () => {
  const { scry, told } = client(() => answer(undefined));

  assert.equal(await scry.employee.count(), 3);
  assert.deepEqual(schemaStatus(scry), { client: schema.stamp, server: schema.stamp, serverWireVersion: 1, stale: false });
  assert.deepEqual(told, []);
});

test("a server on this version is not drift", async () => {
  const { scry, told } = client(() => answer(String(WireFormat.Version)));

  await scry.employee.count();
  assert.equal(schemaStatus(scry).stale, false);
  assert.deepEqual(told, []);
});

test("a server on a newer version is told of once, though the model is the same and it still answers", async () => {
  const { scry, told } = client(() => answer(String(newer)));

  assert.equal(await scry.employee.count(), 3);
  assert.equal(await scry.employee.count(), 3);
  assert.deepEqual(told, behind);
  assert.deepEqual(schemaStatus(scry), { client: schema.stamp, server: schema.stamp, serverWireVersion: newer, stale: true });
});

test("a refusal says it too", async () => {
  const { scry, told } = client(() => new Response(JSON.stringify({ error: "Refused", code: "Validation" }), { status: 400, headers: said(String(newer)) }));

  await assert.rejects(() => scry.employee.count(), (error: unknown) => error instanceof ScryRequestError && error.serverWireVersion === newer);
  assert.deepEqual(told, behind);
});

test("an answer in a newer version is refused rather than misread, and told of first", async () => {
  const { scry, told } = client(() => answer(String(newer), newer));

  await assert.rejects(() => scry.employee.count(), (error: unknown) => error instanceof ScryWireError && /The server is newer than the client/.test(error.message));
  assert.deepEqual(told, behind);
});

test("a batch says it once for all its entries", async () => {
  const { scry, told } = client(() => new Response(
    JSON.stringify({ version: 1, results: [1, 2].map(_ => ({ response: { version: 1, kind: "Scalar", payload: _ } })), stamp: schema.stamp }),
    { headers: said(String(newer)) }));
  const batch = createBatch(scry);
  const counts = [batch.add(_ => _.employee.count()), batch.add(_ => _.order.count())];
  await batch.send();

  assert.deepEqual(await Promise.all(counts), [1, 2]);
  assert.deepEqual(told, behind);
  assert.equal(schemaStatus(scry).serverWireVersion, newer);
});

test("a stream opening in a newer version is refused before its first row", async () => {
  const lines = [`{"$scry":"begin","version":${newer},"stamp":"${schema.stamp}"}`, "{\"name\":\"Aaron\"}", "{\"$scry\":\"end\"}", ""];
  const { scry, told } = client(() => new Response(lines.join("\n"), { headers: { "Content-Type": "application/x-ndjson" } }));
  const read: unknown[] = [];

  await assert.rejects(
    async () => {
      for await (const row of scry.employee.select(_ => ({ name: _.name })).stream()) {
        read.push(row);
      }
    },
    ScryWireError);
  assert.deepEqual(read, []);
  assert.deepEqual(told, behind);
});

test("a live query answered in a newer version ends with that", async () => {
  const { scry, told } = client(() => answer(undefined), {
    query: () => Promise.reject(new Error("Not asked once.")),
    async *subscribe() {
      yield { event: "result", id: "a", data: JSON.stringify({ version: newer, kind: "Scalar", payload: 3, stamp: schema.stamp }) };
    }
  });

  await assert.rejects(
    async () => {
      for await (const _ of scry.employee.liveCount()) {
        assert.fail("An answer this client cannot read was yielded.");
      }
    },
    ScryWireError);
  assert.deepEqual(told, behind);
});

test("the capabilities say it, which a page reads before it asks anything else", async () => {
  const { scry, told } = client(() => new Response(JSON.stringify({ version: 1, commands: [], stamp: schema.stamp }), { headers: said(String(newer)) }));
  const commands = createCommands<Commands>(scry);
  try {
    await commands.ready;
    assert.deepEqual(told, behind);
  } finally {
    await commands.close();
  }
});

test("a version that is not one says nothing", async () => {
  for (const value of ["", "two", "0", "-3", "1.5"]) {
    const { scry, told } = client(() => answer(value));

    await scry.employee.count();
    assert.equal(schemaStatus(scry).serverWireVersion, 1, value);
    assert.deepEqual(told, [], value);
  }
});
