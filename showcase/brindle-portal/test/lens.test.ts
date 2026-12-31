// What the Lens makes of a request, from its address and its body alone.

import { test } from "node:test";
import assert from "node:assert/strict";
import { createScry, encodeQuery, serializeRequest, type QueryRequest } from "scry-client";
import { describe } from "../src/lens.ts";
import { myPolicies } from "../src/queries.ts";
import { schema, type Sources } from "../src/scry.generated.ts";

const endpoint = "/api/query";
const scry = createScry<Sources>(schema);
const policies = serializeRequest(myPolicies(scry).toRequest() as QueryRequest);

test("a query sent as a body is named for the source it reads", () => {
  const exchange = describe(endpoint, "POST", endpoint, policies);
  assert.equal(exchange.kind, "query");
  assert.equal(exchange.title, "A query on Policy");
});

test("a query sent as a URL is read out of its address", () => {
  const exchange = describe(endpoint, "GET", `${endpoint}?q=${encodeQuery(policies)}`, "");
  assert.equal(exchange.kind, "query");
  assert.equal(exchange.title, "A query on Policy");
  assert.match(exchange.detail, /304/);
});

test("a batch lists every source it reads, in order", () => {
  const body = `{"version":1,"queries":[${policies},${policies.replace("\"Policy\"", "\"Region\"")}]}`;
  const exchange = describe(endpoint, "POST", `${endpoint}/batch`, body);
  assert.equal(exchange.kind, "batch");
  assert.equal(exchange.title, "2 queries in one round trip");
  assert.match(exchange.detail, /Policy, Region/);
});

test("each door is told apart", () => {
  const kinds = [
    describe(endpoint, "POST", `${endpoint}/subscribe`, policies).kind,
    describe(endpoint, "POST", `${endpoint}/command`, "{\"version\":1,\"command\":\"LodgeClaim\"}").kind,
    describe(endpoint, "GET", `${endpoint}/capabilities`, "").kind,
    describe(endpoint, "POST", `${endpoint}/attachment`, "{}").kind
  ];
  assert.deepEqual(kinds, ["live", "command", "capabilities", "file"]);
});

test("a command is named", () => {
  const exchange = describe(endpoint, "POST", `${endpoint}/command`, "{\"version\":1,\"command\":\"WithdrawClaim\",\"id\":\"1\"}");
  assert.equal(exchange.title, "The WithdrawClaim command");
});
