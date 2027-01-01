// The first page: the customer's policies, and their claims, which stay current while the page is open.

import { scry } from "../client.ts";
import { h, messageOf, redraw, title } from "../dom.ts";
import { date, loss, money, status, tone } from "../format.ts";
import { myClaims, myPolicies, type ClaimLine, type PolicyLine } from "../queries.ts";
import type { Page } from "../main.ts";

export const claimsPage: Page = (root, signal) => {
  const policies = h("div", { class: "cards", test: "policies" });
  const claims = h("div", { class: "list", test: "claims" });
  const problem = h("p", { class: "problem", role: "alert" });

  // A list that changes by itself says so to somebody who cannot see it change.
  const said = h("p", { class: "visually-hidden", role: "status", test: "claims-said" });
  title("Your claims");
  root.append(
    said,
    h("div", { class: "heading" },
      h("h1", {}, "Your claims"),
      h("a", { class: "button primary", href: "#/new", test: "lodge" }, "Make a claim")),
    problem,
    claims,
    h("h2", {}, "Your policies"),
    policies);

  // Held for as long as the page is: a claim the desk moves on is redrawn here without a reload.
  // begin-snippet: brindlePortalLiveList
  myClaims(scry)
    .live({ signal })
    .subscribe(
      answer => {
        redraw(claims, ...answer.map(claimLine));
        if (claims.dataset["ready"] === "true") {
          said.textContent = "Your claims have changed.";
        }

        claims.dataset["ready"] = "true";
        if (answer.length === 0) {
          claims.append(h("p", { class: "empty" }, "No claims yet."));
        }
      },
      error => {
        problem.textContent = `Your claims have stopped updating: ${messageOf(error)}`;
      });
  // end-snippet

  myPolicies(scry)
    .toList({ signal })
    .then(
      answer => {
        policies.replaceChildren(...answer.map(policyCard));
        policies.dataset["ready"] = "true";
      },
      error => {
        if (!signal.aborted) {
          problem.textContent = messageOf(error);
        }
      });
};

function claimLine(claim: ClaimLine): HTMLElement {
  return h("a", { class: "row", id: `claim-${claim.id}`, href: `#/claims/${claim.id}`, test: "claim", data: { number: claim.number } },
    h("div", { class: "row-main" },
      h("span", { class: "number" }, claim.number),
      h("span", { class: "summary" }, claim.summary)),
    h("div", { class: "row-side" },
      h("span", { class: "muted" }, `${loss(claim.lossType)} on ${date(claim.lossDate)}`),
      h("span", { class: "amount" }, money(claim.claimed)),
      h("span", { class: `badge ${tone(claim.status)}`, test: "status" }, status(claim.status))));
}

function policyCard(policy: PolicyLine): HTMLElement {
  return h("div", { class: "card", test: "policy" },
    h("div", { class: "card-title" },
      h("span", { class: "number" }, policy.number),
      h("span", { class: `badge ${policy.status === "Active" ? "good" : "quiet"}` }, policy.status)),
    h("div", { class: "card-name" }, policy.cover ?? ""),
    h("dl", { class: "facts" },
      h("dt", {}, "Insured for"), h("dd", {}, money(policy.sumInsured)),
      h("dt", {}, "Excess"), h("dd", {}, money(policy.excess)),
      h("dt", {}, "Runs until"), h("dd", {}, date(policy.endsOn))));
}
