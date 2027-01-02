// The options a query is given to TanStack Query as, run by TanStack itself: its observers stand in for
// the components every framework's binding makes one for, and the server is a transport each test
// answers by hand. Nothing here waits for a time to pass, only for what it is waiting for.

import { test } from "node:test";
import assert from "node:assert/strict";
import { focusManager, hashKey, QueryClient, QueryObserver, type QueryObserverOptions } from "@tanstack/query-core";
import { createScry, eq, ScryPermissionError, ScryRequestError, ScryWireError, serializeRequest } from "../src/index.ts";
import type { Answer, LiveContext, LiveEvent, QueryRequest, RequestContext, Scry, Transport } from "../src/index.ts";
import { scryQuery } from "../src/tanstack.ts";
import { schema, type Sources } from "./generated/test-model.ts";

type Rows = { name: string }[];

const names = (scry: Scry<Sources>) => scry.employee.select(_ => ({ name: _.name }));
const list = (...rows: string[]) => JSON.stringify({ version: 1, kind: "List", payload: rows.map(_ => ({ name: _ })) });
const result = (...rows: string[]): LiveEvent => ({ event: "result", id: rows.join(), data: list(...rows) });
const error = (code: string): LiveEvent => ({ event: "error", data: JSON.stringify({ error: `Refused, ${code}.`, code }) });

interface Asked {
  readonly request: QueryRequest;
  readonly context: RequestContext;
  answer(...rows: string[]): void;
  refuse(reason: Error): void;
}

interface Connection {
  readonly request: QueryRequest;
  readonly context: LiveContext;
  readonly open: boolean;
  send(...events: LiveEvent[]): void;
}

// A server answering when it is told to, and holding each live query open until its signal aborts, which
// fails it as fetch fails.
function server() {
  const asked: Asked[] = [];
  const connections: Connection[] = [];
  const transport: Transport = {
    query: (request, context) => new Promise<Answer>((resolve, reject) => {
      context.signal?.addEventListener("abort", () => reject(context.signal!.reason as Error));
      asked.push({ request, context, answer: (...rows) => resolve({ text: list(...rows) }), refuse: reject });
    }),
    async *subscribe(request, context) {
      const waiting: LiveEvent[] = [];
      let wake = () => {};
      context.signal.addEventListener("abort", () => wake());
      connections.push({
        request,
        context,
        get open() {
          return !context.signal.aborted;
        },
        send(...events) {
          waiting.push(...events);
          wake();
        }
      });
      while (true) {
        context.signal.throwIfAborted();
        const next = waiting.shift();
        if (next !== undefined) {
          yield next;
          continue;
        }

        await new Promise<void>(resolve => wake = resolve);
      }
    }
  };
  const scry = createScry<Sources>(schema, { defaultProjection: "server", stamp: false, transport, retry: () => 0 });
  return { scry, transport, asked, connections, open: () => connections.filter(_ => _.open).length };
}

// A component using a query: what it was last rendered with, and how it leaves.
function component<T, K extends readonly unknown[]>(client: QueryClient, options: QueryObserverOptions<T, Error, T, T, K>) {
  const observer = new QueryObserver<T, Error, T, T, K>(client, options);
  const leave = observer.subscribe(() => {});
  return { observer, leave, shown: () => observer.getCurrentResult() };
}

async function until(what: () => boolean): Promise<void> {
  for (let turn = 0; turn < 200; turn++) {
    if (what()) {
      return;
    }

    await new Promise(resolve => setTimeout(resolve));
  }

  assert.fail(`Still waiting for ${what}`);
}

// Long enough for anything already under way to have happened, for a test that nothing does.
async function quiet(): Promise<void> {
  for (let turn = 0; turn < 10; turn++) {
    await new Promise(resolve => setTimeout(resolve));
  }
}

test("a key is the request as it is sent, under the source it starts from", () => {
  const { scry } = server();
  const named = (name: string) => scryQuery(scry, _ => _.employee.where(employee => eq(employee.name, name)).toList()).queryKey;
  const request = scry.employee.where(_ => eq(_.name, "Alice")).toRequest();

  assert.deepEqual(named("Alice"), ["scry", "Employee", "once", serializeRequest(request)]);
  assert.equal(hashKey(named("Alice")), hashKey(named("Alice")));
  assert.notEqual(hashKey(named("Alice")), hashKey(named("Bob")));
  assert.deepEqual(scryQuery(scry, _ => _.employee.where(employee => eq(employee.name, "Alice")).live()).queryKey, ["scry", "Employee", "live", serializeRequest(request)]);
});

