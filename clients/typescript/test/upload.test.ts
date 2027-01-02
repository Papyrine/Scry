// Files a command carries: the body they are sent in, read against the one the C# client writes, and
// what is refused before anything is sent, read against what the server answers.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createServer, type IncomingMessage } from "node:http";
import type { AddressInfo } from "node:net";
import { createCommands, createScry, httpTransport } from "../src/index.ts";
import type { CommandsOptions, ScrySchema, Transport, Upload } from "../src/index.ts";
import { schema, type Commands, type Sources } from "./generated/test-model.ts";
import recorded from "../../../src/Scry.Tests/TypeScript/commands.verified.json" with { type: "json" };

const endpoint = "https://scry.test/api/query";
const completed = "{\"version\":1,\"id\":\"00000000-0000-0000-0000-000000000010\",\"status\":\"Completed\"}";

function exchange(name: string) {
  const found = recorded.find(_ => _.name === name);
  if (found === undefined) {
    throw new Error(`No exchange is recorded as '${name}'.`);
  }

  return found;
}

interface Seen {
  readonly url: string;
  readonly headers: Record<string, string>;
  readonly body: string | Blob | undefined;
}

function client(respond: () => Response | Promise<Response>, options: CommandsOptions<Commands> = {}, described: ScrySchema = schema) {
  const seen: Seen[] = [];
  const fetch = async (input: string | URL | Request, init?: RequestInit) => {
    seen.push({
      url: String(input),
      headers: { ...(init?.headers as Record<string, string> | undefined) },
      body: init?.body as string | Blob | undefined
    });
    return respond();
  };
  const scry = createScry<Sources>(described, { stamp: false, transport: httpTransport({ endpoint, fetch }) });
  return { commands: createCommands<Commands>(scry, { retry: () => 0, ...options }), seen };
}

function accepted(): Response {
  return new Response(completed, { headers: { "Content-Type": "application/json" } });
}

function file(name: string, type: string, content: string | Uint8Array<ArrayBuffer> = "content"): File {
  return new File([content], name, { type });
}

const lease = file("lease.pdf", "application/pdf");

// The id and the boundary are what a client makes up, so a recorded request is compared with each put back.
async function normalized(sent: Seen, id: string): Promise<string> {
  const boundary = /^multipart\/mixed; boundary=(scry[0-9a-f]{32})$/.exec(sent.headers["Content-Type"] ?? "")?.[1];
  assert.notEqual(boundary, undefined, `The content type was '${sent.headers["Content-Type"]}'.`);
  return (await (sent.body as Blob).text())
    .replaceAll(boundary!, "{boundary}")
    .replace(/"id":"[0-9a-f-]{36}"/, `"id":"${id}"`);
}

test("a command carrying two files is framed as the C# client frames it", async () => {
  const { commands, seen } = client(accepted);

  const outcome = await commands.send.scanContract({
    scan: file("lease.pdf", "application/pdf", "%PDF-1.7\r\n--"),
    note: "Signed",
    contractId: 1,
    cover: { name: `cover ${String.fromCharCode(0xe9)}.txt`, content: new Blob(["Cover\r\n"], { type: "text/plain" }) }
  });

  assert.equal(outcome.status, "Completed");
  assert.equal(seen[0]!.url, `${endpoint}/command`);
  assert.equal(seen[0]!.headers["Accept"], "application/json, text/event-stream");
  assert.equal(
    await normalized(seen[0]!, "00000000-0000-0000-0000-000000000010"),
    exchange("A command carrying two files").requestBody);
});

