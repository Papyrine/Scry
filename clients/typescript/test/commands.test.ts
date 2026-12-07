// Commands over HTTP: what is sent, read against what the C# client sends, and what becomes of each
// answer the server gives, read from the exchanges the .NET side recorded.

import { test } from "node:test";
import assert from "node:assert/strict";
import {
  createCommands,
  createScry,
  httpTransport,
  resultOf,
  ScryCommandFailedError,
  ScryNotServedError,
  ScryPermissionError,
  ScryRequestError
} from "../src/index.ts";
import type { CommandsOptions } from "../src/index.ts";
import { writePayload } from "../src/commands/payload.ts";
import { Scope } from "../src/query/expression.ts";
import { schema, type Commands, type Sources } from "./generated/test-model.ts";
import recorded from "../../../src/Scry.Tests/TypeScript/commands.verified.json" with { type: "json" };

const endpoint = "https://scry.test/api/query";
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

function exchange(name: string) {
  const found = recorded.find(_ => _.name === name);
  if (found === undefined) {
    throw new Error(`No exchange is recorded as '${name}'.`);
  }

  return found;
}

function answer(name: string): Response {
  const recording = exchange(name);
  return new Response(recording.body, { status: recording.status, headers: recording.headers });
}

const pendingEvent = exchange("A command going pending, then its outcome").body.split("\n\n")[0] + "\n\n";
const outcomeEvent = exchange("A command going pending, then its outcome").body.split("\n\n")[1] + "\n\n";
const events = { "Content-Type": "text/event-stream" };

// An event stream that sends the pending receipt, then whatever `rest` settles with: more of the
// stream, or nothing, which cuts it there.
function held(rest: Promise<string | undefined>): Response {
  const encoder = new TextEncoder();
  const body = new ReadableStream<Uint8Array>({
    async start(controller) {
      controller.enqueue(encoder.encode(pendingEvent));
      const more = await rest;
      if (more !== undefined) {
        controller.enqueue(encoder.encode(more));
      }

      controller.close();
    }
  });
  return new Response(body, { headers: events });
}

interface Seen {
  readonly url: string;
  readonly method: string;
  readonly headers: Record<string, string>;
  readonly body: string | undefined;
}

function client(respond: (seen: Seen, index: number) => Response | Promise<Response>, options: CommandsOptions = {}) {
  const seen: Seen[] = [];
  const fetch = async (input: string | URL | Request, init?: RequestInit) => {
    const request: Seen = {
      url: String(input),
      method: init?.method ?? "GET",
      headers: { ...(init?.headers as Record<string, string> | undefined) },
      body: init?.body as string | undefined
    };
    seen.push(request);
    return respond(request, seen.length - 1);
  };
  const scry = createScry<Sources>(schema, { stamp: false, transport: httpTransport({ endpoint, fetch }) });
  const commands = createCommands<Commands>(scry, { retry: () => 0, ...options });
  return { commands, seen };
}

// The id is the one thing a client makes up, so a recorded request is compared with its id put back.
function withId(body: string | undefined, id: number): string {
  return (body ?? "").replace(/"id":"[0-9a-f-]{36}"/, `"id":"00000000-0000-0000-0000-${String(id).padStart(12, "0")}"`);
}

const shift = { day: "2026-03-04", name: `Late <shift> & "night" ${String.fromCharCode(0xe9)}`, perks: [["Parking", "Gym"] as const, "None" as const] };

test("a command is sent as the C# client sends it, its payload as the server binds it", async () => {
  const { commands, seen } = client(() => answer("A command answered at once, with its result"));

  await commands.send.createShift(shift);

  const sent = seen[0]!;
  assert.equal(sent.url, `${endpoint}/command`);
  assert.equal(sent.method, "POST");
  assert.equal(sent.headers["Accept"], "application/json, text/event-stream");
  assert.equal(withId(sent.body, 1), exchange("A command answered at once, with its result").requestBody);
});

test("a command decided at once is its outcome, its result read as the model says", async () => {
  const { commands } = client(() => answer("A command answered at once, with its result"));

  const outcome = await commands.send.createShift(shift);

  assert.equal(outcome.status, "Completed");
  assert.equal(outcome.command, "CreateShift");
  assert.match(outcome.id, uuid);
  assert.deepEqual(resultOf(outcome), { id: 7 });
  assert.equal(await outcome.completion, outcome);
  assert.deepEqual(commands.pending, []);
});

