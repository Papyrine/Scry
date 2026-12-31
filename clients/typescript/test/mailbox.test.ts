// The command mailbox over HTTP: what the server keeps for a caller, read from the exchanges the .NET
// side recorded, and what these commands make of it: a command another of the caller's clients sent is
// listed, completed and acknowledged here, and one of their own is not told to them twice.

import { test } from "node:test";
import assert from "node:assert/strict";
import {
  createCommands,
  createScry,
  httpTransport,
  ScryNotServedError,
  ScryPermissionError
} from "../src/index.ts";
import type { CommandsOptions } from "../src/index.ts";
import { schema, type Commands, type Sources } from "./generated/test-model.ts";
import recorded from "../../../src/Scry.Tests/TypeScript/mailbox.verified.json" with { type: "json" };
import commandsRecorded from "../../../src/Scry.Tests/TypeScript/commands.verified.json" with { type: "json" };

const endpoint = "https://scry.test/api/query";
const first = "00000000-0000-0000-0000-000000000001";
const second = "00000000-0000-0000-0000-000000000002";

function exchange(name: string) {
  const found = recorded.find(_ => _.name === name);
  if (found === undefined) {
    throw new Error(`No exchange is recorded as '${name}'.`);
  }

  return found;
}

// A status that carries no body is given none, which is the only way a Response takes one.
function answer(name: string): Response {
  const recording = exchange(name);
  return new Response(recording.status === 204 ? null : recording.body, { status: recording.status, headers: recording.headers });
}

const held = exchange("The mailbox, then a command in it ending");
const [wholeEvent, landedEvent] = held.body.split("\n\n").map(_ => `${_}\n\n`) as [string, string];
const emptyEvent = exchange("The mailbox with nothing left in it").body;
const pendingReceipts = commandsRecorded.find(_ => _.name === "A command going pending, then its outcome")!.body.split("\n\n").map(_ => `${_}\n\n`);

interface Seen {
  readonly url: string;
  readonly method: string;
  readonly headers: Record<string, string>;
  readonly body: string | undefined;
  readonly signal: AbortSignal | undefined;
}

// An event stream the test writes to, which stays open until it is closed or its request is abandoned.
function stream(seen: Seen) {
  const encoder = new TextEncoder();
  let controller!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({
    start(_) {
      controller = _;
    }
  });
  seen.signal?.addEventListener("abort", () => {
    try {
      controller.error(seen.signal!.reason);
    } catch {
      // Already closed.
    }
  }, { once: true });
  return {
    response: new Response(body, { headers: { "Content-Type": "text/event-stream" } }),
    push: (text: string) => controller.enqueue(encoder.encode(text)),
    close: () => controller.close()
  };
}

function client(respond: (seen: Seen, index: number) => Response | Promise<Response>, options: CommandsOptions<Commands> = {}) {
  const seen: Seen[] = [];
  const fetch = async (input: string | URL | Request, init?: RequestInit) => {
    const request: Seen = {
      url: String(input),
      method: init?.method ?? "GET",
      headers: { ...(init?.headers as Record<string, string> | undefined) },
      body: init?.body as string | undefined,
      signal: init?.signal ?? undefined
    };
    seen.push(request);
    return respond(request, seen.length - 1);
  };
  const scry = createScry<Sources>(schema, { stamp: false, transport: httpTransport({ endpoint, fetch }) });
  const commands = createCommands<Commands>(scry, { retry: () => 0, ...options });
  return { commands, seen };
}

async function until(reached: () => boolean): Promise<void> {
  const started = Date.now();
  while (!reached()) {
    assert.ok(Date.now() - started < 5000, "Waited too long.");
    await new Promise(_ => setTimeout(_, 5));
  }
}

const acknowledgements = (seen: readonly Seen[]) => seen.filter(_ => _.url === `${endpoint}/command/mailbox/ack`).map(_ => JSON.parse(_.body!).ids as string[]);