test("every terminal is a query of its own", () => {
  const { scry, asked, connections } = server();
  const keys = [
    scryQuery(scry, _ => _.employee.toList()),
    scryQuery(scry, _ => _.employee.first()),
    scryQuery(scry, _ => _.employee.firstOrDefault(employee => employee.active)),
    scryQuery(scry, _ => _.employee.count()),
    scryQuery(scry, _ => _.employee.sum(employee => employee.id)),
    scryQuery(scry, _ => names(_).page(10)),
    scryQuery(scry, _ => _.employee.live()),
    scryQuery(scry, _ => _.employee.liveCount()),
    scryQuery(scry, _ => _.employee.liveFirstOrDefault())
  ].map(_ => hashKey(_.queryKey));

  assert.equal(new Set(keys).size, keys.length);
  assert.equal(asked.length, 0);
  assert.equal(connections.length, 0);
});

test("two components asking one thing send one request, and it is the one their key says", async () => {
  const { scry, asked } = server();
  const client = new QueryClient();
  let wanted = "Alice";
  const options = scryQuery(scry, _ => _.employee.where(employee => eq(employee.name, wanted)).select(employee => ({ name: employee.name })).toList());
  // What a reactive framework's callback reads may have moved on by the time TanStack asks.
  wanted = "Bob";
  const one = component(client, options);
  const two = component(client, options);
  await until(() => asked.length > 0);
  asked[0]!.answer("Alice");
  await until(() => one.shown().isSuccess);

  assert.equal(asked.length, 1);
  assert.equal(asked[0]!.context.json, options.queryKey[3]);
  assert.equal(serializeRequest(asked[0]!.request), options.queryKey[3]);
  assert.deepEqual(one.shown().data, [{ name: "Alice" }]);
  assert.equal(two.shown().data, one.shown().data);
});

test("a request is abandoned with the last component waiting for it", async () => {
  const { scry, asked } = server();
  const client = new QueryClient();
  const own = new AbortController();
  const one = component(client, scryQuery(scry, _ => names(_).toList()));
  const two = component(client, scryQuery(scry, _ => names(_).toList({ signal: own.signal })));
  await until(() => asked.length > 0);
  one.leave();
  assert.equal(asked[0]!.context.signal!.aborted, false);
  two.leave();
  assert.equal(asked[0]!.context.signal!.aborted, true);

  component(client, scryQuery(scry, _ => names(_).toList({ signal: own.signal })));
  await until(() => asked.length > 1);
  own.abort();
  assert.equal(asked[1]!.context.signal!.aborted, true);
});

test("only what asking again could get past is asked again", async () => {
  const { scry, asked } = server();
  const client = new QueryClient({ defaultOptions: { queries: { retryDelay: 0 } } });
  const refused = component(client, scryQuery(scry, _ => names(_).toList()));
  await until(() => asked.length > 0);
  asked[0]!.refuse(new ScryPermissionError(403, "Not yours.", undefined));
  await until(() => refused.shown().isError);
  assert.equal(asked.length, 1);
  assert.ok(refused.shown().error instanceof ScryPermissionError);

  const busy = component(client, scryQuery(scry, _ => _.employee.toList()));
  for (let attempt = 1; attempt <= 4; attempt++) {
    await until(() => asked.length > attempt);
    asked[attempt]!.refuse(new ScryRequestError(503, "Unknown", "Restarting.", false, undefined));
  }

  await until(() => busy.shown().isError);
  await quiet();
  assert.equal(asked.length, 5);
});

test("what is not one query is refused where it is written", () => {
  const { scry } = server();
  const one = /is one query ended by its terminal/;
  assert.throws(() => scryQuery(scry, () => Promise.resolve(1)), one);
  assert.throws(() => scryQuery(scry, _ => Promise.all([_.employee.count(), _.employee.any()])), one);

  const unsent = createScry<Sources>(schema);
  assert.throws(() => scryQuery(unsent, _ => _.employee.toList()), /has no transport/);
  const asksOnly = createScry<Sources>(schema, { transport: { query: () => Promise.reject(new Error()) } });
  assert.throws(() => scryQuery(asksOnly, _ => _.employee.live()), /cannot hold a query open/);
});