test("a command the handler failed is an outcome carrying the reason the server showed", async () => {
  const { commands } = client(() => answer("A command that failed"));

  const outcome = await commands.send.renameShift({ id: 1, name: "Night" });

  assert.equal(outcome.status, "Failed");
  assert.equal(outcome.status === "Failed" && outcome.error, "The rota is locked this week.");
  assert.throws(() => resultOf(outcome), (error: unknown) => error instanceof ScryCommandFailedError && error.outcome === outcome);
  assert.deepEqual(outcome.status === "Failed" && outcome.errors, []);
});

test("a command that failed saying what was wrong carries each error, by the member this client writes", async () => {
  const { commands } = client(() => answer("A command that failed, saying what was wrong"));

  const outcome = await commands.send.createShift({ day: "2026-03-04", name: "Evening", perks: ["Gym", "None"] });

  assert.equal(outcome.status, "Failed");
  assert.equal(outcome.status === "Failed" && outcome.error, "Not booked.");
  assert.deepEqual(outcome.status === "Failed" && outcome.errors, [
    { message: "'None' cannot be listed beside other perks.", member: "perks", index: 1 },
    { message: "That name is kept for the night roster.", member: "name" },
    { message: "Shifts are booked through the rota this week." }
  ]);
});

test("a payload breaking the command's own rules is a failed outcome carrying its errors, not a refusal", async () => {
  const { commands } = client(() => answer("A command whose payload breaks its rules"));

  const outcome = await commands.send.createShift({ day: "2026-03-04", name: "", perks: [] });

  assert.equal(outcome.status, "Failed");
  assert.match(outcome.status === "Failed" ? outcome.error : "", /^The payload of command 'CreateShift' is not valid: /);
  assert.deepEqual(outcome.status === "Failed" && outcome.errors, [
    { message: "The field Name must be a string with a minimum length of 1 and a maximum length of 40.", member: "name" }
  ]);
});

test("a command the server would not accept throws, as a refused query does", async () => {
  const { commands } = client(() => answer("A command refused"));

  await assert.rejects(
    () => commands.send.createShift(shift),
    (error: unknown) => error instanceof ScryRequestError && error.code === "Validation" && error.status === 400 && /colour/.test(error.message));
});

test("a target gone by the time the command arrived is a race lost, not a refusal", async () => {
  const { commands } = client(() => answer("A command whose target is not there"));

  const outcome = await commands.send.sealContract({ contractId: 999 });

  assert.deepEqual({ status: outcome.status, error: outcome.status === "Failed" && outcome.error }, { status: "Failed", error: "The command's target was not found." });
});

test("a row its policy refuses with a reason is a race lost too, the outcome carrying the reason", async () => {
  const { commands } = client(() => answer("A command its policy refuses against the row, with why"));

  const outcome = await commands.send.closeShift({ id: 2 });

  assert.deepEqual({ status: outcome.status, error: outcome.status === "Failed" && outcome.error }, { status: "Failed", error: "It runs past midnight." });
});

test("a command answered pending and then decided within the wait is its outcome", async () => {
  const { commands } = client(() => answer("A command going pending, then its outcome"));

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });

  assert.equal(outcome.status, "Completed");
  assert.deepEqual(commands.pending, []);
});

test("one still running when the wait runs out is pending, listed until its outcome lands", async () => {
  let release!: (more: string | undefined) => void;
  const { commands } = client(() => held(new Promise(resolve => release = resolve)), { wait: 0, completedLinger: 0 });
  let told = 0;
  commands.onPendingChanged(() => told++);

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });

  assert.equal(outcome.status, "Pending");
  assert.deepEqual(commands.pending.map(_ => ({ command: _.command, target: _.target, keys: _.keys, status: _.status })), [{ command: "RenameShift", target: "Shift", keys: [1], status: "Pending" }]);

  release(outcomeEvent);
  const final = await outcome.completion;

  assert.equal(final.status, "Completed");
  assert.equal(final.id, outcome.id);
  assert.deepEqual(commands.pending, []);
  assert.equal(told, 3);
});

test("one whose connection is cut is asked for again by its id", async () => {
  const { commands, seen } = client((_, index) => {
    if (index === 0) {
      return held(Promise.resolve(undefined));
    }

    return answer("A command asked for again by its id");
  }, { wait: Infinity });

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });

  assert.equal(outcome.status, "Completed");
  assert.equal(seen[1]!.method, "GET");
  assert.equal(seen[1]!.url, `${endpoint}/command/${outcome.id}`);
});