test("the mailbox lists what another of the caller's clients sent, completes each as it lands, and acknowledges it", async () => {
  let mailbox!: ReturnType<typeof stream>;
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    mailbox = stream(request);
    mailbox.push(wholeEvent);
    return mailbox.response;
  });

  await commands.followMailbox();

  assert.equal(seen[0]!.url, `${endpoint}/command/mailbox`);
  assert.equal(seen[0]!.method, "GET");
  assert.equal(seen[0]!.headers["Accept"], "text/event-stream");
  const [pending, finished] = commands.pending;
  assert.deepEqual(
    { ...pending, completion: undefined },
    {
      command: "RenameShift",
      id: first,
      target: "Shift",
      keys: [1],
      label: "RenameShift · Shift 1",
      sent: new Date("2026-03-04T09:00:00Z"),
      finished: undefined,
      status: "Pending",
      error: undefined,
      completion: undefined,
      sentElsewhere: true
    });
  assert.equal(finished!.id, second);
  assert.equal(finished!.sentElsewhere, true);
  assert.equal((await finished!.completion).status, "Completed");

  mailbox.push(landedEvent);
  const outcome = await pending!.completion;

  assert.deepEqual({ status: outcome.status, command: outcome.command, id: outcome.id }, { status: "Completed", command: "RenameShift", id: first });
  await until(() => acknowledgements(seen).length === 2);
  assert.deepEqual(acknowledgements(seen), [[second], [first]]);
  assert.equal(commands.pending.find(_ => _.id === first)!.status, "Completed");
  await commands.close();
});

// The application names each kind of command from its payload: the payload this client sent, and the
// one the mailbox kept for a command sent from somewhere else.
test("a label names a pending command from its payload, sent here or elsewhere", async () => {
  const { commands } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    if (request.url.endsWith("/mailbox")) {
      const mailbox = stream(request);
      mailbox.push(wholeEvent);
      return mailbox.response;
    }

    const receipts = stream(request);
    receipts.push(pendingReceipts[0]!);
    return receipts.response;
  }, { wait: 0, labels: { renameShift: _ => `Rename shift ${_.id} to ${_.name}` } });
  await commands.followMailbox();

  const sent = await commands.send.renameShift({ id: 3, name: "Early" });

  assert.equal(sent.status, "Pending");
  assert.deepEqual(
    commands.pending.map(_ => [_.sentElsewhere, _.label]),
    [[true, "Rename shift 1 to Night"], [true, "Rename shift 2 to Late"], [false, "Rename shift 3 to Early"]]);
  await commands.close();
});

test("a label that throws leaves a command called by its name and row", async () => {
  const { commands } = client(request => {
    const mailbox = stream(request);
    mailbox.push(wholeEvent);
    return mailbox.response;
  }, {
    labels: {
      renameShift: () => {
        throw new Error("No label.");
      }
    }
  });

  await commands.followMailbox();

  assert.deepEqual(commands.pending.map(_ => _.label), ["RenameShift · Shift 1", "RenameShift · Shift 2"]);
  await commands.close();
});

// An older server's mailbox carries no payload to make a label from.
test("a mailbox entry with no payload is called by its name and row", async () => {
  const { commands } = client(request => {
    const mailbox = stream(request);
    mailbox.push(wholeEvent.replace(/"payload":\{[^}]*\},/g, ""));
    return mailbox.response;
  }, { labels: { renameShift: _ => `Rename shift ${_.id} to ${_.name}` } });

  await commands.followMailbox();

  assert.deepEqual(commands.pending.map(_ => _.label), ["RenameShift · Shift 1", "RenameShift · Shift 2"]);
  await commands.close();
});

test("an acknowledgement is written as the C# client writes it", async () => {
  const { commands, seen } = client(() => answer("Outcomes acknowledged"));

  await commands.acknowledge([first, second, first]);

  assert.equal(seen[0]!.url, `${endpoint}/command/mailbox/ack`);
  assert.equal(seen[0]!.method, "POST");
  assert.equal(seen[0]!.body, exchange("Outcomes acknowledged").requestBody);

  await commands.acknowledge([]);
  assert.equal(seen.length, 1);
});

test("with acknowledging off, nothing is acknowledged until the application says", async () => {
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    const mailbox = stream(request);
    mailbox.push(wholeEvent);
    mailbox.push(landedEvent);
    return mailbox.response;
  }, { acknowledgeOutcomes: false });

  await commands.followMailbox();
  await until(() => commands.pending.every(_ => _.status === "Completed"));

  assert.deepEqual(acknowledgements(seen), []);
  await commands.acknowledge([first]);
  assert.deepEqual(acknowledgements(seen), [[first]]);
  await commands.close();
});

