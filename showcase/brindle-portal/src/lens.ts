// The portal's Lens: a panel that says, for the page on screen, what was asked of the server and
// which part of Scry answered it. Off unless switched on, and remembered once it is.
//
// It reads the requests as they leave. Nothing is added to a request for its sake: the client is
// given a fetch that notes what passes and then sends it as it was.

import { decodeQuery } from "scry-client";

const key = "brindle.portal.lens";

export type Kind = "query" | "batch" | "live" | "command" | "capabilities" | "file" | "other";

export interface Exchange {
  readonly kind: Kind;
  readonly title: string;
  readonly detail: string;
  status: string;
}

const exchanges: Exchange[] = [];
const listeners = new Set<() => void>();

export const lens = {
  get on(): boolean {
    return localStorage.getItem(key) === "on";
  },

  set on(value: boolean) {
    localStorage.setItem(key, value ? "on" : "off");
    changed();
  },

  get exchanges(): readonly Exchange[] {
    return exchanges;
  },

  /** A new page starts a new list. */
  clear(): void {
    exchanges.length = 0;
    changed();
  },

  onChanged(listener: () => void): void {
    listeners.add(listener);
  }
};

function changed(): void {
  for (const listener of listeners) {
    listener();
  }
}

const names = (body: string, member: string): string[] =>
  [...body.matchAll(new RegExp(`"${member}":"([A-Za-z]+)"`, "g"))].map(_ => _[1]!);

const kept = "Sent as a URL, so the browser keeps the answer and the server says 304 while the database has not moved.";

/** What an address carries: the request a body would have held, compressed into one parameter. Empty where it carries none. */
export async function carried(url: string): Promise<string> {
  const query = new URL(url, "http://portal").searchParams.get("q");
  if (query === null) {
    return "";
  }

  try {
    return await decodeQuery(query);
  } catch {
    return "";
  }
}

/**
 * What a request is, from its address and the JSON it carried, wherever it carried it: the part of the
 * path after the query endpoint says which door it went to.
 */
export function describe(endpoint: string, method: string, url: string, body: string): Exchange {
  const address = new URL(url, "http://portal");
  const door = address.pathname.slice(new URL(endpoint, "http://portal").pathname.length).replace(/^\//, "");
  const roots = names(body, "root");
  const sent = method === "GET" ? kept : "Sent as a body.";
  const status = "…";

  if (door === "batch") {
    return {
      kind: "batch",
      title: `${roots.length} queries in one round trip`,
      detail: `A batch: ${roots.join(", ")}. Each is answered as it would be alone, and each is narrowed by the server to the rows this customer may read. ${sent}`,
      status
    };
  }

  if (door === "subscribe") {
    return {
      kind: "live",
      title: `A live query on ${roots[0] ?? "a source"}`,
      detail: "One request the server keeps answering: the query is run again when a row it read changes, on any node, and sent only if its answer moved.",
      status
    };
  }

  if (door === "command") {
    const command = names(body, "command")[0] ?? "A command";
    return {
      kind: "command",
      title: `The ${command} command`,
      detail: "A write, sent as a message. The server binds it to its own class, asks the command's policy, validates it, and runs its handler in a transaction.",
      status
    };
  }

  if (door === "capabilities") {
    return {
      kind: "capabilities",
      title: "What this customer may send",
      detail: "Asked once, and again after a refusal. The page draws its buttons from the answer; the server checks every command again whatever the page drew.",
      status
    };
  }

  if (door === "attachment") {
    return {
      kind: "file",
      title: "A file's bytes",
      detail: "An attachment is never in a query's answer. It is fetched by its row's key, and the server's attachment policy is asked before a byte is sent.",
      status
    };
  }

  if (door === "") {
    return {
      kind: "query",
      title: `A query${roots[0] === undefined ? "" : ` on ${roots[0]}`}`,
      detail: `One query, checked against the server's allow-list before it reaches the database. ${sent}`,
      status
    };
  }

  return { kind: "other", title: door, detail: "", status };
}

/** A fetch that notes each request to the query endpoint, and what it was answered with. */
// begin-snippet: brindlePortalLensFetch
export function noting(endpoint: string, send: typeof fetch): typeof fetch {
  return async (input, init) => {
    let body = "";
    if (typeof init?.body === "string") {
      body = init.body;
    }

    const method = init?.method ?? "GET";
    const url = String(input instanceof Request ? input.url : input);
    const exchange = describe(endpoint, method, url, body);
    exchanges.push(exchange);
    changed();

    // What an address carries takes a moment to read. The request is not held up for it: it has its
    // place in the list, and says what it asked once that is known.
    if (method === "GET") {
      void carried(url).then(json => {
        const { title, detail } = describe(endpoint, method, url, json);
        Object.assign(exchange, { title, detail });
        changed();
      });
    }

    try {
      const response = await send(input, init);
      exchange.status = String(response.status);
      return response;
    } catch (error) {
      exchange.status = "ended";
      throw error;
    } finally {
      changed();
    }
  };
}
// end-snippet
