// One claim: where it has got to, who has it, the work and the money, and its files. Read in one
// round trip, and read again whenever the claim's live pulse is not the one on screen.

import { commands, scry } from "../client.ts";
import { arrive, fact, h, markWrong, messageOf, recover, redraw, title, unmark } from "../dom.ts";
import { date, job, kind, loss, money, payment, picture, size, status, steps, tone, when } from "../format.ts";
import { pulse, readClaimFile, type ClaimFile } from "../queries.ts";
import type { Page } from "../main.ts";

type Claim = NonNullable<ClaimFile["claim"]>;
type Document = ClaimFile["documents"][number];

export const claimPage: Page = (root, signal, argument) => {
  const id = Number(argument);
  const body = h("div", { test: "claim-file" });
  const problem = h("p", { class: "problem", role: "alert" });

  // A claim the desk moves on says so to somebody who cannot see the page change.
  const said = h("p", { class: "visually-hidden", role: "status", test: "claim-said" });
  title("Your claim");
  root.append(h("a", { class: "back", href: "#/" }, "← Your claims"), problem, said, body);

  // What the page last drew, as the pulse it was read with. Null until the first read lands.
  let onScreen: string | null = null;
  let reached: Claim["status"] | null = null;

  // The page's own command is waited out, or the write would be read twice: once by the page that
  // sent it and once more when the pulse arrives.
  let writing = false;

  async function read(): Promise<void> {
    try {
      const file = await readClaimFile(scry, id, signal);
      const first = onScreen === null;
      onScreen = JSON.stringify(file.pulse);
      draw(file);
      if (first) {
        arrive(body);
      }
    } catch (error) {
      if (!signal.aborted) {
        problem.textContent = messageOf(error);
      }
    }
  }

  function draw(file: ClaimFile): void {
    const claim = file.claim;
    if (claim === null) {
      // Somebody else's claim and a claim that was never made are answered alike: no row.
      title("No such claim");
      body.replaceChildren(
        h("h1", {}, "No such claim"),
        h("p", { class: "empty", test: "no-claim" }, "There is no such claim of yours."));
      body.dataset["ready"] = "true";
      return;
    }

    title(claim.number);
    if (reached !== null &&
        reached !== claim.status) {
      said.textContent = `This claim is now: ${status(claim.status)}.`;
    }

    reached = claim.status;

    // The page is drawn again whenever the desk moves the claim on, which is no reason for somebody
    // part way through saying why they are withdrawing it to start again.
    const typed = claim.withdrawable ? body.querySelector<HTMLInputElement>("#reason")?.value ?? "" : "";
    redraw(
      body,
      h("div", { class: "heading" },
        h("h1", { test: "number" }, claim.number),
        h("span", { class: `badge ${tone(claim.status)}`, test: "status" }, status(claim.status))),
      h("p", { class: "lede" }, claim.summary),
      tracker(claim),
      h("div", { class: "columns" },
        h("section", { class: "card" },
          h("h2", {}, "About this claim"),
          h("dl", { class: "facts" },
            ...fact("What happened", `${loss(claim.lossType)} on ${date(claim.lossDate)}`),
            ...fact("Where", claim.region ?? "–"),
            ...fact("Claimed", money(claim.claimed)),
            ...fact("Received", when(claim.lodgedAt)),
            ...fact("Handled by", claim.handler ?? "Not yet given to an adjuster", "handler"),
            ...fact("Next word from us by", date(claim.dueAt.slice(0, 10))))),
        h("section", { class: "card" },
          h("h2", {}, "Repairs"),
          list(file.jobs, "No repair work has been arranged.", work =>
            h("li", { test: "job" },
              h("div", {}, h("strong", {}, work.firm ?? "A repair firm"), ` · ${work.trade ?? ""}`),
              h("div", { class: "muted" }, work.scope),
              h("div", {}, work.visitOn === null ? job(work.status) : `${job(work.status)} for ${date(work.visitOn)}`))),
          h("h2", {}, "Payments"),
          list(file.payments, "Nothing has been paid on this claim.", paid =>
            h("li", { test: "payment" },
              h("div", {}, h("strong", {}, money(paid.amount)), ` to ${paid.payee}`),
              h("div", { class: "muted" }, paid.issuedAt === null ? payment(paid.status) : `${payment(paid.status)} ${when(paid.issuedAt)}`))))),
      h("section", { class: "card" },
        h("h2", {}, "Files"),
        file.documents.length === 0
          ? h("p", { class: "empty" }, "No files on this claim.")
          : h("div", { class: "files", test: "files" }, ...file.documents.map(fileCard))),
      withdrawal(claim, typed));
    body.dataset["ready"] = "true";
  }

  function fileCard(file: Document): HTMLElement {
    const open = h("button", { class: "link", type: "button", id: `file-${file.id}`, test: "download", label: `Download ${file.fileName}` }, "Download");
    open.addEventListener("click", () => void download(file, open));
    return h("div", { class: "file", test: "file", data: { name: file.fileName } },
      file.thumbnail === null
        ? h("div", { class: "thumb none" }, kind(file.kind))
        : h("img", { class: "thumb", src: picture(file.thumbnail, "image/png"), alt: `A small picture of ${file.fileName}` }),
      h("div", { class: "file-name" }, file.fileName),
      h("div", { class: "muted" }, `${kind(file.kind)} · ${size(file.size)}`),
      open);
  }

  // The file is fetched when it is asked for, by the row's key, and the server decides again
  // whether this customer is handed it.
  // begin-snippet: brindlePortalDownload
  async function download(file: Document, button: HTMLButtonElement): Promise<void> {
    button.disabled = true;
    try {
      const content = await file.content.open({ signal });
      if (content === null) {
        problem.textContent = `${file.fileName} has no content.`;
        return;
      }

      const bytes = await content.bytes();
      const address = URL.createObjectURL(new Blob([bytes as Uint8Array<ArrayBuffer>], { type: file.contentType }));
      const link = h("a", { href: address });
      link.download = file.fileName;
      document.body.append(link);
      link.click();
      link.remove();

      // Once the browser has had its turn to start saving it.
      setTimeout(() => URL.revokeObjectURL(address), 10_000);
      button.dataset["fetched"] = String(bytes.length);
    } catch (error) {
      problem.textContent = `${file.fileName} could not be fetched: ${messageOf(error)}`;
    } finally {
      button.disabled = false;
      recover(button);
    }
  }
  // end-snippet

  function withdrawal(claim: Claim, typed: string): HTMLElement {
    const reason = h("input", { type: "text", id: "reason", name: "reason", placeholder: "Why the claim is no longer needed" });
    reason.value = typed;
    const wrong = h("p", { class: "field-error", id: "reason-error", test: "withdraw-error", role: "alert" });

    // Off where the server says this claim cannot be withdrawn, with the server's own reason, and
    // off for everything while the desk is frozen.
    const refusal = commands.readOnly ?? claim.whyNotWithdrawable;
    const send = h("button", { class: "button danger", type: "submit", id: "withdraw", test: "withdraw", disabled: !claim.withdrawable || commands.readOnly !== undefined, title: refusal, "aria-describedby": "withdraw-note" }, "Withdraw this claim");
    const form = h("form", { class: "card withdraw" },
      h("h2", {}, "Withdraw"),
      h("p", { class: "muted", id: "withdraw-note", test: "withdraw-note" }, refusal ?? "A claim that is withdrawn is closed, and nothing more is paid on it."),
      h("label", { for: "reason" }, "Reason"),
      reason,
      wrong,
      send);

    form.addEventListener("submit", event => {
      event.preventDefault();
      void withdraw();
    });

    // begin-snippet: brindlePortalWithdraw
    async function withdraw(): Promise<void> {
      wrong.textContent = "";
      unmark(reason);
      send.disabled = true;
      writing = true;
      try {
        const outcome = await commands.send.withdrawClaim({ id: claim.id, reason: reason.value });
        if (outcome.status === "Failed") {
          // A reason too short is an error about one member; a claim closed a moment ago is the
          // policy's refusal. Either way the words are the server's.
          const about = outcome.errors.find(_ => _.member === "reason");
          wrong.textContent = about?.message ?? outcome.error;
          send.disabled = false;
          if (about !== undefined) {
            markWrong(reason, wrong);
            reason.focus();
          }
        }
      } catch (error) {
        wrong.textContent = messageOf(error);
        send.disabled = false;
      } finally {
        writing = false;
      }

      // Read again only where something was written: a form that was refused keeps what was typed
      // into it, and the server's words beside it.
      if (send.disabled) {
        await read();
        arrive(body);
      } else {
        recover(send);
      }
    }
    // end-snippet

    return form;
  }

  // Held once the page has been read. Its first answer is compared like any other: a change made
  // between the page's read and this query being held would otherwise never be shown.
  // begin-snippet: brindlePortalLiveClaim
  const watch = () => pulse(scry, id)
    .liveFirstOrDefault({ signal })
    .subscribe(
      now => {
        if (!writing &&
            onScreen !== null &&
            JSON.stringify(now) !== onScreen) {
          void read();
        }
      },
      error => {
        problem.textContent = `This page has stopped updating: ${messageOf(error)}`;
      });
  // end-snippet

  void read().then(watch);
};

function tracker(claim: Claim): HTMLElement {
  return h("ol", { class: "tracker", test: "tracker", label: "Where this claim has got to" },
    ...steps(claim.status).map(step => {
      let properties: Parameters<typeof h>[1] = { class: `step ${step.state}` };
      if (step.state === "current") {
        properties = { ...properties, current: "step" };
      }

      return h("li", properties, step.name);
    }));
}

function list<T>(rows: readonly T[], none: string, row: (item: T) => HTMLElement): HTMLElement {
  if (rows.length === 0) {
    return h("p", { class: "empty" }, none);
  }

  return h("ul", { class: "plain" }, ...rows.map(row));
}