test("a file's bytes arrive as they are, in a body whose length is said", async () => {
  const requests: { readonly headers: IncomingMessage["headers"]; readonly body: Buffer }[] = [];
  const server = createServer(async (request, response) => {
    const chunks: Buffer[] = [];
    for await (const chunk of request) {
      chunks.push(chunk as Buffer);
    }

    requests.push({ headers: request.headers, body: Buffer.concat(chunks) });
    response.writeHead(200, { "Content-Type": "application/json" }).end(completed);
  });
  await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve));
  try {
    const { port } = server.address() as AddressInfo;
    const scry = createScry<Sources>(schema, { stamp: false, transport: httpTransport({ endpoint: `http://127.0.0.1:${port}/api/query` }) });
    const commands = createCommands<Commands>(scry);
    const bytes = new Uint8Array(3_000_000).map((_, index) => (index * 31) % 251);

    const outcome = await commands.send.scanContract({ contractId: 1, note: "", scan: file("scan.png", "image/png", bytes) });

    assert.equal(outcome.status, "Completed");
    const { headers, body } = requests[0]!;
    assert.equal(headers["content-length"], String(body.length));
    const boundary = /boundary=(.+)$/.exec(headers["content-type"]!)![1]!;
    const start = body.indexOf("Scry-File: scan\r\n\r\n") + "Scry-File: scan\r\n\r\n".length;
    assert.ok(body.subarray(start, start + bytes.length).equals(Buffer.from(bytes)));
    assert.equal(body.subarray(start + bytes.length).toString(), `\r\n--${boundary}--\r\n`);
  } finally {
    await new Promise(resolve => server.close(resolve));
  }
});

test("a file that may be left out is, and one that may not cannot be null", async () => {
  const { commands, seen } = client(accepted);

  await commands.send.scanContract({ contractId: 1, note: "", scan: lease });
  await commands.send.scanContract({ contractId: 1, note: "", scan: lease, cover: null });

  for (const sent of seen) {
    assert.doesNotMatch(await normalized(sent, ""), /cover/);
  }

  await assert.rejects(() => commands.send.scanContract({ contractId: 1, note: "", scan: null } as never), /'scan'.*cannot be null/);
  assert.equal(seen.length, 2);
});

test("what is not a file is refused before it is sent", async () => {
  const { commands, seen } = client(accepted);

  for (const scan of ["lease.pdf", new Uint8Array(3), new Blob(["unnamed"]), { name: "lease.pdf" }, { name: "lease.pdf", content: "text" }, {}]) {
    await assert.rejects(() => commands.send.scanContract({ contractId: 1, note: "", scan } as never), /'scan' in the payload of 'ScanContract' is a File, or an object/);
  }

  assert.equal(seen.length, 0);
});

// The server's own answer to the same file, read through a client whose description names no types, and
// so sends it.
test("a file the server would not take is an outcome in the server's words, and nothing is sent", async () => {
  const { scanContract } = schema.commands;
  const unlimited: ScrySchema = {
    ...schema,
    commands: {
      ...schema.commands,
      scanContract: {
        ...scanContract,
        payload: { ...scanContract.payload, scan: { name: "Scan", shape: { kind: "file", maxBytes: 20_000_000, nullable: false } } }
      }
    }
  };
  const refusal = exchange("A command whose file is not of a type it takes");
  const asked = client(() => new Response(refusal.body, { status: refusal.status, headers: refusal.headers }), {}, unlimited);
  const payload = { contractId: 1, note: "", scan: file("lease.zip", "application/zip", "zip") };
  const theirs = await asked.commands.send.scanContract(payload);
  assert.equal(asked.seen.length, 1);

  const { commands, seen } = client(accepted);
  const ours = await commands.send.scanContract(payload);

  assert.equal(seen.length, 0);
  assert.equal(ours.status, "Failed");
  assert.deepEqual(
    ours.status === "Failed" && [ours.error, ours.errors],
    theirs.status === "Failed" && [theirs.error, theirs.errors]);
  assert.deepEqual(ours.status === "Failed" && ours.errors, [{ message: "The file 'Scan' has to be application/pdf or image/*.", member: "scan" }]);
  assert.equal(await ours.completion, ours);
  assert.deepEqual(commands.pending, []);
});

test("each file that would be refused has an error of its own", async () => {
  const { commands } = client(accepted);

  const outcome = await commands.send.scanContract({
    contractId: 1,
    note: "",
    scan: file("../lease.pdf", "application/pdf"),
    cover: file("cover.txt", "text/plain", new Uint8Array(100_001))
  });

  assert.equal(outcome.status, "Failed");
  assert.deepEqual(outcome.status === "Failed" && outcome.errors, [
    { message: "The file 'Cover' may be at most 100000 bytes.", member: "cover" },
    { message: "The name of the file 'Scan' is not one that can be taken. A name is at most 255 characters, and holds no slash and no control character.", member: "scan" }
  ]);
});

