// Every query the portal asks, by name. None of them says whose rows it wants: the server narrows
// each source to what the customer who is signed in may read, so a query written here for one
// customer is the same request for every other, and a page cannot ask its way to anybody else's
// claim by changing an id.

import { createBatch, eq, type Scry } from "scry-client";
import type { Sources } from "./scry.generated.ts";

export type Client = Scry<Sources>;

/** The customer's claims, newest first. Held as a live query by the page that lists them. */
// begin-snippet: brindlePortalMyClaims
export const myClaims = (scry: Client) =>
  scry.claim
    .orderByDescending(_ => _.lodgedAt)
    .select(_ => ({
      id: _.id,
      number: _.number,
      status: _.status,
      lossType: _.lossType,
      lossDate: _.lossDate,
      lodgedAt: _.lodgedAt,
      summary: _.summary,
      claimed: _.claimedAmount
    }));
// end-snippet

export type ClaimLine = Awaited<ReturnType<ReturnType<typeof myClaims>["toList"]>>[number];

/** The customer's policies. Asked as a URL, so a browser keeps the answer and is told when it is still current. */
export const myPolicies = (scry: Client) =>
  scry.policy
    .orderBy(_ => _.number)
    .select(_ => ({
      number: _.number,
      cover: _.coverType.name,
      status: _.status,
      sumInsured: _.sumInsured,
      excess: _.excess,
      endsOn: _.endsOn
    }));

export type PolicyLine = Awaited<ReturnType<ReturnType<typeof myPolicies>["toList"]>>[number];

/** Where a loss can have happened: reference data, the same for everybody. */
export const regions = (scry: Client) =>
  scry.region
    .orderBy(_ => _.name)
    .select(_ => ({ id: _.id, name: _.name }));

const header = (scry: Client, id: number) =>
  scry.claim
    .where(_ => eq(_.id, id))
    .select(_ => ({
      id: _.id,
      number: _.number,
      status: _.status,
      lossType: _.lossType,
      lossDate: _.lossDate,
      lodgedAt: _.lodgedAt,
      dueAt: _.dueAt,
      summary: _.summary,
      claimed: _.claimedAmount,
      region: _.region.name,
      handler: _.adjuster.name,
      // Decided by the server, row by row, from the command's own policy: what the button is drawn
      // from, and the words beside it where it is off.
      withdrawable: _.canWithdrawClaim,
      whyNotWithdrawable: _.whyNotWithdrawClaim
    }));

// The photo's small picture comes with the row, as raw bytes beside the JSON. The file itself does
// not: `content` is a handle, and opening it is a request of its own that the server checks again.
// begin-snippet: brindlePortalDocuments
const documents = (scry: Client, id: number) =>
  scry.claimDocument
    .where(_ => eq(_.claimId, id))
    .orderBy(_ => _.uploadedAt)
    .select(_ => ({
      id: _.id,
      fileName: _.fileName,
      kind: _.kind,
      contentType: _.contentType,
      size: _.size,
      uploadedAt: _.uploadedAt,
      thumbnail: _.thumbnail,
      content: _.content
    }));
// end-snippet

const payments = (scry: Client, id: number) =>
  scry.payment
    .where(_ => eq(_.claimId, id))
    .orderBy(_ => _.proposedAt)
    .select(_ => ({
      id: _.id,
      amount: _.amount,
      payee: _.payee,
      status: _.status,
      proposedAt: _.proposedAt,
      issuedAt: _.issuedAt,
      reference: _.reference
    }));

const jobs = (scry: Client, id: number) =>
  scry.repairJob
    .where(_ => eq(_.claimId, id))
    .orderBy(_ => _.id)
    .select(_ => ({
      id: _.id,
      scope: _.scope,
      status: _.status,
      bookedFor: _.bookedFor,
      firm: _.supplier.name,
      trade: _.supplier.trade
    }));

/**
 * A claim in a handful of numbers: everything on its page that can change while it is open. The
 * page holds this as a live query and reads the page again when the numbers are not the ones it drew.
 */
// begin-snippet: brindlePortalPulse
export const pulse = (scry: Client, id: number) =>
  scry.claim
    .where(_ => eq(_.id, id))
    .select(_ => ({
      status: _.status,
      handler: _.adjuster.name,
      documents: _.documents.count(),
      payments: _.payments.count(),
      issued: _.payments.count(payment => eq(payment.status, "Issued")),
      jobs: _.jobs.count(),
      booked: _.jobs.count(job => eq(job.status, "Booked")),
      finished: _.jobs.count(job => eq(job.status, "Completed"))
    }));
// end-snippet

export type Pulse = Awaited<ReturnType<ReturnType<typeof pulse>["first"]>>;

/** A claim's whole page, in one round trip. */
// begin-snippet: brindlePortalClaimFile
export async function readClaimFile(scry: Client, id: number, signal?: AbortSignal) {
  const batch = createBatch(scry);
  const claim = batch.add(_ => header(_, id).firstOrDefault());
  const files = batch.add(_ => documents(_, id).toList());
  const paid = batch.add(_ => payments(_, id).toList());
  const work = batch.add(_ => jobs(_, id).toList());
  const now = batch.add(_ => pulse(_, id).firstOrDefault());
  await batch.send(signal);
  return {
    claim: await claim,
    documents: await files,
    payments: await paid,
    jobs: await work,
    pulse: await now
  };
}
// end-snippet

export type ClaimFile = Awaited<ReturnType<typeof readClaimFile>>;

/** What the lodge form offers: the customer's policies and the regions, in one round trip. */
export async function readLodgeForm(scry: Client, signal?: AbortSignal) {
  const batch = createBatch(scry);
  const policies = batch.add(_ => myPolicies(_).toList());
  const places = batch.add(_ => regions(_).toList());
  await batch.send(signal);
  return { policies: await policies, regions: await places };
}

/** Every query above, as the request it sends: what `test/queries.test.ts` holds still. */
export function everyRequest(scry: Client): Record<string, unknown> {
  return {
    myClaims: myClaims(scry).toRequest(),
    myPolicies: myPolicies(scry).toRequest(),
    regions: regions(scry).toRequest(),
    header: header(scry, 7).toRequest(),
    documents: documents(scry, 7).toRequest(),
    payments: payments(scry, 7).toRequest(),
    jobs: jobs(scry, 7).toRequest(),
    pulse: pulse(scry, 7).toRequest()
  };
}