test("a second query that only shows once the first is answered is refused, and not sent", async () => {
  const { scry, asked } = server();
  const client = new QueryClient();
  const { shown } = component(client, scryQuery(scry, async _ => {
    const first = await names(_).toList();
    return [...first, ...await names(_).toList()];
  }));
  await until(() => asked.length > 0);
  asked[0]!.answer("Alice");
  await until(() => shown().isError);
  assert.match(shown().error!.message, /is one query ended by its terminal/);
  assert.equal(asked.length, 1);
});

test("a row's attachments open through the client's own transport, as it is", async () => {
  // A transport that is a class, with a field only its own methods can reach.
  class Classed implements Transport {
    readonly #opened: string[] = [];
    readonly #rows = JSON.stringify({ version: 1, kind: "List", payload: [{ key: 1 }] });

    get opened() {
      return this.#opened;
    }

    query() {
      return Promise.resolve({ text: this.#rows });
    }

    async *subscribe() {
      yield { event: "result", data: this.#rows };
      await new Promise(() => {});
    }

    async attachment(json: string) {
      this.#opened.push(json);
      return {};
    }
  }

  const transport = new Classed();
  const scry = createScry<Sources>(schema, { transport });
  const client = new QueryClient();
  const files = (source: Scry<Sources>) => source.contract.select(_ => ({ key: _.id, file: _.document }));
  const once = await client.fetchQuery(scryQuery(scry, _ => files(_).toList()));
  const live = await client.fetchQuery(scryQuery(scry, _ => files(_).live()));

  assert.equal(await once[0]!.file.open(), null);
  assert.equal(await live[0]!.file.open(), null);
  assert.equal(transport.opened.length, 2);
});

test("a live query is one connection however many components use it, closed with the last of them", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const one = component(client, scryQuery(scry, _ => names(_).live()));
  const two = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  assert.ok(one.shown().isPending);
  connections[0]!.send(result("Alice", "Bob"));
  await until(() => two.shown().isSuccess);
  // Nothing is being fetched once it is answered, whether or not it is held.
  assert.equal(one.shown().fetchStatus, "idle");

  const three = component(client, scryQuery(scry, _ => names(_).live()));
  const before = three.shown().data!;
  connections[0]!.send(result("Alice", "Carol"));
  await until(() => three.shown().data !== before);
  assert.deepEqual(one.shown().data, [{ name: "Alice" }, { name: "Carol" }]);
  // TanStack keeps what did not change as it was, so a row that did not is not drawn again.
  assert.equal(one.shown().data![0], before[0]);

  await quiet();
  assert.equal(connections.length, 1);
  one.leave();
  two.leave();
  await quiet();
  assert.equal(open(), 1);
  three.leave();
  await until(() => open() === 0);
});

test("a component that comes back is shown the last answer and holds the query again, whatever the app's defaults", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, refetchOnMount: false } } });
  const options = () => scryQuery(scry, _ => names(_).live());
  const first = component(client, options());
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => first.shown().isSuccess);
  first.leave();
  await until(() => open() === 0);

  const second = component(client, options());
  assert.deepEqual(second.shown().data, [{ name: "Alice" }]);
  await until(() => connections.length > 1);
  connections[1]!.send(result("Bob"));
  await until(() => second.shown().data![0]!.name === "Bob");
  assert.equal(open(), 1);
});

test("a component making way for another in one render leaves the connection open", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const first = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => first.shown().isSuccess);
  first.leave();
  component(client, scryQuery(scry, _ => names(_).live()));
  await quiet();

  assert.equal(connections.length, 1);
  assert.equal(open(), 1);
});

test("a component asking something else holds that, and lets go of what it asked before", async () => {
  const { scry, connections } = server();
  const client = new QueryClient();
  const named = (name: string) => scryQuery(scry, _ => _.employee.where(employee => eq(employee.name, name)).select(employee => ({ name: employee.name })).live());
  const { observer, shown } = component(client, named("Alice"));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);
  observer.setOptions(named("Bob"));
  await until(() => connections.length > 1);
  connections[1]!.send(result("Bob"));
  await until(() => shown().isSuccess);

  assert.deepEqual(shown().data, [{ name: "Bob" }]);
  assert.deepEqual(connections.map(_ => _.open), [false, true]);
});