// CommandFileRulesTests' cases, so that a name is refused here exactly where the server refuses it.
test("a name is one segment that reads as it is", async () => {
  const taken = ["lease.pdf", "Lease (signed) \u2013 v2, final.pdf", "\u05d7\u05d5\u05d6\u05d4.pdf", "\ud83d\udcc4.pdf", "CON", "a:b", "n".repeat(255)];
  const refused = [
    "", "   ", ".", "..", "../lease.pdf", "..\\lease.pdf", "/etc/passwd", "C:\\lease.pdf", "lease.pdf\0.png",
    "lease.pdf\r\nScry-File: cover", "lease\u202efdp.exe", "lease\u2066.pdf", "lease\u2028.pdf", "lease\u0085.pdf",
    "lease\ud83d.pdf", "lease\udcc4.pdf", "n".repeat(256)
  ];

  assert.deepEqual(await Promise.all(taken.map(_ => isTaken({ name: _, content: new Blob(["x"], { type: "image/png" }) }))), taken.map(() => true));
  assert.deepEqual(await Promise.all(refused.map(_ => isTaken({ name: _, content: new Blob(["x"], { type: "image/png" }) }))), refused.map(() => false));
});

test("a content type is one the property takes, less what a browser writes after it", async () => {
  const taken = ["image/png", "IMAGE/PNG", "application/pdf", "image/svg+xml;charset=utf-8"];
  const refused = ["application/pdfx", "text/plain", "image/*", "image/", "/png", "image", "", "image/png/x", "imagex/png"];

  assert.deepEqual(await Promise.all(taken.map(_ => isTaken(file("lease", _)))), taken.map(() => true));
  assert.deepEqual(await Promise.all(refused.map(_ => isTaken(file("lease", _)))), refused.map(() => false));
});

async function isTaken(scan: Upload): Promise<boolean> {
  const { commands } = client(accepted);
  const outcome = await commands.send.scanContract({ contractId: 1, note: "", scan });
  return outcome.status === "Completed";
}

test("a file whose type a browser does not know is sent as bytes", async () => {
  const { commands, seen } = client(accepted);

  await commands.send.scanContract({ contractId: 1, note: "", scan: lease, cover: file("plan.dwg", "") });

  assert.match(await normalized(seen[0]!, ""), /"cover":\{"name":"plan\.dwg","contentType":"application\/octet-stream","length":7\}/);
});

test("a transport that carries no files refuses a command with one, and sends one without", async () => {
  const sent: string[] = [];
  const transport: Transport = {
    query: () => Promise.reject(new Error("Not asked.")),
    async *command(json) {
      sent.push(json);
      yield { text: completed };
    }
  };
  const commands = createCommands<Commands>(createScry<Sources>(schema, { stamp: false, transport }));

  await assert.rejects(() => commands.send.scanContract({ contractId: 1, note: "", scan: lease }), /'ScanContract' carries a file, which this client's transport does not send/);
  assert.equal(sent.length, 0);

  assert.equal((await commands.send.renameShift({ id: 1, name: "Night" })).status, "Completed");
  assert.equal(sent.length, 1);
});

test("a command still sending its file is called what its label makes of it", async () => {
  const { commands } = client(() => new Promise<Response>(() => {}), {
    wait: 0,
    labels: { scanContract: _ => `Scan ${_.scan.name} (${_.scan.contentType}, ${_.scan.length} bytes)${_.cover == null ? "" : ` and ${_.cover.name}`}` }
  });

  const outcome = await commands.send.scanContract({ contractId: 1, note: "", scan: lease });

  assert.equal(outcome.status, "Pending");
  assert.deepEqual(commands.pending.map(_ => _.label), ["Scan lease.pdf (application/pdf, 7 bytes)"]);
  await commands.close();
});
