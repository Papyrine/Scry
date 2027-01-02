// A query as the options TanStack Query takes, for React, Vue, Solid, Svelte and Angular alike: the key
// is the request itself, so two components asking one thing share one answer, and a query asking
// something else has an entry of its own. Nothing of TanStack is imported, its types included: what is
// used of it is written out below, and an app's own version is checked against that where it compiles.

import type { QueryRequest } from "./wire.ts";
import { ScryWireError } from "./errors.ts";
import { LiveQuery, wait, worthAskingAgain } from "./query/live.ts";
import { rebind, type RequestContext, type Scry, type Transport } from "./query/query.ts";
import { serializeRequest } from "./request/json.ts";

/**
 * What a query is cached under: `"scry"`, the source it starts from by the server's name for it, whether
 * it is held open, and the request as it is sent. So `["scry"]` matches every one of them, and
 * `["scry", "Order"]` every one that starts from orders.
 */
export type ScryQueryKey = readonly [scope: "scry", source: string, mode: "once" | "live", request: string];

/** What is used of a cached query. */
interface CachedQuery {
  isActive(): boolean;
  setState(state: { readonly status: "error"; readonly error: Error; readonly errorUpdatedAt: number }): void;
}

/** What is used of the query client, which a query function is handed from TanStack Query 5.66. */
interface CacheClient {
  getQueryCache(): {
    find(filters: { readonly queryKey: readonly unknown[]; readonly exact: true }): CachedQuery | undefined;
    subscribe(listener: (event: { readonly type: string; readonly query: object }) => void): () => void;
  };
  setQueryData(queryKey: readonly unknown[], answer: unknown): unknown;
}

/** What is used of what TanStack hands a query function. */
export interface ScryQueryContext {
  readonly client: CacheClient;
  readonly queryKey: readonly unknown[];
  readonly signal: AbortSignal;
}

/** A query asked once, and again whenever TanStack decides to. */
export interface ScryQueryOptions<T> {
  readonly queryKey: ScryQueryKey;
  readonly queryFn: (context: ScryQueryContext) => Promise<T>;
  /** Three more times, as TanStack does by itself, but only for what asking again could get past. */
  readonly retry: (failures: number, error: Error) => boolean;
}

/** A live query: held open for as long as an enabled component uses it, and closed with the last. */
export interface ScryLiveOptions<T> {
  readonly queryKey: ScryQueryKey;
  readonly queryFn: (context: ScryQueryContext) => Promise<T>;
  /** The live query asks again by itself, by the client's `retry`, so what reaches TanStack is final. */
  readonly retry: false;
  /** An answer is as fresh as one can be while it is held, and stale as soon as it is not. */
  readonly staleTime: (query: object) => number;
  readonly refetchOnMount: (query: object) => "always" | false;
}

/**
 * The options of a query for TanStack's `useQuery` and its like. `ask` ends one query with its terminal,
 * on the sources it is given: `toList()`, `count()`, `first()` and the rest are asked once, and `live()`
 * and its like are held open, each answer replacing the one before it.
 *
 * It runs as often as a component renders, and sends nothing until TanStack asks.
 */
export function scryQuery<S, T>(scry: Scry<S>, ask: (scry: Scry<S>) => LiveQuery<T>): ScryLiveOptions<T>;
export function scryQuery<S, T>(scry: Scry<S>, ask: (scry: Scry<S>) => Promise<T>): ScryQueryOptions<T>;
export function scryQuery<S, T>(scry: Scry<S>, ask: (scry: Scry<S>) => LiveQuery<T> | Promise<T>): ScryLiveOptions<T> | ScryQueryOptions<T> {
  const asked: { request: QueryRequest; context: RequestContext }[] = [];
  const answer = ask(over(scry, () => (request, context) => {
    asked.push({ request, context });
    // Never answered, since nobody waits for this one: it was run for the request it makes.
    return new Promise(() => {});
  }));

  if (answer instanceof LiveQuery &&
      answer.request !== undefined) {
    return {
      queryKey: ["scry", answer.request.root, "live", serializeRequest(answer.request)],
      queryFn: _ => hold(answer, _),
      retry: false,
      staleTime: freshWhileHeld,
      refetchOnMount: unlessHeld
    };
  }

  const only = asked[0];
  if (only === undefined ||
      asked.length !== 1) {
    throw notOne();
  }

  const { request, context: { json, sensitive } } = only;
  return {
    queryKey: ["scry", request.root, "once", json],
    // Run again for its answer, a promise being good for one. What is sent is what the key says all the
    // same: a callback that reads something which has changed since would otherwise leave another
    // question's answer under this key.
    queryFn: ({ signal }) => {
      let sent = false;
      return ask(over(scry, original => async (_, context) => {
        // One that waited for the first to be answered, and so was not there to be counted above.
        if (sent) {
          throw notOne();
        }

        sent = true;
        return original.query(request, { ...context, json, sensitive, signal: either(signal, context.signal) });
      })) as Promise<T>;
    },
    retry: again
  };
}