test("one whose stream fails for the moment is asked for again", async () => {
  const failure = `event: error\ndata: {"error":"Command dispatch failed.","code":"ExecutionFailed"}\n\n`;
  const { commands, seen } = client((_, index) => {
    if (index === 0) {
      return held(Promise.resolve(failure));
    }

    return answer("A command asked for again by its id");
  }, { wait: Infinity });

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });

  assert.equal(outcome.status, "Completed");
  assert.equal(seen.length, 2);
});

test("one the server no longer holds when asked again is unknown, and stays listed until cleared", async () => {
  let release!: (more: string | undefined) => void;
  const { commands } = client((_, index) => {
    if (index === 0) {
      return held(new Promise(resolve => release = resolve));
    }

    return answer("An id nobody sent");
  }, { wait: 0 });

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });
  release(undefined);
  const final = await outcome.completion;

  assert.equal(final.status, "Unknown");
  assert.match(final.status === "Unknown" ? final.error : "", /no longer holds/);
  assert.deepEqual(commands.pending.map(_ => _.status), ["Unknown"]);
  commands.clearFinished();
  assert.deepEqual(commands.pending, []);
});

test("one the server will not answer for when asked again is unknown, saying why", async () => {
  const { commands } = client((_, index) => {
    if (index === 0) {
      return held(Promise.resolve(undefined));
    }

    return new Response("<html>Sign in</html>", { status: 401, headers: { "Content-Type": "text/html" } });
  }, { wait: Infinity });

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });

  assert.equal(outcome.status, "Unknown");
  assert.match(outcome.status === "Unknown" ? outcome.error : "", /\(answered 401\)\. It may have run\./);
});

test("closing stops following, and each command followed ends unknown", async () => {
  const { commands } = client(() => held(new Promise(() => {})), { wait: 0 });

  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });
  await commands.close();
  const final = await outcome.completion;

  assert.equal(final.status, "Unknown");
  await assert.rejects(() => commands.send.renameShift({ id: 1, name: "Again" }), /closed/);
});

// A send whose answer the test decides when to give, and the signal it was sent with, aborted once the
// request is out: the server accepts a command before it answers, so aborting stops only the waiting.
async function abortedBeforeTheAnswer() {
  let respond: ((response: Response) => void) | undefined;
  const { commands, seen } = client(() => new Promise<Response>(resolve => respond = resolve), { completedLinger: 0 });
  const controller = new AbortController();
  const sending = commands.send.renameShift({ id: 1, name: "Slow" }, { signal: controller.signal });
  while (respond === undefined) {
    await new Promise(resolve => setTimeout(resolve, 1));
  }

  controller.abort(new Error("Stopped waiting."));
  await assert.rejects(sending, /Stopped waiting\./);
  return { commands, seen, respond };
}

test("a send aborted before the server answers still reads the answer, and lists the command until its outcome lands", async () => {
  const { commands, respond } = await abortedBeforeTheAnswer();

  assert.deepEqual(commands.pending.map(_ => _.status), ["Pending"]);
  const listed = commands.pending[0]!;
  respond(answer("A command going pending, then its outcome"));
  const final = await listed.completion;

  assert.equal(final.status, "Completed");
  assert.deepEqual(commands.pending, []);
});

test("a refusal that arrives after the send was aborted ends the listed command failed, with the server's reason", async () => {
  const { commands, respond } = await abortedBeforeTheAnswer();

  const listed = commands.pending[0]!;
  respond(answer("A command refused"));
  const final = await listed.completion;

  assert.equal(final.status, "Failed");
  assert.match(final.status === "Failed" ? final.error : "", /colour/);
  assert.deepEqual(commands.pending.map(_ => _.status), ["Failed"]);
});

test("a connection cut before any answer, after the send was aborted, leaves it unknown whether it was accepted", async () => {
  const { commands, respond } = await abortedBeforeTheAnswer();

  const listed = commands.pending[0]!;
  respond(new Response("", { headers: events }));
  const final = await listed.completion;

  assert.deepEqual(
    { status: final.status, error: final.status === "Unknown" && final.error },
    { status: "Unknown", error: "The command's connection ended before the server answered it, so whether it was accepted is unknown." });
});

// A server handling a command in its request answers nothing until the handler returns. The wait is
// counted from the send, so the sender is not held past it for that.
async function unansweredWithinTheWait() {
  let respond: ((response: Response) => void) | undefined;
  const { commands, seen } = client(() => new Promise<Response>(resolve => respond = resolve), { wait: 0, completedLinger: 0 });
  const outcome = await commands.send.renameShift({ id: 1, name: "Slow" });
  while (respond === undefined) {
    await new Promise(resolve => setTimeout(resolve, 1));
  }

  return { commands, seen, outcome, respond };
}

