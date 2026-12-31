// The one client every page shares, and the sign-in beside it. The API is this origin: the gateway
// serves these files and forwards /api to a node, so the cookies a sign-in sets are sent with every
// query. Several people may be signed in to one browser, and which of them a request is from is said
// on it, by the tab.

import { createCommands, createScry, httpTransport } from "scry-client";
import { schema, type Commands, type Sources } from "./scry.generated.ts";
import { noting } from "./lens.ts";

const endpoint = "/api/query";

// begin-snippet: brindlePortalTab
// Whose tab this is: whoever the address names, `?as=harriet`, and otherwise whoever last signed in.
let tab = new URLSearchParams(location.search).get("as") || null;

const send: typeof fetch = (input, init) => {
  if (tab === null) {
    return fetch(input, init);
  }

  const headers = new Headers(init?.headers);
  headers.set("Brindle-As", encodeURIComponent(tab));
  return fetch(input, { ...init, headers });
};
// end-snippet

/** An address at this origin, opened as whoever this tab is. */
export function asThisTab(path: string): string {
  if (tab === null) {
    return path;
  }

  return `${path}?as=${encodeURIComponent(tab)}`;
}

// From here on the tab is theirs, whoever signs in to another, and its address says so.
function become(login: string | null): void {
  tab = login;
  const address = new URL(location.href);
  address.searchParams.delete("as");
  if (login !== null) {
    address.searchParams.set("as", login);
  }

  if (address.href !== location.href) {
    history.replaceState(history.state, "", address);
  }
}

const stale = new Set<() => void>();

/** Called once, the first time a response shows the server is on another model than this page was built from. */
export function onStale(listener: () => void): void {
  stale.add(listener);
}

// begin-snippet: brindlePortalClient
export const scry = createScry<Sources>(schema, {
  transport: httpTransport({ endpoint, fetch: noting(endpoint, send) }),
  onSchemaStale: () => stale.forEach(_ => _())
});

// A claim is lodged while the customer waits, however long the server takes.
export const commands = createCommands<Commands>(scry, { wait: Infinity });
// end-snippet

export interface Session {
  readonly login: string;
  readonly name: string;
  readonly kind: string;
}

export interface Persona {
  readonly login: string;
  readonly kind: string;
  readonly name: string;
  readonly blurb: string;
}

/** Who this tab is signed in as, or null. An address that names somebody signs them in, to this tab and no other. */
export async function currentSession(): Promise<Session | null> {
  let session: Session | null = null;
  const response = await send("/api/session");
  if (response.status !== 204) {
    session = await ok(response).json() as Session;
  } else if (tab !== null) {
    session = await signInToTab(tab);
  }

  become(session?.login ?? null);
  return session;
}

// Null where nobody signs in with that name.
async function signInToTab(login: string): Promise<Session | null> {
  const response = await post({ login, tab: true });
  if (response.status === 400) {
    return null;
  }

  return await ok(response).json() as Session;
}

/**
 * Whether every visitor shares one set of data, which a deployment anyone can reach says beside
 * its list of who can sign in. False until `customers` has been asked.
 */
export let shared = false;

/** The customers this demonstration can sign in as. A real portal has a sign-in page in its place. */
export async function customers(): Promise<Persona[]> {
  const response = await send("/api/personas");
  shared = response.headers.has("Brindle-Shared");
  const everyone = await ok(response).json() as Persona[];
  return everyone.filter(_ => _.kind === "Policyholder");
}

/** Signs in as a customer chosen on this page, who is then who the browser is as well. */
export async function signIn(login: string): Promise<Session> {
  const session = await ok(await post({ login })).json() as Session;
  become(session.login);
  return session;
}

export async function signOut(): Promise<void> {
  ok(await send("/api/session", { method: "DELETE" }));
  become(null);
}

function post(body: { readonly login: string; readonly tab?: boolean }): Promise<Response> {
  return send("/api/session", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body)
  });
}

function ok(response: Response): Response {
  if (!response.ok) {
    throw new Error(`The server answered ${response.status}.`);
  }

  return response;
}
