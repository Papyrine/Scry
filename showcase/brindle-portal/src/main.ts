// The shell: who is signed in, which page the address names, the banners, and the Lens. A page is a
// function handed somewhere to draw and a signal that is aborted when the customer goes elsewhere,
// which is what ends its live queries.

import "./style.css";
import { asThisTab, commands, currentSession, customers, onStale, shared, signIn, signOut, type Session } from "./client.ts";
import { arrive, h, messageOf, title } from "./dom.ts";
import { lens } from "./lens.ts";
import { claimPage } from "./pages/claim.ts";
import { claimsPage } from "./pages/claims.ts";
import { lodgePage } from "./pages/lodge.ts";

export type Page = (root: HTMLElement, signal: AbortSignal, argument: string) => void;

const routes: readonly (readonly [RegExp, Page])[] = [
  [/^#?\/?$/, claimsPage],
  [/^#\/new$/, lodgePage],
  [/^#\/claims\/(\d+)$/, claimPage]
];

const who = document.getElementById("who")!;
const banners = document.getElementById("banners")!;
const freeze = document.getElementById("freeze")!;
const main = document.querySelector("main")!;
const panel = document.getElementById("lens")!;
const toggle = document.getElementById("lens-toggle") as HTMLButtonElement;

let session: Session | null = null;
let leaving = new AbortController();

function show(): void {
  leaving.abort();
  leaving = new AbortController();
  lens.clear();
  main.replaceChildren();
  delete main.dataset["page"];
  draw();

  // A page that has to be asked for first has no heading yet, and does this itself once it has.
  arrive(main);
}

function draw(): void {
  if (session === null) {
    void signInPage();
    return;
  }

  if (session.kind !== "Policyholder") {
    title("The customer portal");
    main.append(
      h("div", { class: "card", test: "not-a-customer" },
        h("h1", {}, "This is the customer portal"),
        h("p", {}, `${session.name} is signed in to the claims desk, which is `, h("a", { href: asThisTab("/") }, "over here"), ".")));
    return;
  }

  for (const [pattern, page] of routes) {
    const match = pattern.exec(location.hash);
    if (match !== null) {
      page(main, leaving.signal, match[1] ?? "");
      return;
    }
  }

  title("No such page");
  main.append(
    h("h1", {}, "No such page"),
    h("p", { class: "empty" }, "There is nothing at this address. ", h("a", { href: "#/" }, "Your claims")));
}

async function signInPage(): Promise<void> {
  const list = h("div", { class: "cards", test: "customers" });
  title("Sign in");
  main.append(
    h("h1", {}, "Sign in"),
    h("p", { class: "lede" }, "A demonstration has no passwords. Choose a customer to be."),
    list);
  try {
    for (const customer of await customers()) {
      list.append(
        h("a", {
          class: "card persona",
          href: `?as=${encodeURIComponent(customer.login)}${location.hash}`,
          test: "customer",
          data: { login: customer.login },
          click: event => {
            // With a key held, the browser is being asked for a tab of their own, and opens the link.
            if (!event.ctrlKey && !event.metaKey && !event.shiftKey) {
              event.preventDefault();
              void enter(customer.login);
            }
          }
        },
          h("span", { class: "card-name" }, customer.name),
          h("span", { class: "muted" }, customer.blurb)));
    }

    if (shared) {
      main.append(
        h("p", { class: "muted", test: "shared-notice" },
          "Every visitor shares these claims, so whatever is written here is read by whoever comes next. The data is made up, and is put back as it started every night."));
    }
  } catch (error) {
    main.append(h("p", { class: "problem", role: "alert" }, messageOf(error)));
  }
}

async function enter(login: string): Promise<void> {
  session = await signIn(login);

  // What a caller may send depends on who they are, so it is asked again for whoever this now is.
  await commands.refreshCapabilities();
  drawWho();
  show();
}

async function leave(): Promise<void> {
  await signOut();
  session = null;
  location.hash = "#/";
  drawWho();
  show();
}

function drawWho(): void {
  if (session === null) {
    who.replaceChildren();
    return;
  }

  who.replaceChildren(
    h("span", { test: "who" }, session.name),
    h("button", { class: "link", type: "button", test: "sign-out", click: () => void leave() }, "Sign out"));
}

// The month-end freeze: the server's reason, for as long as it takes no commands.
// Asked only for somebody signed in: nobody has no capabilities to read, and asking is refused.
function drawFreeze(): void {
  freeze.replaceChildren();
  if (session !== null &&
      commands.readOnly !== undefined) {
    freeze.append(h("div", { class: "banner warn", test: "frozen" }, commands.readOnly));
  }
}

// begin-snippet: brindlePortalStale
onStale(() => {
  banners.append(
    h("div", { class: "banner calm", test: "stale", role: "alert" },
      "This page was updated while it was open. ",
      h("button", { class: "link", type: "button", click: () => location.reload() }, "Load the new one")));
});
// end-snippet

function drawLens(): void {
  toggle.setAttribute("aria-expanded", String(lens.on));
  document.body.classList.toggle("lens-on", lens.on);
  panel.hidden = !lens.on;
  if (!lens.on) {
    return;
  }

  panel.replaceChildren(
    h("h2", {}, "How this page works"),
    h("p", { class: "muted" }, "Everything this page asked of the server, and the part of Scry that answered."),
    h("ol", { class: "exchanges", test: "exchanges" },
      ...lens.exchanges.map(exchange =>
        h("li", { class: `exchange ${exchange.kind}`, test: "exchange", data: { kind: exchange.kind } },
          h("div", { class: "exchange-title" },
            h("span", { class: "chip" }, exchange.kind),
            h("strong", {}, exchange.title),
            h("span", { class: "muted" }, exchange.status)),
          h("div", { class: "muted" }, exchange.detail)))));
}

toggle.addEventListener("click", () => {
  lens.on = !lens.on;
});
lens.onChanged(drawLens);
commands.onCapabilitiesChanged(drawFreeze);
window.addEventListener("hashchange", () => {
  // Whichever link was followed, one in the bar above the page included, the page is where it led.
  (document.activeElement as HTMLElement | null)?.blur();
  show();
});

if (new URLSearchParams(location.search).get("lens") === "1") {
  lens.on = true;
}

drawLens();
session = await currentSession();
if (session !== null) {
  await commands.ready;
}

drawWho();
drawFreeze();
show();
document.body.dataset["ready"] = "true";