test("one the server has not answered when the wait runs out is pending, and its first answer is its outcome", async () => {
  const { commands, seen, outcome, respond } = await unansweredWithinTheWait();

  assert.equal(outcome.status, "Pending");
  assert.deepEqual(commands.pending.map(_ => _.status), ["Pending"]);
  respond(answer("A command that failed"));
  const final = await outcome.completion;

  assert.equal(final.status, "Failed");
  assert.equal(final.status === "Failed" ? final.error : "", "The rota is locked this week.");
  assert.equal(seen.length, 1);
});

test("a refusal that arrives after the wait ran out ends the pending command failed, with the server's reason", async () => {
  const { outcome, respond } = await unansweredWithinTheWait();

  respond(answer("A command refused"));
  const final = await outcome.completion;

  assert.equal(final.status, "Failed");
  assert.match(final.status === "Failed" ? final.error : "", /colour/);
});

test("a wait that never runs out is held until the server answers", async () => {
  let respond: ((response: Response) => void) | undefined;
  const { commands } = client(() => new Promise<Response>(resolve => respond = resolve), { wait: Infinity });
  let settled = false;
  const sending = commands.send.renameShift({ id: 1, name: "Slow" }).finally(() => settled = true);
  while (respond === undefined) {
    await new Promise(resolve => setTimeout(resolve, 1));
  }

  await new Promise(resolve => setTimeout(resolve, 20));
  assert.equal(settled, false);
  respond(answer("A command that failed"));

  assert.equal((await sending).status, "Failed");
  assert.deepEqual(commands.pending, []);
});

test("a send whose signal has already aborted sends nothing", async () => {
  const { commands, seen } = client(() => answer("A command going pending, then its outcome"));

  await assert.rejects(() => commands.send.renameShift({ id: 1, name: "Slow" }, { signal: AbortSignal.abort(new Error("Stopped.")) }), /Stopped\./);

  assert.equal(seen.length, 0);
  assert.deepEqual(commands.pending, []);
});

test("a server not serving commands says so", async () => {
  const { commands } = client(() => new Response("", { status: 404 }));

  await assert.rejects(() => commands.send.renameShift({ id: 1, name: "Night" }), ScryNotServedError);
});

test("what a caller may send is false until the server has said, then what it said", async () => {
  const { commands, seen } = client(() => answer("What a caller may send"));
  let told = 0;
  commands.onCapabilitiesChanged(() => told++);

  assert.equal(commands.can("createShift"), false);
  await commands.ready;

  assert.equal(seen[0]!.url, `${endpoint}/capabilities`);
  assert.deepEqual([commands.can("createShift"), commands.can("renameShift"), commands.can("sealContract")], [true, true, true]);
  assert.equal(told, 1);
  await commands.refreshCapabilities();
  assert.equal(told, 1);
});

test("why not is read with what may be sent: the policy's reason, the server's default, or nothing", async () => {
  const { commands } = client(() => answer("What a caller the policies refuse may send, and why not"));

  assert.equal(commands.whyNot("closeShift"), undefined);
  await commands.ready;

  assert.deepEqual(
    [commands.whyNot("closeShift"), commands.whyNot("sealContract"), commands.whyNot("renameShift")],
    ["Shifts are closed by the rota today.", "Not permitted.", undefined]);
  assert.deepEqual([commands.can("closeShift"), commands.can("renameShift")], [false, true]);
});

test("a capability is read as a command is, by its own name, and has nothing to send", async () => {
  const { commands } = client(() => answer("What a caller may send"));

  await commands.ready;

  assert.deepEqual([commands.can("pin"), commands.can("viewArchive")], [false, false]);
  assert.deepEqual(
    [commands.whyNot("pin"), commands.whyNot("viewArchive")],
    ["Only an archivist may pin a board.", "Only an archivist may view the archive."]);
  assert.equal("pin" in commands.send, false);
});

test("a change in why not alone is a change in what may be sent", async () => {
  let shut = false;
  const { commands } = client(() => answer(shut ? "What a caller the policies refuse may send, and why not" : "What a caller may send"));
  let told = 0;
  commands.onCapabilitiesChanged(() => told++);
  await commands.ready;

  shut = true;
  await commands.refreshCapabilities();

  assert.equal(told, 2);
  assert.equal(commands.whyNot("sealContract"), "Not permitted.");
});

test("a server with commands off allows nothing", async () => {
  const { commands } = client(() => new Response("", { status: 404 }));

  await commands.ready;

  assert.equal(commands.can("createShift"), false);
});