test("following twice opens one connection", async () => {
  const { commands, seen } = client(request => {
    const mailbox = stream(request);
    mailbox.push(emptyEvent);
    return mailbox.response;
  });

  await Promise.all([commands.followMailbox(), commands.followMailbox()]);
  await commands.followMailbox();

  assert.equal(seen.length, 1);
  assert.deepEqual(commands.pending, []);
  await commands.close();
});

test("a mailbox whose connection ends is read again, whole", async () => {
  const { commands, seen } = client((request, index) => {
    const mailbox = stream(request);
    if (index === 0) {
      mailbox.push(wholeEvent);
      mailbox.close();
    } else {
      mailbox.push(emptyEvent);
    }

    return mailbox.response;
  }, { acknowledgeOutcomes: false });

  await commands.followMailbox();
  const listed = commands.pending.find(_ => _.id === first)!;
  const outcome = await listed.completion;

  // Gone from a whole mailbox: told to another client while this one was not connected to hear it.
  assert.equal(outcome.status, "Unknown");
  assert.equal(outcome.status === "Unknown" && outcome.error, "Its outcome was read by another of this caller's clients.");
  assert.equal(seen.length, 2);
  assert.equal(commands.pending.some(_ => _.id === first), false);
  await commands.close();
});

test("an outcome acknowledged by another client leaves the list", async () => {
  let mailbox!: ReturnType<typeof stream>;
  const { commands } = client(request => {
    mailbox = stream(request);
    mailbox.push(wholeEvent);
    return mailbox.response;
  }, { acknowledgeOutcomes: false });
  await commands.followMailbox();
  const listed = commands.pending.find(_ => _.id === first)!;

  mailbox.push(`event: result\ndata: {"version":1,"entries":[{"id":"${first}","command":"RenameShift","accepted":"2026-03-04T09:00:00+00:00","acknowledged":true}]}\n\n`);

  assert.equal((await listed.completion).status, "Unknown");
  assert.equal(commands.pending.some(_ => _.id === first), false);
  await commands.close();
});

test("closing stops following the mailbox, and what it listed ends unknown", async () => {
  const { commands, seen } = client(request => {
    const mailbox = stream(request);
    mailbox.push(wholeEvent);
    return mailbox.response;
  }, { acknowledgeOutcomes: false });
  await commands.followMailbox();
  const listed = commands.pending.find(_ => _.id === first)!;

  await commands.close();

  assert.equal((await listed.completion).status, "Unknown");
  assert.equal(seen[0]!.signal!.aborted, true);
  await assert.rejects(() => commands.followMailbox(), /closed/);
});

test("a caller with no name is refused a mailbox, and may ask again", async () => {
  const { commands, seen } = client(() => answer("The mailbox asked for by a caller with no name"));

  await assert.rejects(() => commands.followMailbox(), (error: unknown) => error instanceof ScryPermissionError && /belongs to a caller/.test(error.message));
  await assert.rejects(() => commands.followMailbox(), ScryPermissionError);

  assert.equal(seen.length, 2);
  await commands.close();
});

test("a server that keeps no mailbox says so", async () => {
  const { commands } = client(() => new Response("", { status: 404 }));

  await assert.rejects(() => commands.followMailbox(), ScryNotServedError);
  await assert.rejects(() => commands.acknowledge([first]), ScryNotServedError);
  await commands.close();
});