test("a disabled component holds nothing", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const options = scryQuery(scry, _ => names(_).live());
  const { observer, shown } = component(client, { ...options, enabled: false });
  await quiet();
  assert.equal(connections.length, 0);

  observer.setOptions({ ...options, enabled: true });
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);
  observer.setOptions({ ...options, enabled: false });
  await until(() => open() === 0);
  observer.setOptions({ ...options, enabled: true });
  await until(() => open() === 1);
  assert.equal(connections.length, 2);
});

test("answers that arrive together are shown in their order", async () => {
  const { scry, connections } = server();
  const client = new QueryClient();
  const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
  const seen: string[] = [];
  client.getQueryCache().subscribe(event => {
    const name = (event.query.state.data as Rows | undefined)?.[0]?.name;
    if (name !== undefined &&
        name !== seen.at(-1)) {
      seen.push(name);
    }
  });
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"), result("Bob"));
  await until(() => shown().isSuccess);
  await quiet();

  assert.deepEqual(seen, ["Alice", "Bob"]);
});

test("waiting for an invalidated live query waits for an answer asked since", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);

  const invalidated = client.invalidateQueries({ queryKey: ["scry", "Employee"] });
  await until(() => connections.length > 1);
  // The one held stays until its replacement has answered, and is still heard.
  assert.equal(open(), 2);
  connections[0]!.send(result("Bob"));
  await until(() => shown().data![0]!.name === "Bob");
  connections[1]!.send(result("Carol"));
  await invalidated;
  assert.deepEqual(client.getQueryData(scryQuery(scry, _ => names(_).live()).queryKey), [{ name: "Carol" }]);
  assert.deepEqual(connections.map(_ => _.open), [false, true]);

  const abandoned = client.invalidateQueries({ queryKey: ["scry"] });
  await until(() => connections.length > 2);
  await client.cancelQueries({ queryKey: ["scry"] });
  await abandoned;
  assert.deepEqual(connections.map(_ => _.open), [false, true, false]);
  connections[1]!.send(result("Dora"));
  await until(() => shown().data![0]!.name === "Dora");
});

test("a prefetch ends with the first answer, and a component that follows holds the query itself", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const options = scryQuery(scry, _ => names(_).live());
  const prefetched = client.prefetchQuery(options);
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await prefetched;
  assert.equal(open(), 0);

  const { shown } = component(client, options);
  assert.deepEqual(shown().data, [{ name: "Alice" }]);
  await until(() => open() === 1);
  // Held by then, so a prefetch has nothing to ask.
  connections[1]!.send(result("Bob"));
  await until(() => shown().data![0]!.name === "Bob");
  await client.prefetchQuery(options);
  assert.equal(connections.length, 2);
});

test("a component under Suspense is mounted by the first answer and holds the query from then on", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  // As useSuspenseQuery has it: the wait is a fetch nothing observes, and an answer is fresh for a second.
  const options = { ...scryQuery(scry, _ => names(_).live()), suspense: true };
  const waiting = new QueryObserver<Rows, Error, Rows, Rows, typeof options.queryKey>(client, { ...options, staleTime: 1000 });
  const mounted = waiting.fetchOptimistic(client.defaultQueryOptions({ ...options, staleTime: 1000 }));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  assert.deepEqual((await mounted).data, [{ name: "Alice" }]);

  const leave = waiting.subscribe(() => {});
  await until(() => open() === 1);
  connections[1]!.send(result("Bob"));
  await until(() => waiting.getCurrentResult().data![0]!.name === "Bob");
  leave();
  await until(() => open() === 0);
});

test("a live query refused part way keeps its answer, says why, and is held again when it is asked for", async t => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  client.mount();
  t.after(() => client.unmount());
  const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);

  // Nothing to ask for coming back to a page whose query is held.
  const comeBack = () => {
    focusManager.setFocused(false);
    focusManager.setFocused(true);
  };
  comeBack();
  await quiet();
  assert.equal(connections.length, 1);

  connections[0]!.send(error("Forbidden"));
  await until(() => shown().isError);
  assert.ok(shown().error instanceof ScryPermissionError);
  assert.deepEqual(shown().data, [{ name: "Alice" }]);
  await quiet();
  assert.equal(connections.length, 1);
  assert.equal(open(), 0);

  comeBack();
  await until(() => connections.length > 1);
  connections[1]!.send(result("Bob"));
  await until(() => shown().isSuccess);
  assert.deepEqual(shown().data, [{ name: "Bob" }]);
  assert.equal(open(), 1);
});