test("a denial throws, and asks again what the caller may send", async () => {
  const { commands, seen } = client(request => {
    if (request.method === "POST") {
      return new Response(JSON.stringify({ error: "Not permitted.", code: "Forbidden" }), { status: 403, headers: { "Content-Type": "application/json" } });
    }

    return answer("What a caller may send");
  });

  await assert.rejects(() => commands.send.sealContract({ contractId: 1 }), ScryPermissionError);
  await new Promise(resolve => setImmediate(resolve));

  assert.deepEqual(seen.map(_ => _.url), [`${endpoint}/command`, `${endpoint}/capabilities`]);
});

test("a server gone read-only is a failed outcome carrying why, and asks again what the caller may send", async () => {
  const { commands, seen } = client(request => answer(request.method === "POST"
    ? "A command sent while the server is read-only"
    : "What a caller may send while the server is read-only"));
  let told = 0;
  commands.onCapabilitiesChanged(() => told++);

  const outcome = await commands.send.createShift({ day: "2026-03-04", name: "Night", perks: [] });
  await new Promise(resolve => setImmediate(resolve));

  assert.deepEqual({ status: outcome.status, error: outcome.status === "Failed" && outcome.error }, { status: "Failed", error: "The rota is frozen while it is published." });
  assert.deepEqual(seen.map(_ => _.url), [`${endpoint}/command`, `${endpoint}/capabilities`]);
  assert.equal(told, 1);
  assert.equal(commands.readOnly, "The rota is frozen while it is published.");
});

test("why the server takes no commands is read with what may be sent, and every command it stops says the same", async () => {
  let frozen = true;
  const { commands } = client(() => answer(frozen ? "What a caller may send while the server is read-only" : "What a caller may send"));
  let told = 0;
  commands.onCapabilitiesChanged(() => told++);

  assert.equal(commands.readOnly, undefined);
  await commands.ready;

  assert.equal(commands.readOnly, "The rota is frozen while it is published.");
  assert.deepEqual(
    [commands.can("createShift"), commands.can("thawRota"), commands.whyNot("createShift"), commands.whyNot("thawRota")],
    [false, true, "The rota is frozen while it is published.", undefined]);

  frozen = false;
  await commands.refreshCapabilities();

  assert.equal(commands.readOnly, undefined);
  assert.equal(told, 2);
});

test("a payload carrying what the command does not have, or a null it cannot hold, is refused before it is sent", async () => {
  const { commands, seen } = client(() => answer("A command that failed"));

  await assert.rejects(() => commands.send.renameShift({ id: 1, name: "Night", colour: "red" } as never), /carries 'colour'/);
  await assert.rejects(() => commands.send.renameShift({ id: null, name: "Night" } as never), /'id'.*cannot be null/);
  assert.equal(seen.length, 0);
});

test("each value is written in the JSON type the server's binder reads it from", () => {
  const scope = new Scope(schema);
  const info = {
    name: "Every",
    payload: {
      count: { name: "Count", shape: { kind: "value", value: { scalar: "long" }, nullable: false } },
      price: { name: "Price", shape: { kind: "value", value: { scalar: "decimal" }, nullable: false } },
      ratio: { name: "Ratio", shape: { kind: "value", value: { scalar: "double" }, nullable: false } },
      day: { name: "Day", shape: { kind: "value", value: { enum: "DayOfWeek" }, nullable: false } },
      photo: { name: "Photo", shape: { kind: "value", value: { scalar: "bytes" }, nullable: false } },
      starts: { name: "Starts", shape: { kind: "value", value: { scalar: "DateOnly" }, nullable: true } },
      team: { name: "Team", shape: { kind: "value", value: { scalar: "Guid" }, nullable: false } },
      grade: { name: "Grade", shape: { kind: "value", value: { scalar: "char" }, nullable: false } },
      tags: { name: "Tags", shape: { kind: "values", value: { scalar: "string" }, nullable: false } }
    }
  } as const;

  const written = writePayload(info, {
    count: 9007199254740993n,
    price: "12.50",
    ratio: 0.1,
    day: "Monday",
    photo: new Uint8Array([1, 2, 3]),
    starts: null,
    team: "6F9619FF-8B86-D011-B42D-00C04FC964FF",
    grade: "A",
    tags: ["a", "b"]
  }, scope.enumInfo);

  assert.equal(written, "{\"count\":9007199254740993,\"price\":12.50,\"ratio\":0.1,\"day\":\"Monday\",\"photo\":\"AQID\",\"team\":\"6f9619ff-8b86-d011-b42d-00c04fc964ff\",\"grade\":\"A\",\"tags\":[\"a\",\"b\"]}");
});