test("a command these commands sent is not listed from the mailbox too, and is acknowledged once it lands", async () => {
  let mailbox!: ReturnType<typeof stream>;
  let land!: (rest: string) => void;
  const landing = new Promise<string>(resolve => {
    land = resolve;
  });
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    if (request.url.endsWith("/mailbox")) {
      mailbox = stream(request);
      mailbox.push(emptyEvent);
      return mailbox.response;
    }

    const receipts = stream(request);
    receipts.push(pendingReceipts[0]!);
    void landing.then(rest => {
      receipts.push(rest);
      receipts.close();
    });
    return receipts.response;
  }, { wait: 0 });
  await commands.followMailbox();

  const sent = await commands.send.renameShift({ id: 1, name: "Night" });
  assert.equal(sent.status, "Pending");

  // The mailbox says so too, as it says to every client of the caller.
  mailbox.push(wholeEvent.replaceAll(first, sent.id));
  await until(() => commands.pending.length === 2);
  assert.deepEqual(commands.pending.map(_ => [_.id, _.sentElsewhere]), [[sent.id, false], [second, true]]);

  land(pendingReceipts[1]!);
  const outcome = await sent.completion;

  assert.equal(outcome.status, "Completed");
  await until(() => acknowledgements(seen).some(_ => _.includes(sent.id)));
  assert.equal(commands.pending.filter(_ => _.id === sent.id).length, 1);
  await commands.close();
});

// The server may keep a command whose first answer is its outcome, and waits for its sender to say so
// before it tells the caller's other clients.
test("a command answered with its outcome at once is acknowledged too, where the server keeps a mailbox", async () => {
  const atOnce = commandsRecorded.find(_ => _.name === "A command answered at once, with its result")!;
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    if (request.url.endsWith("/mailbox")) {
      const mailbox = stream(request);
      mailbox.push(emptyEvent);
      return mailbox.response;
    }

    return new Response(atOnce.body, { status: atOnce.status, headers: atOnce.headers });
  });
  await commands.followMailbox();

  const sent = await commands.send.createShift({ day: "2026-03-04", name: "Late", perks: [] });

  assert.equal(sent.status, "Completed");
  await until(() => acknowledgements(seen).some(_ => _.includes(sent.id)));
  await commands.close();
});

test("a command lost track of ends as the mailbox said it did", async () => {
  let mailbox!: ReturnType<typeof stream>;
  let receipts!: ReturnType<typeof stream>;
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/ack")) {
      return answer("Outcomes acknowledged");
    }

    if (request.url.endsWith("/mailbox")) {
      mailbox = stream(request);
      mailbox.push(emptyEvent);
      return mailbox.response;
    }

    receipts = stream(request);
    receipts.push(pendingReceipts[0]!);
    return receipts.response;
  }, { wait: 0, retry: () => undefined });
  await commands.followMailbox();

  const sent = await commands.send.renameShift({ id: 1, name: "Night" });
  assert.equal(sent.status, "Pending");

  // The mailbox says how it ended, and its own connection then ends with nothing more said and
  // nobody to ask again.
  mailbox.push(wholeEvent.replaceAll(first, sent.id));
  await until(() => commands.pending.length === 2);
  mailbox.push(landedEvent.replaceAll(first, sent.id));
  await new Promise(_ => setTimeout(_, 50));
  receipts.close();
  const outcome = await sent.completion;

  assert.equal(outcome.status, "Completed");
  await until(() => acknowledgements(seen).some(_ => _.includes(sent.id)));
  assert.equal(commands.pending.filter(_ => _.id === sent.id && _.sentElsewhere).length, 0);
  await commands.close();
});

test("a command whose answer was cut is asked for by its id, where the server keeps a mailbox", async () => {
  const { commands, seen } = client(request => {
    if (request.url.endsWith("/capabilities")) {
      return answer("What a caller the server keeps a mailbox for may send");
    }

    if (request.method === "POST") {
      throw new TypeError("fetch failed");
    }

    const again = commandsRecorded.find(_ => _.name === "A command asked for again by its id")!;
    return new Response(again.body, { status: again.status, headers: again.headers });
  });
  await commands.ready;

  const outcome = await commands.send.renameShift({ id: 1, name: "Night" });

  assert.equal(outcome.status, "Completed");
  assert.equal(seen[2]!.url, `${endpoint}/command/${outcome.id}`);
  await commands.close();
});

test("a command whose answer was cut is not asked for where no mailbox is known of", async () => {
  const { commands, seen } = client(() => {
    throw new TypeError("fetch failed");
  });

  await assert.rejects(() => commands.send.renameShift({ id: 1, name: "Night" }), TypeError);

  assert.equal(seen.length, 1);
  await commands.close();
});
