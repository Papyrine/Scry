// How the portal words things. Nothing here touches the page or the network, so it is tested as it is.

import type { ClaimStatus, DocumentKind, JobStatus, LossType, PaymentStatus } from "./scry.generated.ts";

const pounds = new Intl.NumberFormat("en-GB", { style: "currency", currency: "GBP" });
const day = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric", timeZone: "UTC" });
const moment = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" });

/** A decimal as the server wrote it, as money. A value the customer is not shown is a dash. */
export function money(amount: string | null): string {
  if (amount === null) {
    return "–";
  }

  return pounds.format(Number(amount));
}

/** A date with no time of day, which is the same day wherever it is read. */
export function date(value: string | null): string {
  if (value === null) {
    return "–";
  }

  return day.format(new Date(`${value}T00:00:00Z`));
}

/** A moment, in the reader's own time. */
export function when(value: string | null): string {
  if (value === null) {
    return "–";
  }

  return moment.format(new Date(value));
}

export function size(bytes: bigint): string {
  const count = Number(bytes);
  if (count < 1024) {
    return `${count} B`;
  }

  if (count < 1024 * 1024) {
    return `${Math.round(count / 1024)} KB`;
  }

  return `${(count / (1024 * 1024)).toFixed(1)} MB`;
}

const losses: Record<LossType, string> = {
  Storm: "Storm damage",
  Fire: "Fire",
  Theft: "Theft",
  Collision: "Collision",
  Water: "Water damage",
  Liability: "Liability"
};

export const loss = (type: LossType): string => losses[type];

const statuses: Record<ClaimStatus, string> = {
  Lodged: "Received",
  Assessing: "Being assessed",
  Approved: "Approved",
  Declined: "Declined",
  Settled: "Settled",
  Withdrawn: "Withdrawn"
};

/** A claim's status in the customer's words, which are not the desk's. */
export const status = (value: ClaimStatus): string => statuses[value];

/** Which colour a status wears. */
export function tone(value: ClaimStatus): "calm" | "good" | "bad" | "quiet" {
  switch (value) {
    case "Lodged":
    case "Assessing":
      return "calm";
    case "Approved":
    case "Settled":
      return "good";
    case "Declined":
      return "bad";
    case "Withdrawn":
      return "quiet";
  }
}

export interface Step {
  readonly name: string;
  readonly state: "done" | "current" | "ahead";
}

const road: readonly ClaimStatus[] = ["Lodged", "Assessing", "Approved", "Settled"];

/**
 * Where a claim is on its way: the four stops of a claim that is paid, each behind, here or ahead.
 * A claim that was declined or withdrawn left the road, so it has two stops: received, and how it ended.
 */
export function steps(value: ClaimStatus): readonly Step[] {
  if (value === "Declined" ||
      value === "Withdrawn") {
    return [
      { name: statuses.Lodged, state: "done" },
      { name: statuses[value], state: "current" }
    ];
  }

  const at = road.indexOf(value);
  return road.map((stop, index) => {
    let state: Step["state"] = "ahead";
    if (index < at ||
        value === "Settled") {
      state = "done";
    } else if (index === at) {
      state = "current";
    }

    return { name: statuses[stop], state };
  });
}

const paymentWords: Record<PaymentStatus, string> = {
  Proposed: "Being arranged",
  Approved: "Approved, not yet sent",
  Issued: "Sent",
  Failed: "Could not be sent"
};

export const payment = (value: PaymentStatus): string => paymentWords[value];

const jobWords: Record<JobStatus, string> = {
  Offered: "Offered to the firm",
  Accepted: "Accepted by the firm",
  Booked: "Booked",
  Completed: "Finished",
  Cancelled: "Cancelled"
};

export const job = (value: JobStatus): string => jobWords[value];

const kinds: Record<DocumentKind, string> = {
  Photo: "Photo",
  Quote: "Quote",
  Invoice: "Invoice",
  AssessorReport: "Assessor's report",
  Letter: "Letter"
};

export const kind = (value: DocumentKind): string => kinds[value];

/** Bytes as a `data:` address, which is how the page draws a picture it was sent. */
export function picture(bytes: Uint8Array, contentType: string): string {
  let text = "";
  for (const byte of bytes) {
    text += String.fromCharCode(byte);
  }

  return `data:${contentType};base64,${btoa(text)}`;
}
