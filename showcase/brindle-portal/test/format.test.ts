// How the portal words what it is sent.

import { test } from "node:test";
import assert from "node:assert/strict";
import { date, money, picture, size, status, steps, tone } from "../src/format.ts";
import { ClaimStatus } from "../src/scry.generated.ts";

test("money is pounds, and a value the customer is not shown is a dash", () => {
  assert.equal(money("4800.00"), "£4,800.00");
  assert.equal(money("0.5"), "£0.50");
  assert.equal(money(null), "–");
});

test("a date is the same day wherever it is read", () => {
  assert.equal(date("2026-05-12"), "12 May 2026");
  assert.equal(date(null), "–");
});

test("a size is in the unit a person would say", () => {
  assert.equal(size(900n), "900 B");
  assert.equal(size(116343n), "114 KB");
  assert.equal(size(2500000n), "2.4 MB");
});

test("every status the model has is worded and coloured", () => {
  for (const value of ClaimStatus) {
    assert.ok(status(value).length > 0);
    assert.ok(tone(value).length > 0);
    assert.ok(steps(value).length >= 2);
  }
});

test("a claim on its way has the stops behind it done and the ones ahead not", () => {
  assert.deepEqual(steps("Assessing").map(_ => _.state), ["done", "current", "ahead", "ahead"]);
  assert.deepEqual(steps("Lodged").map(_ => _.state), ["current", "ahead", "ahead", "ahead"]);
  assert.deepEqual(steps("Settled").map(_ => _.state), ["done", "done", "done", "done"]);
});

test("a claim that left the road has two stops", () => {
  assert.deepEqual(steps("Withdrawn"), [
    { name: "Received", state: "done" },
    { name: "Withdrawn", state: "current" }
  ]);
  assert.deepEqual(steps("Declined").map(_ => _.name), ["Received", "Declined"]);
});

test("bytes are drawn from a data address", () => {
  assert.equal(picture(new Uint8Array([1, 2, 3]), "image/png"), "data:image/png;base64,AQID");
});