test("a live query refused at once, or ended with no answer, has failed and is not asked again", async () => {
  const { scry, connections } = server();
  const client = new QueryClient({ defaultOptions: { queries: { retry: 3, retryDelay: 0 } } });
  const refused = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(error("Forbidden"));
  await until(() => refused.shown().isError);
  assert.ok(refused.shown().error instanceof ScryPermissionError);

  const ended = component(client, scryQuery(scry, _ => _.employee.live()));
  await until(() => connections.length > 1);
  connections[1]!.send({ event: "end", data: JSON.stringify({ reconnect: false }) });
  await until(() => ended.shown().isError);
  assert.ok(ended.shown().error instanceof ScryWireError);
  await quiet();
  assert.equal(connections.length, 2);
});

test("a connection that is cut is the live query's to open again, and TanStack sees nothing of it", async () => {
  const { scry, connections } = server();
  const client = new QueryClient();
  const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);
  connections[0]!.send({ event: "end", data: JSON.stringify({ reconnect: true }) });
  await until(() => connections.length > 1);
  assert.equal(connections[1]!.context.lastEventId, "Alice");
  assert.ok(shown().isSuccess);
  connections[1]!.send(result("Bob"));
  await until(() => shown().data![0]!.name === "Bob");
});

test("clearing the cache closes what it held, and nothing comes back into it", async () => {
  const { scry, connections, open } = server();
  const client = new QueryClient();
  const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);
  await quiet();
  connections[0]!.send(result("Bob"));
  client.clear();
  assert.equal(open(), 0);
  await quiet();

  assert.equal(client.getQueryCache().getAll().length, 0);
});

// An answer passes through a few promises on its way to the cache, and a component can leave or a page
// be signed out of between any two of them. Each test below is run once for every place that could be.
const places = Array.from({ length: 40 }, (_, place) => place);

async function steps(count: number): Promise<void> {
  for (let step = 0; step < count; step++) {
    await undefined;
  }
}

test("an answer on its way when the cache is cleared does not come back into it", async () => {
  await Promise.all(places.map(async place => {
    const { scry, connections, open } = server();
    const client = new QueryClient();
    const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
    await until(() => connections.length > 0);
    connections[0]!.send(result("Alice"));
    await until(() => shown().isSuccess);
    await quiet();
    connections[0]!.send(result("Bob"));
    await steps(place);
    client.clear();
    await quiet();

    assert.equal(client.getQueryCache().getAll().length, 0, `After ${place} steps.`);
    assert.equal(open(), 0, `After ${place} steps.`);
  }));
});

test("a live query asked again and then not is held by one connection, whichever answered", async () => {
  await Promise.all(places.map(async place => {
    const { scry, connections, open } = server();
    const client = new QueryClient();
    const { shown } = component(client, scryQuery(scry, _ => names(_).live()));
    await until(() => connections.length > 0);
    connections[0]!.send(result("Alice"));
    await until(() => shown().isSuccess);
    void client.invalidateQueries({ queryKey: ["scry"] });
    await until(() => connections.length > 1);
    connections[1]!.send(result("Bob"));
    await steps(place);
    void client.cancelQueries({ queryKey: ["scry"] });
    await quiet();

    assert.equal(open(), 1, `After ${place} steps.`);
    assert.equal(shown().data![0]!.name, connections[1]!.open ? "Bob" : "Alice", `After ${place} steps.`);
    connections.find(_ => _.open)!.send(result("Carol"));
    await until(() => shown().data![0]!.name === "Carol");
  }));
});

test("a key can be given a prefix, which is where the answers then go", async () => {
  const { scry, connections } = server();
  const client = new QueryClient();
  const options = scryQuery(scry, _ => names(_).live());
  const queryKey = ["europe", ...options.queryKey];
  const { shown } = component<Rows, string[]>(client, { ...options, queryKey });
  await until(() => connections.length > 0);
  connections[0]!.send(result("Alice"));
  await until(() => shown().isSuccess);
  connections[0]!.send(result("Bob"));
  await until(() => shown().data![0]!.name === "Bob");

  assert.deepEqual(client.getQueryCache().getAll().map(_ => _.queryKey), [queryKey]);
});
