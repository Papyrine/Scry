// A model with NodaTime members, against what the .NET side records over one: each query sends the C#
// client's bytes, and each answer reads as the types the query says.

import { test } from "node:test";
import assert from "node:assert/strict";
import { addDays, coalesce, compare, concat, cond, createScry, eq, ge, gt, isIn, isNull, le, lt, ne, serializeRequest, toText, year } from "../src/index.ts";
import { writePayload } from "../src/commands/payload.ts";
import type { QueryRequest } from "../src/wire.ts";
import { schema, type Sources } from "./generated/noda-time-model.ts";
import corpus from "../../../src/Scry.NodaTime.Tests/TypeScript/requests.verified.json" with { type: "json" };

let sent: QueryRequest | undefined;
let answer = "";

const scry = createScry<Sources>(schema, {
  transport: {
    query(request) {
      sent = request;
      return Promise.resolve({ text: answer });
    }
  }
});

const flights = scry.flight;
const ids = (filter: Parameters<typeof flights.where>[0]) => flights.where(filter).orderBy(_ => _.id).select(_ => ({ id: _.id })).toList();

const cases: Record<string, () => Promise<unknown>> = {
  // Each written more than one way where a value has more than one spelling: what is sent is the same.
  "an instant, to the second": () => ids(_ => eq(_.booked, new Date(Date.UTC(2026, 0, 2, 3, 4, 5)))),
  "an instant, with a fraction": () => ids(_ => ge(_.booked, "2026-01-02T03:04:05.000000500Z")),
  "a date": () => ids(_ => lt(_.day, "2026-03-02")),
  "a time": () => ids(_ => le(_.boards, "06:30")),
  "a time, with a fraction": () => ids(_ => ne(_.boards, "06:30:00.250")),
  "a date and time": () => ids(_ => gt(_.departs, "2026-03-05T23:59:59")),
  "an offset ahead": () => ids(_ => eq(_.scheduled, "2026-03-01T16:30+09:30")),
  "an offset behind": () => ids(_ => eq(_.scheduled, "2026-03-01T03:30:00-03:30")),
  "an offset of zero": () => ids(_ => eq(_.scheduled, "2026-03-01T07:00:00+00:00")),
  "a nullable member": () => ids(_ => gt(_.landed, "2026-01-02T03:04:05Z")),
  "a null": () => ids(_ => isNull(_.landed)),
  "a list": () => ids(_ => isIn(_.day, ["2026-03-01", "2026-03-02"])),
  "a fallback": () => flights.orderBy(_ => _.id).take(3).select(_ => ({ at: coalesce(_.landed, "2026-01-02T03:04:05Z") })).toList(),
  "a choice": () => flights.orderBy(_ => _.id).take(3).select(_ => ({ capped: cond(lt(_.boards, "06:30"), "06:30", _.boards) })).toList(),
  "a group": () => flights.groupBy(_ => _.gateId).select(_ => ({ gate: _.key, first: _.min(flight => flight.day), last: _.max(flight => flight.landed) })).toList(),
  "a page": () => flights.orderBy(_ => _.day).thenByDescending(_ => _.booked).select(_ => ({ id: _.id, day: _.day, booked: _.booked })).page(2),
  "the greatest": () => flights.max(_ => _.booked),
  "whole rows": () => flights.where(_ => lt(_.id, 3)).orderBy(_ => _.id).toList(),
  "nanoseconds, in memory": () => scry.reading.where(_ => eq(_.at, "2026-01-02T03:04:05.000000007Z")).toList()
};

// Not written, each with why.
const apart: Record<string, string> = {
  "a list with a null": "isIn takes values and no null, over every type."
};

for (const { name, request, response } of corpus) {
  test(`sends ${name}`, async () => {
    if (Object.hasOwn(apart, name)) {
      return;
    }

    const run = cases[name];
    if (run === undefined) {
      assert.fail("No TypeScript query is written for this request.");
    }

    answer = response;
    await run();
    assert.equal(serializeRequest(sent!), request);
  });
}

test("every case is a request the corpus has", () => {
  const names = new Set(corpus.map(_ => _.name));
  assert.deepEqual([...Object.keys(cases), ...Object.keys(apart)].filter(_ => !names.has(_)), []);
});

test("a value reads as the text it travels as, to the nanosecond", async () => {
  answer = corpus.find(_ => _.name === "nanoseconds, in memory")!.response;
  const [reading] = await scry.reading.toList();

  assert.deepEqual(reading, {
    id: 1,
    at: "2026-01-02T03:04:05.000000007Z",
    day: "2026-03-02",
    local: "2026-01-02T04:04:05.000000001+01:00"
  });
});

// A value read from a row is a value a query may hold, and is sent as it was read.
test("a value read back is compared with as it is", async () => {
  answer = corpus.find(_ => _.name === "whole rows")!.response;
  const second = (await flights.toList())[1]!;

  answer = corpus.find(_ => _.name === "a null")!.response;
  await ids(_ => eq(_.scheduled, second.scheduled));
  assert.match(serializeRequest(sent!), /"value":"2026-03-02T07:20:00\.0000001\\u002B02:30","tag":"String"/);
});

test("a payload carries each as the text a constant is", () => {
  const payload = writePayload(
    schema.commands.rescheduleFlight,
    {
      id: 1,
      departs: "2026-03-01T10:15",
      boards: "09:30",
      reminders: [new Date(Date.UTC(2026, 2, 1, 8)), "2026-03-01T09:00:00.5Z"]
    },
    () => undefined);

  assert.deepEqual(JSON.parse(payload), {
    boards: "09:30:00",
    departs: "2026-03-01T10:15:00",
    id: 1,
    reminders: ["2026-03-01T08:00:00Z", "2026-03-01T09:00:00.5Z"]
  });
});

// The server refuses each, and so does the C# client. The types refuse the first two as well.
test("nothing is computed from one", () => {
  const refused = (run: (flight: never) => unknown) =>
    assert.throws(() => flights.select(_ => ({ value: run(_ as never) as never })), /NodaTime LocalDate is not supported/);

  refused((_: { day: never }) => year(_.day));
  refused((_: { day: never }) => addDays(_.day, 1));
  refused((_: { day: never }) => compare(_.day, "2026-03-01" as never));
  refused((_: { day: never }) => toText(_.day));
  refused((_: { day: never }) => concat("on ", _.day));
});