function notOne(): Error {
  return new Error("What scryQuery is given is one query ended by its terminal: toList(), count(), live() and the rest.");
}

// The same client's sources, its queries sent another way and everything else as it was. Written out
// member by member, since a transport may be a class, whose methods are lost by spreading it.
function over<S>(scry: Scry<S>, query: (original: Transport) => Transport["query"]): Scry<S> {
  return rebind(scry, original => {
    if (original === undefined) {
      throw new Error("This client has no transport to send its requests with: give createScry one, such as httpTransport().");
    }

    return {
      query: query(original),
      ...(original.subscribe === undefined ? {} : { subscribe: (request, context) => original.subscribe!(request, context) }),
      ...(original.attachment === undefined ? {} : { attachment: (json, signal) => original.attachment!(json, signal) })
    };
  });
}

function either(signal: AbortSignal, own: AbortSignal | undefined): AbortSignal {
  if (own === undefined) {
    return signal;
  }

  return AbortSignal.any([signal, own]);
}

const again = (failures: number, error: Error) => failures < 3 && worthAskingAgain(error);

// The cached queries whose live query is open, each with what closes it.
const held = new WeakMap<object, () => void>();

const freshWhileHeld = (query: object) => held.has(query) ? Infinity : 0;

// "always" where staleTime alone would have it: an app may have turned refetching on mount off, and
// under Suspense an answer counts as fresh for a second whatever its staleTime, which is how long ago
// the one that ended the wait arrived.
const unlessHeld = (query: object) => held.has(query) ? false : "always";

// The fetch is over with the first answer, and the live query goes on beside it. A fetch left open
// instead would keep whatever waits for one waiting for good: Suspense, a prefetch, and a mutation that
// awaits the queries it invalidated.
async function hold<T>(live: LiveQuery<T>, { client, queryKey, signal }: ScryQueryContext): Promise<T> {
  const cache = client.getQueryCache();
  const query = cache.find({ queryKey, exact: true })!;
  const stop = new AbortController();
  const abandon = () => stop.abort();
  signal.addEventListener("abort", abandon, { once: true });

  const answers = live.until(stop.signal);
  const first = await answers.next();
  // Abandoned as its answer arrived: one it would have replaced stays.
  stop.signal.throwIfAborted();
  // Answered, so it is no longer the fetch that decides when it closes, but who uses the query.
  signal.removeEventListener("abort", abandon);
  if (first.done === true) {
    throw new ScryWireError("The server ended the live query before its first answer.");
  }

  const close = () => {
    stop.abort();
    unsubscribe();
    if (held.get(query) === close) {
      held.delete(query);
    }
  };
  const unsubscribe = cache.subscribe(event => {
    if (event.query !== query) {
      return;
    }

    if (event.type === "removed") {
      close();
    } else if (!query.isActive()) {
      // Nobody uses it: the last component has gone or is disabled, or there was none, as in a prefetch.
      // Looked at again once the render is over, since one component may be making way for another.
      queueMicrotask(() => {
        if (!query.isActive()) {
          close();
        }
      });
    }
  });
  held.get(query)?.();
  held.set(query, close);
  void follow();
  return first.value;

  function show(answer: T) {
    // Not one that was already on its way when the connection closed, which would put back an entry that
    // clearing the cache has just taken out.
    if (!stop.signal.aborted) {
      client.setQueryData(queryKey, answer);
    }
  }

  async function follow() {
    try {
      // The first answer is on its way into the cache, and the second must not overtake it.
      await wait(0, stop.signal);
      if (signal.aborted) {
        // The fetch was called off with its answer already here, so TanStack has put back the one before.
        show(first.value);
      }

      for await (const answer of answers) {
        show(answer);
      }

      close();
    } catch (error) {
      if (stop.signal.aborted) {
        return;
      }

      close();
      query.setState({ status: "error", error: error as Error, errorUpdatedAt: Date.now() });
    }
  }
}
