// The one client every page shares, and the sign-in beside it. The API is this origin: the gateway
// serves these files and forwards /api to a node, so the cookie a sign-in sets is sent with every
// query and nothing here says who is asking.

import { createCommands, createScry, httpTransport } from "scry-client";
import { schema, type Commands, type Sources } from "./scry.generated.ts";
import { noting } from "./lens.ts";

const endpoint = "/api/query";

const stale = new Set<() => void>();

/** Called once, the first time a response shows the server is on another model than this page was built from. */
export function onStale(listener: () => void): void {
  stale.add(listener);
}

// begin-snippet: brindlePortalClient
export const scry = createScry<Sources>(schema, {
  transport: httpTransport({ endpoint, fetch: noting(endpoint) }),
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

/** Who is signed in, or null. */
export async function currentSession(): Promise<Session | null> {
  const response = await fetch("/api/session");
  if (response.status === 204) {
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
  const response = await fetch("/api/personas");
  shared = response.headers.has("Brindle-Shared");
  const everyone = await ok(response).json() as Persona[];
  return everyone.filter(_ => _.kind === "Policyholder");
}

export async function signIn(login: string): Promise<Session> {
  const response = await fetch("/api/session", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ login })
  });
  return await ok(response).json() as Session;
}

export async function signOut(): Promise<void> {
  ok(await fetch("/api/session", { method: "DELETE" }));
}

function ok(response: Response): Response {
  if (!response.ok) {
    throw new Error(`The server answered ${response.status}.`);
  }

  return response;
}
