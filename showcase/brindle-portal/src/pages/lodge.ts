// Making a claim. Every rule is the server's, and each thing wrong comes back named for the field, or
// the line, it is about. The form checks one thing itself, a date left empty, since that is not a
// value the client can write into a command at all.

import type { OutcomeError } from "scry-client";
import { commands, scry } from "../client.ts";
import { h, markWrong, messageOf, recover, title, unmark } from "../dom.ts";
import { loss } from "../format.ts";
import { readLodgeForm } from "../queries.ts";
import { LossType } from "../scry.generated.ts";
import type { Page } from "../main.ts";

export const lodgePage: Page = (root, signal) => {
  const policy = h("select", { id: "policyNumber", name: "policyNumber" });
  const region = h("select", { id: "regionId", name: "regionId" });
  const lossType = h("select", { id: "lossType", name: "lossType" },
    ...LossType.map(type => h("option", { value: type }, loss(type))));
  const lossDate = h("input", { id: "lossDate", name: "lossDate", type: "date" });
  const summary = h("input", { id: "summary", name: "summary", type: "text", placeholder: "What happened, in a sentence" });
  const lines = h("div", { class: "lines", test: "lines" });
  const problem = h("p", { class: "problem", test: "form-error", role: "alert" });
  const send = h("button", { class: "button primary", type: "submit", test: "send", disabled: true }, "Send the claim");

  const form = h("form", { class: "card form", test: "lodge-form" },
    field("policyNumber", "Policy", policy),
    field("regionId", "Where it happened", region),
    field("lossType", "What kind of loss", lossType),
    field("lossDate", "When it happened", lossDate),
    field("summary", "Summary", summary),
    h("div", { class: "field", role: "group", "aria-labelledby": "items-label", data: { member: "items" } },
      h("span", { class: "label", id: "items-label" }, "What was lost or damaged"),
      lines,
      h("p", { class: "field-error", id: "items-error", role: "alert" }),
      h("button", { class: "link", type: "button", test: "add-line", click: () => addLine() }, "Add another line")),
    problem,
    h("div", { class: "actions" },
      send,
      h("a", { class: "button", href: "#/" }, "Cancel")));

  title("Make a claim");
  root.append(
    h("a", { class: "back", href: "#/" }, "← Your claims"),
    h("h1", {}, "Make a claim"),
    form);

  function addLine(): void {
    const index = lines.children.length;
    lines.append(
      h("div", { class: "line", test: "line" },
        h("input", { type: "text", name: "item", label: `Item ${index + 1}`, placeholder: "What it is" }),
        h("input", { type: "text", name: "amount", label: `Amount for item ${index + 1}`, placeholder: "0.00" }),
        h("p", { class: "field-error", id: `line-${index + 1}-error`, role: "alert" })));
  }

  addLine();

  // What this customer may send is the server's word. While the desk is frozen nothing is taken,
  // and the form says so in the server's words before anything is typed.
  function offer(): void {
    send.disabled = !commands.can("lodgeClaim");
    if (commands.readOnly !== undefined) {
      problem.textContent = commands.readOnly;
    }
  }

  const stop = commands.onCapabilitiesChanged(offer);
  signal.addEventListener("abort", stop);

  Promise.all([readLodgeForm(scry, signal), commands.ready]).then(
    ([offered]) => {
      policy.replaceChildren(...offered.policies
        .filter(_ => _.status === "Active")
        .map(_ => h("option", { value: _.number }, `${_.number} · ${_.cover ?? ""}`)));
      region.replaceChildren(...offered.regions.map(_ => h("option", { value: String(_.id) }, _.name)));
      offer();
      form.dataset["ready"] = "true";
    },
    error => {
      if (!signal.aborted) {
        problem.textContent = messageOf(error);
      }
    });

  form.addEventListener("submit", event => {
    event.preventDefault();
    void lodge();
  });

  // begin-snippet: brindlePortalLodge
  async function lodge(): Promise<void> {
    clear();
    if (lossDate.value === "") {
      show([{ message: "Say when it happened.", member: "lossDate" }], "");
      return;
    }

    send.disabled = true;
    const rows = [...lines.querySelectorAll<HTMLElement>(".line")];
    try {
      const outcome = await commands.send.lodgeClaim({
        policyNumber: policy.value,
        regionId: Number(region.value),
        lossType: lossType.value as LossType,
        lossDate: lossDate.value,
        summary: summary.value,
        items: rows.map(_ => _.querySelector<HTMLInputElement>("[name=item]")!.value),
        amounts: rows.map(_ => amount(_.querySelector<HTMLInputElement>("[name=amount]")!.value))
      });
      if (outcome.status === "Completed") {
        // The handler's answer: the new claim's key, which is its page's address.
        location.hash = `#/claims/${outcome.result.id}`;
        return;
      }

      show(outcome.status === "Failed" ? outcome.errors : [], outcome.status === "Pending" ? "" : outcome.error);
    } catch (error) {
      // Refused before it ran: not this customer's policy, say. Nothing was written.
      problem.textContent = messageOf(error);
    }

    send.disabled = false;
    recover(send);
  }
  // end-snippet

  // Each error beside what it is about: a line where it names one, a field where it names that,
  // and above the button where it is about the form as a whole. The first of them to have a box is
  // where whoever sent the form is put, to start on.
  // begin-snippet: brindlePortalErrors
  function show(errors: readonly OutcomeError[], whole: string): void {
    const general: string[] = [];
    for (const error of errors) {
      const slot = place(error);
      if (slot === null) {
        general.push(error.message);
      } else {
        // A line can be wrong twice: what it is, and what it cost.
        slot.textContent = [slot.textContent, error.message].filter(_ => _ !== "").join(" ");
        const box = slot.parentElement!.querySelector(error.member === "amounts" ? "[name=amount]" : "input, select");
        if (box !== null) {
          markWrong(box, slot);
        }
      }
    }

    if (errors.length === 0) {
      general.push(whole);
    }

    problem.textContent = general.join(" ");
    form.querySelector<HTMLElement>("[aria-invalid]")?.focus();
  }

  function place(error: OutcomeError): Element | null {
    if (error.member === undefined) {
      return null;
    }

    if (error.index !== undefined &&
        (error.member === "items" || error.member === "amounts")) {
      return lines.children[error.index]?.querySelector(".field-error") ?? null;
    }

    const member = error.member === "amounts" ? "items" : error.member;
    return form.querySelector(`[data-member="${member}"] > .field-error`);
  }
  // end-snippet

  function clear(): void {
    problem.textContent = "";
    for (const slot of form.querySelectorAll(".field-error")) {
      slot.textContent = "";
    }

    for (const box of form.querySelectorAll("[aria-invalid]")) {
      unmark(box);
    }
  }
};

// An amount left empty, or not a number, is sent as nothing, and the server says what is wrong with nothing.
function amount(text: string): string {
  const trimmed = text.trim().replace(/^£/, "").replaceAll(",", "");
  if (/^\d+(\.\d+)?$/.test(trimmed)) {
    return trimmed;
  }

  return "0";
}

function field(member: string, label: string, control: HTMLElement): HTMLElement {
  return h("div", { class: "field", data: { member } },
    h("label", { for: member }, label),
    control,
    h("p", { class: "field-error", id: `${member}-error`, role: "alert" }));
}
