// Commands: writes, sent as messages the server binds into its own classes, decides by its own
// policies and hands to a handler. A command the server handles in its request answers with its
// outcome once the handler returns; one a dispatcher carries past the server's window answers pending,
// streams its outcome on the same response, and is asked for again by its id when that response ends
// first. Either is followed here until it lands, and listed as pending work for a screen to show once
// the sender has stopped waiting. A refusal is not an outcome: a command the
// server would not accept never ran, so sending it throws, as a query the server refuses does. The
// same rules as the C# client's ScryClient.Commands.

import { CommandRequest, CommandStatus as ReceiptStatus, type CommandError } from "../wire.ts";
import type { CommandInfo, MemberInfo } from "../runtime/schema.ts";
import type * as scry from "../runtime/types.ts";
import { camelCase } from "../runtime/naming.ts";
import { ScryNotServedError, ScryPermissionError, ScryRequestError, ScryStaleClientError, ScryWireError } from "../errors.ts";
import { serializeAcknowledgement, serializeCommand } from "../request/json.ts";
import { parseJson, RawNumber, type Json } from "../response/json.ts";
import { Decoder, valuePlan, type Plan, type PlanMember } from "../response/decode.ts";
import { commandErrorsIn, isObject } from "../response/refusal.ts";
import { backoff, wait, type RetryPolicy } from "../query/live.ts";
import { clientOf, type Answer, type ClientState, type Transport } from "../query/query.ts";
import type { Plain } from "../query/operators.ts";
import { writePayload } from "./payload.ts";
import { partsOf, refusedFiles } from "./upload.ts";

/**
 * Where a command is: decided, still being handled, or lost track of. The wire's CommandStatus has no
 * unknown: a server never says it lost a command, which is something only a client can find.
 */
export type CommandOutcomeStatus = "Completed" | "Failed" | "Pending" | "Unknown";

interface Sent<R> {
  /** The command's name on the wire. */
  readonly command: string;
  /** The id this client gave it, which its receipts carry and a pending one is asked for again by. */
  readonly id: string;
  /** The final outcome: this outcome itself, where it is final. Never rejects. */
  readonly completion: Promise<FinalOutcome<R>>;
}

/** Handled, with what the handler answered with. */
export interface CompletedOutcome<R> extends Sent<R> {
  readonly status: "Completed";
  readonly result: R;
}

/**
 * Not done: the handler refused or failed, the target was gone by the time the command arrived, or the
 * payload broke the command's own rules and nothing ran. The reason is the one the server chose to show.
 */
export interface FailedOutcome<R> extends Sent<R> {
  readonly status: "Failed";
  /** Everything that was wrong, in one message: shown where nothing finer is. */
  readonly error: string;
  /** What was wrong, error by error, where the server said: empty where `error` says all there is. */
  readonly errors: readonly OutcomeError[];
}

/**
 * One thing wrong with a command, for a form to show beside the field it is about, or above them all
 * where it is about none.
 */
export interface OutcomeError {
  readonly message: string;
  /** The payload member it is about, by the name the payload is written with here: `name`, not `Name`. */
  readonly member?: string;
  /** The element of a list member it is about, counted from zero. */
  readonly index?: number;
}

/**
 * The connection the command was answered on ended, and the server no longer holds its outcome, or
 * would not answer for it when asked again. It may have run.
 */
export interface UnknownOutcome<R> extends Sent<R> {
  readonly status: "Unknown";
  readonly error: string;
}

/** Still being handled when the sender stopped waiting; listed as pending work until it lands. */
export interface PendingOutcome<R> extends Sent<R> {
  readonly status: "Pending";
}

export type FinalOutcome<R> = CompletedOutcome<R> | FailedOutcome<R> | UnknownOutcome<R>;

/** What sending a command came to. */
export type CommandOutcome<R> = FinalOutcome<R> | PendingOutcome<R>;

/** A command that did not complete, thrown by `resultOf` with its outcome. */
export class ScryCommandFailedError extends Error {
  readonly outcome: FailedOutcome<unknown> | UnknownOutcome<unknown>;

  constructor(outcome: FailedOutcome<unknown> | UnknownOutcome<unknown>) {
    super(outcome.error);
    this.name = "ScryCommandFailedError";
    this.outcome = outcome;
  }
}

/**
 * The result of a completed command. Throws `ScryCommandFailedError` where it failed or its outcome is
 * unknown, and an `Error` where it is still pending: await its `completion` first to wait for it.
 */
export function resultOf<R>(outcome: CommandOutcome<R>): R {
  if (outcome.status === "Completed") {
    return outcome.result;
  }

  if (outcome.status === "Pending") {
    throw new Error(`${outcome.command} is still pending: await its completion for the outcome.`);
  }

  throw new ScryCommandFailedError(outcome);
}

/** A command listed as pending work: from the moment it went pending until its outcome has been seen. */
export interface PendingCommand {
  readonly command: string;
  readonly id: string;
  /** The source a targeted command acts on. */
  readonly target: string | undefined;
  /** The target's key, as the payload gave it. */
  readonly keys: readonly unknown[];
  /**
   * What to call the command where a person sees it: what `labels` makes of its payload, or else its
   * name and the row it acts on, such as "SetEmployeeStatus · Employee 3".
   */
  readonly label: string;
  readonly sent: Date;
  readonly finished: Date | undefined;
  readonly status: CommandOutcomeStatus;
  readonly error: string | undefined;
  readonly completion: Promise<FinalOutcome<unknown>>;
  /**
   * True where these commands did not send it: the server's mailbox listed it as one the same caller
   * sent from somewhere else, which is another tab, another machine, or this page before it was
   * reloaded. See `followMailbox`. Its keys are then the wire's values, and its result is read as the
   * description says where the description has the command.
   */
  readonly sentElsewhere: boolean;
}

export interface CommandsOptions<C = unknown> {
  /**
   * How long sending waits for a command's outcome before answering it as pending and listing it as
   * pending work, in milliseconds. Three seconds unless set; `Infinity` waits however long it takes.
   * Counted from the send, whichever way the server handles the command: one it handles in the
   * request is not answered until its handler returns. A refusal that takes longer than this to
   * arrive is no longer thrown: the command is pending by then, and ends `Failed` with the reason.
   */
  readonly wait?: number;
  /** When a pending command is asked for again after its connection ends. By default at once, then backing off to thirty seconds. */
  readonly retry?: RetryPolicy;
  /** How long a completed command stays listed after its outcome arrives, in milliseconds. Eight seconds unless set. */
  readonly completedLinger?: number;
  /**
   * Whether the server is told, by itself, that an outcome reached these commands: each one surfaced
   * here, whether it was the first answer to a command sent here, came at the end of following one,
   * or was told by the mailbox. On unless set. Off, nothing is acknowledged until the application
   * calls `acknowledge`, for one that counts an outcome as delivered only once a person has seen it.
   * An outcome nobody acknowledges is told again to every client of the caller that follows the
   * mailbox, each time one connects, until the server gives up keeping it.
   */
  readonly acknowledgeOutcomes?: boolean;
  /**
   * What each kind of command is called in pending work, as its `label`, by its TypeScript name. Each
   * is made from the payload, read as the description says. For a command sent from somewhere else,
   * the payload is the one the mailbox kept. A command with no label, one whose label throws, or one
   * whose payload cannot be read is called by its name and the row it acts on.
   */
  readonly labels?: Labels<C>;
}

/** A label for each command, by its TypeScript name: a function of the payload it was sent with. */
export type Labels<C> = {
  readonly [K in keyof C as C[K] extends scry.CommandTypes<unknown, unknown> ? K : never]?: (payload: PayloadOf<C[K]>) => string;
};

export interface SendOptions {
  /**
   * Stops waiting, and never the command: its request goes on, and the server finishes what it
   * accepted. A command whose outcome had not arrived goes on being followed as pending work,
   * including one the server had not yet answered at all, which ends there `Failed` if the server
   * turns out to have refused it. Already aborted, nothing is sent. The files a command carries go on
   * being sent too, since a page is not told when the last of them has gone.
   */
  readonly signal?: AbortSignal;
}

type PayloadOf<T> = T extends scry.CommandTypes<infer P, unknown> ? P : never;
type ResultOf<T> = T extends scry.CommandTypes<unknown, infer R> ? R : never;

type Written<T> =
  T extends null ? null :
  T extends readonly (infer E)[] ? readonly Written<E>[] :
  T extends scry.CommandFile ? scry.Upload :
  Plain<T>;

/**
 * A payload as it may be written: each value as a query's constant may be, so a date as a `Date` or
 * its text, a decimal as a number or its text, and a [Flags] value as its names. A file is given as an
 * `Upload`, such as the `File` a page's file box holds.
 */
export type PayloadInput<P> = { [K in keyof P]: Written<P[K]> };

/** One function per command, by its TypeScript name. A capability is read, never sent, so has none. */
export type Senders<C> = {
  readonly [K in keyof C as C[K] extends scry.CommandTypes<unknown, unknown> ? K : never]:
    (payload: PayloadInput<PayloadOf<C[K]>>, options?: SendOptions) => Promise<CommandOutcome<ResultOf<C[K]>>>;
};

interface Request {
  readonly name: string;
  readonly info: CommandInfo;
  readonly id: string;
  readonly payload: Record<string, unknown>;
  /** The payload as it travels. */
  readonly written: string;
}

// A command listed from the mailbox, until its outcome arrives or it leaves the mailbox without one.
interface Adopted {
  readonly entry: Mutable<PendingCommand>;
  readonly land: (outcome: FinalOutcome<unknown>) => void;
  withdrawn: boolean;
}

// How many of its own finished commands a client remembers, to know one the mailbox lists as its own
// rather than as another client's.
const rememberedOutcomes = 1024;

interface Receipt {
  readonly status: (typeof ReceiptStatus)[number];
  readonly result: Json | undefined;
  readonly error: string | undefined;
  readonly errors: readonly CommandError[] | undefined;
}

type Mutable<T> = { -readonly [K in keyof T]: T[K] };

const elsewhereMessage = "Its outcome was read by another of this caller's clients.";
const closedMessage = "The commands were closed before the command's outcome arrived.";
const unansweredMessage = "The command's connection ended before the server answered it, so whether it was accepted is unknown.";

export class ScryCommands<C> {
  /** Sends a command, answering with its outcome, or as pending where the server is still handling it. */
  readonly send: Senders<C>;
  readonly #client: ClientState;
  readonly #wait: number;
  readonly #retry: RetryPolicy;
  readonly #linger: number;
  readonly #closing = new AbortController();
  readonly #following = new Set<Promise<unknown>>();
  #capabilities: ReadonlySet<string> | undefined;
  #refused: ReadonlyMap<string, string> = new Map();
  #readOnly: string | undefined;
  #first: Promise<void> | undefined;
  readonly #capabilityListeners = new Set<() => void>();
  readonly #pending: Mutable<PendingCommand>[] = [];
  readonly #pendingListeners = new Set<() => void>();
  readonly #lingering = new Set<ReturnType<typeof setTimeout>>();
  readonly #acknowledgeOutcomes: boolean;
  readonly #labels: { readonly [name: string]: ((payload: never) => string) | undefined };
  readonly #sending = new Set<string>();
  // How the mailbox said a command still being followed here ended. Its follower is left to say so,
  // and is handed this where it loses track of the command instead.
  readonly #overheard = new Map<string, Receipt>();
  readonly #settled = new Set<string>();
  readonly #adopted = new Map<string, Adopted>();
  // Whether the server keeps a mailbox for this caller: unknown until it says, through its capabilities
  // or by answering for one.
  #mailboxKept: boolean | undefined;
  #mailboxFirst: Promise<void> | undefined;
  #mailboxReading: Promise<void> | undefined;

  constructor(sources: object, options: CommandsOptions<C> = {}) {
    this.#client = clientOf(sources);
    this.#wait = options.wait ?? 3000;
    this.#retry = options.retry ?? this.#client.options.retry ?? backoff;
    this.#linger = options.completedLinger ?? 8000;
    this.#acknowledgeOutcomes = options.acknowledgeOutcomes ?? true;
    this.#labels = options.labels ?? {};
    if (this.#wait < 0) {
      throw new Error("wait must not be negative.");
    }

    const send: Record<string, unknown> = {};
    for (const name of Object.keys(this.#client.schema.commands)) {
      send[name] = (payload: unknown, sendOptions?: SendOptions) => this.#send(name, payload, sendOptions?.signal);
    }

    this.send = send as Senders<C>;
  }

  /**
   * Whether this caller may send the command at all, or holds the capability, as the server last said.
   * Advisory: the server decides again on every command, and a targeted one's rows are decided by the
   * `can{Name}` member its target carries. False until the server has answered, which the first call
   * starts.
   */
  can(command: keyof C & string): boolean {
    const known = this.#capabilities;
    const name = this.#nameOf(command);
    if (known === undefined) {
      void this.ready;
      return false;
    }

    return name !== undefined && known.has(name);
  }

  /**
   * Why this caller may not send the command at all, or does not hold the capability, as the server
   * last said: the reason its policy gave, or the server's default where it gave none. Undefined where
   * the caller may, and until the server has answered, which the first call starts. A targeted one's
   * rows say why not apart from this, by the `whyNot{Name}` member its target carries.
   */
  whyNot(command: keyof C & string): string | undefined {
    const name = this.#nameOf(command);
    if (this.#capabilities === undefined) {
      void this.ready;
      return undefined;
    }

    if (name === undefined) {
      return undefined;
    }

    return this.#refused.get(name);
  }

  /**
   * Why the server takes no commands right now, as it last said: the reason its host's read-only policy
   * gave. Undefined where it takes them, and until it has answered, which the first read starts. Every
   * command it refuses for it reads the same reason from `whyNot`, and a row's `whyNot{Name}` too; this
   * is the one place to read it for the server as a whole, as a banner would. A command refused for it
   * is a failed outcome, after which the client reads this again.
   */
  get readOnly(): string | undefined {
    if (this.#capabilities === undefined) {
      void this.ready;
    }

    return this.#readOnly;
  }

  // A command and a capability never share a name, which the server and the generator both refuse.
  #nameOf(command: string): string | undefined {
    return this.#client.schema.commands[command]?.name ?? this.#client.schema.capabilities?.[command]?.name;
  }

  /** Settles once the server has first said what this caller may send, or could not be asked. Never rejects. */
  get ready(): Promise<void> {
    this.#first ??= this.#readCapabilities(undefined).then(() => {}, () => {});
    return this.#first;
  }

  /** Calls the listener whenever what this caller may send changes, the first answer included. Returns its removal. */
  onCapabilitiesChanged(listener: () => void): () => void {
    this.#capabilityListeners.add(listener);
    return () => this.#capabilityListeners.delete(listener);
  }

  /** Asks the server again what this caller may send. Done after a denial too. */
  refreshCapabilities(signal?: AbortSignal): Promise<void> {
    return this.#readCapabilities(signal);
  }

  /** What is listed as pending work, oldest first: each command from going pending until its outcome has been seen. */
  get pending(): readonly PendingCommand[] {
    return this.#pending.map(_ => ({ ..._ }));
  }

  /** Calls the listener whenever pending work is listed, changes, or leaves. Returns its removal. */
  onPendingChanged(listener: () => void): () => void {
    this.#pendingListeners.add(listener);
    return () => this.#pendingListeners.delete(listener);
  }

  /** Drops every listed command that is no longer pending. A completed one leaves on its own; a failed or unknown one waits for this. */
  clearFinished(): void {
    const before = this.#pending.length;
    this.#remove(_ => _.status !== "Pending");
    if (this.#pending.length !== before) {
      this.#tell(this.#pendingListeners);
    }
  }

  /**
   * Stops following every pending command and the mailbox, each command ending unknown, ends each
   * connection, and settles once each has. A command a bus carries is not stopped: its worker finishes it whether
   * anyone is still asking. One the server was handling in its request is, since its connection ended.
   */
  async close(): Promise<void> {
    this.#closing.abort();
    await Promise.all([...this.#following, this.#mailboxReading]);
    for (const timer of this.#lingering) {
      clearTimeout(timer);
    }

    this.#lingering.clear();
  }

  /**
   * Follows the caller's command mailbox, where the server keeps one: the commands still being handled
   * and the outcomes not yet acknowledged, whichever of the caller's clients sent them, which is
   * another tab, another machine, or this page before it was reloaded. Each is listed in `pending` as
   * `sentElsewhere` and completes there when its outcome arrives. One connection, kept open and asked
   * for again under the retry policy until the commands are closed; calling this again while it is
   * followed starts nothing.
   *
   * Settles once the mailbox has been read for the first time. Rejects where the server keeps no
   * mailbox, the caller has no name to keep one under, or the transport cannot read one; the mailbox
   * is then not followed, and this can be called again.
   */
  followMailbox(): Promise<void> {
    if (this.#closing.signal.aborted) {
      return Promise.reject(new Error("These commands have been closed."));
    }

    const transport = this.#client.options.transport;
    if (transport?.mailbox === undefined) {
      return Promise.reject(new Error("This client's transport does not read a command mailbox: httpTransport() does."));
    }

    if (this.#mailboxFirst === undefined) {
      let read!: () => void;
      let refuse!: (error: unknown) => void;
      const first = new Promise<void>((resolve, reject) => {
        read = resolve;
        refuse = reject;
      });

      // Awaited by whoever asked, and handled here too: one nobody awaits is not an unhandled rejection.
      first.catch(() => {});
      this.#mailboxFirst = first;
      this.#mailboxReading = this.#readMailbox(transport, read, error => {
        this.#mailboxFirst = undefined;
        refuse(error);
      });
    }

    return this.#mailboxFirst;
  }

  /**
   * Tells the server that the outcomes of these commands reached this caller, so it does not tell them
   * again. What an application calls where `acknowledgeOutcomes` is off. An id that is not the
   * caller's, or has not finished, changes nothing.
   */
  async acknowledge(ids: Iterable<string>, signal?: AbortSignal): Promise<void> {
    if (this.#closing.signal.aborted) {
      throw new Error("These commands have been closed.");
    }

    const transport = this.#client.options.transport;
    if (transport?.acknowledge === undefined) {
      throw new Error("This client's transport does not acknowledge command outcomes: httpTransport() does.");
    }

    const named = [...new Set(ids)];
    if (named.length === 0) {
      return;
    }

    await transport.acknowledge(serializeAcknowledgement({ version: CommandRequest.CurrentVersion, ids: named }), signal);
  }

  async #readMailbox(transport: Transport, read: () => void, unfollow: (error: unknown) => void): Promise<void> {
    const signal = this.#closing.signal;
    let failures = 0;
    let quietSince = Date.now();
    try {
      while (!signal.aborted) {
        let failure: unknown;
        let documents: AsyncIterator<Answer> | undefined;
        try {
          documents = transport.mailbox!(signal)[Symbol.asyncIterator]();
          while (true) {
            const next = await nextOf(documents, signal);
            if (next.done === true) {
              break;
            }

            failures = 0;
            quietSince = Date.now();
            this.#mailboxKept = true;
            await this.#deliver(next.value);
            read();
          }
        } catch (error) {
          if (signal.aborted) {
            break;
          }

          // A refusal asking again would meet again: no mailbox, no caller, not allowed. One reader too
          // many is not that: the place a cut connection held is given back.
          if (wasRefused(error) &&
              !(error instanceof ScryRequestError && error.code === "CommandLimit")) {
            unfollow(error);
            return;
          }

          failure = error;
        } finally {
          done(documents);
        }

        if (signal.aborted) {
          break;
        }

        // Ended, or cut: read again, from the whole mailbox, which is what a connection opens with.
        const delay = this.#retry({ retries: failures, quietFor: Date.now() - quietSince, failure });
        if (delay === undefined) {
          unfollow(failure ?? new Error("The mailbox's connection ended, and the retry policy declined to open it again."));
          return;
        }

        failures++;
        if (delay > 0) {
          await wait(delay, signal);
        }
      }
    } catch (error) {
      // A transport that threw where it should have answered.
      if (!signal.aborted) {
        unfollow(error);
        return;
      }
    }

    // Closed. Nothing more will be heard of what was listed from the mailbox: each ends unknown here.
    unfollow(new Error("These commands have been closed."));
    for (const id of [...this.#adopted.keys()]) {
      this.#withdraw(id, closedMessage);
    }
  }

  // One document: what changed, or, where it is whole, everything there is.
  async #deliver(answer: Answer): Promise<void> {
    this.#client.observe(answer.stamp, answer.wireVersion);
    const json = answer.json ?? parseJson(answer.text ?? "");
    if (!isObject(json) ||
        !Array.isArray(json["entries"])) {
      throw new ScryWireError("The mailbox was answered with a document this client cannot read.");
    }

    if (typeof json["stamp"] === "string") {
      this.#client.observe(json["stamp"]);
    }

    const reached: string[] = [];
    const listed = new Set<string>();
    for (const entry of json["entries"]) {
      if (!isObject(entry) ||
          typeof entry["id"] !== "string" ||
          typeof entry["command"] !== "string") {
        continue;
      }

      const id = entry["id"];
      listed.add(id);
      if (entry["acknowledged"] === true) {
        this.#withdraw(id, elsewhereMessage);
        continue;
      }

      const told = entry["receipt"];
      if (told === undefined) {
        continue;
      }

      const receipt = this.#receipt({ json: told });

      // Its own follower has it, and acknowledges it when it lands.
      if (this.#sending.has(id)) {
        if (receipt.status !== "Pending") {
          this.#overheard.set(id, receipt);
        }

        continue;
      }

      // Already shown here, by the answer the command itself was given.
      if (this.#settled.has(id)) {
        if (receipt.status !== "Pending") {
          reached.push(id);
        }

        continue;
      }

      if (this.#adopt(id, entry, receipt)) {
        reached.push(id);
      }
    }

    // A whole mailbox that no longer lists a command adopted here: acknowledged elsewhere, or given up
    // on, while this client was not connected to hear it.
    if (json["whole"] === true) {
      for (const id of [...this.#adopted.keys()]) {
        if (!listed.has(id)) {
          this.#withdraw(id, elsewhereMessage);
        }
      }
    }

    if (this.#acknowledgeOutcomes) {
      await this.#quietlyAcknowledge(reached);
    }
  }

  // Lists a command another client sent, and completes it where its outcome is in hand. True where an
  // outcome was surfaced, which is what there is to acknowledge.
  #adopt(id: string, listing: { readonly [key: string]: Json | undefined }, receipt: Receipt): boolean {
    const command = listing["command"] as string;
    // Read as the description says, where this client was generated with the command at all.
    const described = Object.entries(this.#client.schema.commands).find(([, _]) => _.name === command);
    const info = described?.[1];
    let held = this.#adopted.get(id);
    if (held === undefined) {
      let land!: (outcome: FinalOutcome<unknown>) => void;
      const completion = new Promise<FinalOutcome<unknown>>(resolve => {
        land = resolve;
      });
      const accepted = listing["accepted"];
      const target = typeof listing["target"] === "string" ? listing["target"] : undefined;
      const listed = listing["keys"];
      const keys = Array.isArray(listed) ? listed.map(plain) : [];
      const payload = listing["payload"];
      const entry: Mutable<PendingCommand> = {
        command,
        id,
        target,
        keys,
        label: this.#label(described?.[0], info, target, keys, () => payload),
        sent: typeof accepted === "string" ? new Date(accepted) : new Date(),
        finished: undefined,
        status: "Pending",
        error: undefined,
        completion,
        sentElsewhere: true
      };
      const adopted: Adopted = { entry, land, withdrawn: false };
      held = adopted;
      this.#adopted.set(id, adopted);
      this.#pending.push(entry);
      this.#tell(this.#pendingListeners);
      void completion.then(outcome => {
        if (!adopted.withdrawn) {
          this.#finish(entry, outcome);
        }
      });
    }

    if (receipt.status === "Pending") {
      return false;
    }

    this.#adopted.delete(id);
    this.#remember(id);
    if (receipt.status === "Completed") {
      held.land(finalOf(command, id, { status: "Completed", result: this.#resultElsewhere(info, receipt.result) }));
      return true;
    }

    let errors: readonly OutcomeError[] = receipt.errors ?? [];
    if (info !== undefined) {
      errors = outcomeErrors(info, receipt.errors);
    }

    held.land(finalOf(command, id, { status: "Failed", error: receipt.error ?? "The command failed.", errors }));
    return true;
  }

  // A result nobody here asked for must not stop the mailbox being read: one this client cannot read as
  // its description says is handed over as the server wrote it.
  #resultElsewhere(info: CommandInfo | undefined, json: Json | undefined): unknown {
    if (info === undefined) {
      return plain(json);
    }

    try {
      return this.#result(info, json);
    } catch {
      return plain(json);
    }
  }

  // An adopted command that has left the mailbox before these commands were told how it ended: another
  // client was, so there is nothing here left to show.
  #withdraw(id: string, message: string): void {
    const held = this.#adopted.get(id);
    if (held === undefined) {
      return;
    }

    this.#adopted.delete(id);
    held.withdrawn = true;
    this.#drop(held.entry);
    held.land(finalOf(held.entry.command, id, { status: "Unknown", error: message }));
  }

  // A command these commands sent, whose end they have surfaced. Acknowledged where the server is known
  // to keep a mailbox, however the outcome arrived: a command answered with its outcome at once may be
  // kept too (handled in its request under Keep, or carried and finished within the server's sync
  // window), and is left out of the caller's other clients only for as long as the server's grace,
  // waiting on this. An id the server did not keep changes nothing there. A server not yet heard from
  // is not asked, so one that keeps none is never sent an acknowledgement it has no route for; the
  // outcome is told again, and acknowledged then.
  #settle(request: Request, outcome: FinalOutcome<unknown>): void {
    this.#sending.delete(request.id);
    this.#overheard.delete(request.id);

    // Lost track of here, and so not remembered: the mailbox may yet say how it ended.
    if (outcome.status === "Unknown") {
      return;
    }

    this.#remember(request.id);
    if (this.#acknowledgeOutcomes &&
        this.#mailboxKept === true) {
      void this.#quietlyAcknowledge([request.id]);
    }
  }

  #remember(id: string): void {
    this.#settled.add(id);
    for (const oldest of this.#settled) {
      if (this.#settled.size <= rememberedOutcomes) {
        break;
      }

      this.#settled.delete(oldest);
    }
  }

  // An acknowledgement that fails costs a repeat and nothing else: the outcome is told again, and
  // acknowledged then.
  async #quietlyAcknowledge(ids: readonly string[]): Promise<void> {
    const transport = this.#client.options.transport;
    if (ids.length === 0 ||
        transport?.acknowledge === undefined) {
      return;
    }

    try {
      await transport.acknowledge(serializeAcknowledgement({ version: CommandRequest.CurrentVersion, ids: [...ids] }), this.#closing.signal);
    } catch (error) {
      // A server with no mailbox says so once, and is not asked again.
      if (error instanceof ScryNotServedError) {
        this.#mailboxKept = false;
      }
    }
  }

  /**
   * A command whose first answer never came, asked for once by its id where the server keeps a mailbox:
   * a command accepted before the connection was cut is there, on whichever node answers. Undefined
   * where it is not, or nothing can be asked, which leaves the failure as it was.
   */
  async #reattached(request: Request, sent: Date, error: unknown): Promise<CommandOutcome<unknown> | undefined> {
    const transport = this.#client.options.transport!;
    if (transport.receipt === undefined ||
        this.#mailboxKept !== true ||
        this.#closing.signal.aborted ||
        wasRefused(error)) {
      return undefined;
    }

    const reading = new AbortController();
    const close = () => reading.abort();
    this.#closing.signal.addEventListener("abort", close, { once: true });
    let receipts: AsyncIterator<Answer> | undefined;
    let first: Receipt;
    try {
      receipts = transport.receipt(request.id, reading.signal)[Symbol.asyncIterator]();
      first = await this.#firstAnswer(receipts, reading.signal);
    } catch {
      reading.abort();
      done(receipts);
      this.#closing.signal.removeEventListener("abort", close);
      return undefined;
    }

    if (first.status !== "Pending") {
      done(receipts);
      reading.abort();
      this.#closing.signal.removeEventListener("abort", close);
      return this.#finished(request, first);
    }

    const follower = this.#follow(request, receipts, reading, close, 2);
    this.#following.add(follower);
    void follower.then(() => this.#following.delete(follower));
    this.#list(request, sent, follower);
    return { command: request.info.name, id: request.id, status: "Pending", completion: follower };
  }

  async #send(name: string, payload: unknown, signal: AbortSignal | undefined): Promise<CommandOutcome<unknown>> {
    const sending: { request?: Request } = {};
    let outcome: CommandOutcome<unknown>;
    try {
      outcome = await this.#exchange(name, payload, signal, sending);
    } catch (error) {
      const request = sending.request;
      if (request !== undefined) {
        // Thrown to a sender who stopped waiting, the command is still followed where it is listed.
        const listed = this.#pending.find(_ => _.id === request.id);
        if (listed === undefined) {
          this.#sending.delete(request.id);
        } else {
          void listed.completion.then(_ => this.#settle(request, _));
        }
      }

      throw error;
    }

    // Nothing was sent where the server would not have taken its files, so nothing is to be settled.
    const request = sending.request;
    if (request !== undefined) {
      void outcome.completion.then(_ => this.#settle(request, _));
    }

    return outcome;
  }

  async #exchange(name: string, payload: unknown, signal: AbortSignal | undefined, sending: { request?: Request }): Promise<CommandOutcome<unknown>> {
    if (this.#closing.signal.aborted) {
      throw new Error("These commands have been closed.");
    }

    const info = this.#client.schema.commands[name]!;
    const transport = this.#client.options.transport;
    if (transport?.command === undefined) {
      throw new Error("This client's transport does not send commands: httpTransport() does.");
    }

    signal?.throwIfAborted();
    const request: Request = { name, info, id: newId(), payload: payload as Record<string, unknown>, written: writePayload(info, payload, this.#client.scope.enumInfo) };
    const json = serializeCommand(
      {
        version: CommandRequest.CurrentVersion,
        command: info.name,
        id: request.id,
        ...(this.#client.options.stamp === false ? {} : { stamp: this.#client.schema.stamp })
      },
      request.written);

    // What was wrong is what a person chose, so it is an outcome, as it is where the server says it.
    const untaken = refusedFiles(info, request.payload);
    if (untaken !== undefined) {
      return final(request, {
        status: "Failed",
        error: `The payload of command '${info.name}' is not valid: ${untaken.map(_ => _.message).join(" ")}`,
        errors: outcomeErrors(info, untaken)
      });
    }

    const files = partsOf(info, request.payload);
    if (files.length > 0 &&
        transport.upload === undefined) {
      throw new Error(`'${info.name}' carries a file, which this client's transport does not send: httpTransport() does.`);
    }

    const started = Date.now();
    const sent = new Date();

    // Before it is sent: the mailbox may list it before the server has answered for it.
    sending.request = request;
    this.#sending.add(request.id);

    // The caller's signal stops the waiting, never the request: abandoning the request would stop a
    // command the server is handling in it, and only the hearing of one it has handed on. Closing the
    // commands ends every connection.
    const reading = new AbortController();
    const close = () => reading.abort();
    this.#closing.signal.addEventListener("abort", close, { once: true });

    let receipts: AsyncIterator<Answer> | undefined;
    let answering: Promise<Receipt> | undefined;
    let first: Receipt;
    try {
      const answers = files.length === 0 ?
        transport.command(json, reading.signal) :
        transport.upload!(json, files, reading.signal);
      receipts = answers[Symbol.asyncIterator]();
      answering = this.#firstAnswer(receipts, reading.signal);
      let answered = false;
      const mark = () => {
        answered = true;
      };
      void answering.then(mark, mark);

      // The wait is counted from the send, whichever way the server handles the command: one it handles
      // in the request is not answered until its handler returns.
      const heard = await waitFor(answering, this.#wait, signal);
      if (heard === "aborted") {
        throw signal!.reason;
      }

      if (heard === "timeout" &&
          !answered) {
        // Pending here, and the answer read when it comes.
        const follower = this.#answered(request, receipts, answering, reading, close);
        this.#following.add(follower);
        void follower.then(() => this.#following.delete(follower));
        this.#list(request, sent, follower);
        return { command: info.name, id: request.id, status: "Pending", completion: follower };
      }

      first = await answering;
    } catch (error) {
      if (answering !== undefined &&
          signal?.aborted === true) {
        // The caller stopped waiting before the server answered: the answer is still read, and the
        // command followed where anyone can see, as one stopped after it is.
        const follower = this.#answered(request, receipts!, answering, reading, close);
        this.#following.add(follower);
        void follower.then(() => this.#following.delete(follower));
        this.#list(request, sent, follower);
        throw signal.reason;
      }

      reading.abort();
      done(receipts);
      this.#closing.signal.removeEventListener("abort", close);

      // A target that was not there when the command arrived is a race lost to whoever removed it, and
      // one the server refused with a reason a race lost to whoever changed it: an outcome to show, where
      // every other failure before an answer is a refusal of the request itself. So is a server that went
      // read-only after the screen was drawn, which moves what every command reads as.
      // A payload breaking the command's own rules is what a person typed, with errors saying which field.
      if (error instanceof ScryRequestError &&
          (error.code === "NotFound" || error.code === "Refused" || error.code === "InvalidPayload" || error.code === "ReadOnly")) {
        if (error.code === "ReadOnly") {
          void this.#readCapabilities(undefined).catch(() => {});
        }

        return final(request, { status: "Failed", error: error.message, errors: outcomeErrors(request.info, error.errors) });
      }

      // What this caller may do has moved since it was last read, or the button would not have been
      // there to press.
      if (error instanceof ScryPermissionError) {
        void this.#readCapabilities(undefined).catch(() => {});
      }

      signal?.throwIfAborted();

      // The connection went before the server's answer did.
      const again = await this.#reattached(request, sent, error);
      if (again !== undefined) {
        return again;
      }

      throw error;
    }

    if (first.status !== "Pending") {
      done(receipts);
      reading.abort();
      this.#closing.signal.removeEventListener("abort", close);
      return this.#finished(request, first);
    }

    const follower = this.#follow(request, receipts, reading, close);
    this.#following.add(follower);
    let settled = false;
    void follower.then(() => {
      settled = true;
      this.#following.delete(follower);
    });

    const waited = await waitFor(follower, this.#wait - (Date.now() - started), signal);
    if (waited === "aborted") {
      // The caller stopped waiting and the command did not: it is followed where anyone can see.
      this.#list(request, sent, follower);
      signal!.throwIfAborted();
    }

    // Finished in the instant between the wait running out and here: an outcome in hand beats a pending
    // entry that completes as it is drawn.
    if (waited !== "timeout" ||
        settled) {
      return follower;
    }

    this.#list(request, sent, follower);
    return { command: info.name, id: request.id, status: "Pending", completion: follower };
  }

  // The server's first answer: a refusal, the outcome where the command finished within the server's
  // window, or pending.
  async #firstAnswer(receipts: AsyncIterator<Answer>, signal: AbortSignal): Promise<Receipt> {
    const next = await nextOf(receipts, signal);
    if (next.done === true) {
      throw new ScryWireError(unansweredMessage);
    }

    return this.#receipt(next.value);
  }

  /**
   * What became of a command whose sender stopped waiting before the server answered, because its
   * wait ran out or it was aborted: the first answer, and then whatever follows it, as a pending
   * command's. Never rejects, as `#follow` does not.
   */
  async #answered(request: Request, receipts: AsyncIterator<Answer>, answering: Promise<Receipt>, reading: AbortController, close: () => void): Promise<FinalOutcome<unknown>> {
    let first: Receipt;
    try {
      first = await answering;
    } catch (error) {
      const closed = reading.signal.aborted;
      reading.abort();
      done(receipts);
      this.#closing.signal.removeEventListener("abort", close);
      return this.#unanswered(request, error, closed);
    }

    if (first.status !== "Pending") {
      done(receipts);
      reading.abort();
      this.#closing.signal.removeEventListener("abort", close);
      return this.#finished(request, first);
    }

    return this.#follow(request, receipts, reading, close);
  }

  // A first answer that did not come for a sender who had stopped waiting for it. A refusal means the
  // command was never accepted, and is an outcome to show, since nobody was there to be thrown it.
  // Anything else leaves it unknown whether the server accepted the command.
  #unanswered(request: Request, error: unknown, closed: boolean): FinalOutcome<unknown> {
    if (closed) {
      return this.#unknown(request, closedMessage);
    }

    if (!wasRefused(error)) {
      return this.#unknown(request, unansweredMessage);
    }

    // What this caller may do, or what every command reads as, has moved since it was last read.
    if (error instanceof ScryPermissionError ||
        (error instanceof ScryRequestError && error.code === "ReadOnly")) {
      void this.#readCapabilities(undefined).catch(() => {});
    }

    const errors = error instanceof ScryRequestError ? outcomeErrors(request.info, error.errors) : [];
    return final(request, { status: "Failed", error: (error as Error).message, errors });
  }

  /**
   * Reads a pending command's receipts to its outcome, asking for it again by id each time the
   * connection it is being answered on ends first. Never rejects: a command lost track of is an
   * unknown outcome.
   */
  async #follow(request: Request, first: AsyncIterator<Answer>, reading: AbortController, close: () => void, attempt = 1): Promise<FinalOutcome<unknown>> {
    const transport = this.#client.options.transport!;
    let receipts: AsyncIterator<Answer> | undefined = first;
    let failures = 0;
    let quietSince = Date.now();
    try {
      while (true) {
        let failure: unknown;
        try {
          receipts ??= transport.receipt!(request.id, reading.signal)[Symbol.asyncIterator]();
          while (true) {
            const next = await nextOf(receipts, reading.signal);
            if (next.done === true) {
              break;
            }

            const receipt = this.#receipt(next.value);
            failures = 0;
            quietSince = Date.now();
            if (receipt.status !== "Pending") {
              return this.#finished(request, receipt);
            }
          }
        } catch (error) {
          if (reading.signal.aborted) {
            return this.#unknown(request, closedMessage);
          }

          const ending = endingOf(error, attempt > 1);
          if (ending === "lost") {
            return this.#unknown(request, "The server no longer holds this command's outcome. It may have run.");
          }

          if (ending === "refused") {
            return this.#unknown(request, `The server would not say what became of this command (${refusal(error)}). It may have run.`);
          }

          failure = error;
        } finally {
          done(receipts);
          receipts = undefined;
        }

        if (reading.signal.aborted) {
          return this.#unknown(request, closedMessage);
        }

        // Ended before the outcome, cut or ended by the server to bound its life, so it is asked for by
        // id, which answers the same stream while it runs and the outcome after.
        if (transport.receipt === undefined) {
          return this.#unknown(request, "The command's connection ended before its outcome, and this client's transport cannot ask for it again.");
        }

        const delay = this.#retry({ retries: failures, quietFor: Date.now() - quietSince, failure });
        if (delay === undefined) {
          return this.#unknown(request, "The command's connection ended before its outcome, and the retry policy declined to ask for it again.");
        }

        failures++;
        attempt++;
        if (delay > 0) {
          await wait(delay, reading.signal);
        }
      }
    } catch (error) {
      // A transport that throws where it should have answered: still an outcome, never a rejection of a
      // promise a screen is awaiting.
      return this.#unknown(request, (error as Error).message ?? String(error));
    } finally {
      reading.abort();
      this.#closing.signal.removeEventListener("abort", close);
    }
  }

  #receipt(answer: Answer): Receipt {
    this.#client.observe(answer.stamp, answer.wireVersion);
    const json = answer.json ?? parseJson(answer.text ?? "");
    if (!isObject(json) ||
        typeof json["status"] !== "string" ||
        !(ReceiptStatus as readonly string[]).includes(json["status"])) {
      throw new ScryWireError("A command was answered with a receipt this client cannot read.");
    }

    if (typeof json["stamp"] === "string") {
      this.#client.observe(json["stamp"]);
    }

    let error: string | undefined;
    if (typeof json["error"] === "string") {
      error = json["error"];
    }

    return { status: json["status"] as Receipt["status"], result: json["result"], error, errors: commandErrorsIn(json["errors"]) };
  }

  // A command lost track of here: ended as the mailbox said it ended, where it had, and unknown
  // otherwise.
  #unknown(request: Request, error: string): FinalOutcome<unknown> {
    const receipt = this.#overheard.get(request.id);
    if (receipt === undefined) {
      return final(request, { status: "Unknown", error });
    }

    this.#overheard.delete(request.id);
    return this.#finished(request, receipt);
  }

  #finished(request: Request, receipt: Receipt): FinalOutcome<unknown> {
    if (receipt.status === "Completed") {
      return final(request, { status: "Completed", result: this.#result(request.info, receipt.result) });
    }

    return final(request, { status: "Failed", error: receipt.error ?? "The command failed.", errors: outcomeErrors(request.info, receipt.errors) });
  }

  // Read as the description says the result is, a member the server left out as null.
  #result(info: CommandInfo, json: Json | undefined): unknown {
    if (info.result === undefined) {
      return undefined;
    }

    if (json === undefined) {
      throw new ScryWireError(`${info.name} completed without the ${info.result.name} it answers with.`);
    }

    return this.#read(info.result.members, json, `the result of ${info.name}`);
  }

  // What to call a command in pending work: what the application's label makes of its payload, or
  // else its name and the row it acts on. A label is for a person to read, and nothing here depends on
  // it, so one that fails is left out rather than allowed to stop a command being listed.
  #label(name: string | undefined, info: CommandInfo | undefined, target: string | undefined, keys: readonly unknown[], payload: () => Json | undefined): string {
    const label = name === undefined ? undefined : this.#labels[name];
    if (label !== undefined &&
        info !== undefined) {
      try {
        const json = payload();
        if (json !== undefined) {
          return (label as (payload: unknown) => string)(this.#read(info.payload, json, `the payload of ${info.name}`));
        }
      } catch {
        // Called by its name and row instead.
      }
    }

    const command = info?.name ?? name ?? "";
    if (target === undefined) {
      return command;
    }

    return `${command} · ${target} ${keys.map(_ => String(_ ?? "")).join(", ")}`;
  }

  // An object the description lays out, each member read as it says, one the writer left out as null.
  #read(described: { readonly [name: string]: MemberInfo }, json: Json, where: string): Record<string, unknown> {
    const members: PlanMember[] = Object.entries(described).map(([key, member]) => {
      let plan: Plan = valuePlan(undefined);
      if (member.shape.kind === "value") {
        plan = valuePlan(member.shape.value);
      } else if (member.shape.kind === "values") {
        plan = { kind: "array", element: valuePlan(member.shape.value) };
      } else if (member.shape.kind === "file") {
        plan = filePlan;
      }

      return { key, wire: member.name, plan, optional: true };
    });
    const read = new Decoder(this.#client.scope, undefined).decode(json, { kind: "object", members }, where) as Record<string, unknown>;
    for (const member of members) {
      if (!Object.hasOwn(read, member.key)) {
        read[member.key] = null;
      }
    }

    return read;
  }

  async #readCapabilities(signal: AbortSignal | undefined): Promise<void> {
    const transport: Transport | undefined = this.#client.options.transport;
    if (transport?.capabilities === undefined) {
      this.#setCapabilities([]);
      return;
    }

    let answer: Answer | undefined;
    try {
      answer = await transport.capabilities(signal);
    } catch (error) {
      if (signal?.aborted === true) {
        throw error;
      }

      // Advisory: failing to read it leaves what was known, or nothing, as it was.
      return;
    }

    // No route at all is a server with commands off, which allows nothing.
    if (answer === undefined) {
      this.#mailboxKept = false;
      this.#setCapabilities([]);
      return;
    }

    this.#client.observe(answer.stamp, answer.wireVersion);
    let json: Json;
    try {
      json = answer.json ?? parseJson(answer.text ?? "");
    } catch {
      return;
    }

    if (!isObject(json) ||
        !Array.isArray(json["commands"])) {
      return;
    }

    if (typeof json["stamp"] === "string") {
      this.#client.observe(json["stamp"]);
    }

    // Written by the server only where something is refused.
    const refused = new Map<string, string>();
    const reasons = json["refused"];
    if (Array.isArray(reasons)) {
      for (const entry of reasons) {
        if (isObject(entry) &&
            typeof entry["command"] === "string" &&
            typeof entry["reason"] === "string" &&
            !refused.has(entry["command"])) {
          refused.set(entry["command"], entry["reason"]);
        }
      }
    }

    // Written by the server only while it is read-only.
    const readOnly = typeof json["readOnly"] === "string" ? json["readOnly"] : undefined;

    // Written by the server only where it keeps this caller a mailbox.
    this.#mailboxKept = json["mailbox"] === true;
    this.#setCapabilities(json["commands"].filter(_ => typeof _ === "string"), refused, readOnly);
  }

  #setCapabilities(commands: readonly string[], refused: ReadonlyMap<string, string> = new Map(), readOnly?: string): void {
    const next = new Set(commands);
    const previous = this.#capabilities;
    const previousRefused = this.#refused;
    const previousReadOnly = this.#readOnly;
    this.#capabilities = next;
    this.#refused = refused;
    this.#readOnly = readOnly;
    if (previous !== undefined &&
        previousReadOnly === readOnly &&
        previous.size === next.size &&
        [...next].every(_ => previous.has(_)) &&
        previousRefused.size === refused.size &&
        [...refused].every(([name, reason]) => previousRefused.get(name) === reason)) {
      return;
    }

    this.#tell(this.#capabilityListeners);
  }

  #list(request: Request, sent: Date, follower: Promise<FinalOutcome<unknown>>): void {
    const keys = (request.info.keys ?? []).map(_ => request.payload[camelCase(_)]);
    const entry: Mutable<PendingCommand> = {
      command: request.info.name,
      id: request.id,
      target: request.info.target,
      keys,
      label: this.#label(request.name, request.info, request.info.target, keys, () => parseJson(request.written)),
      sent,
      finished: undefined,
      status: "Pending",
      error: undefined,
      completion: follower,
      sentElsewhere: false
    };
    this.#pending.push(entry);
    this.#tell(this.#pendingListeners);
    void follower.then(outcome => this.#finish(entry, outcome));
  }

  #finish(entry: Mutable<PendingCommand>, outcome: FinalOutcome<unknown>): void {
    entry.status = outcome.status;
    entry.finished = new Date();
    if (outcome.status !== "Completed") {
      entry.error = outcome.error;
    }

    this.#tell(this.#pendingListeners);
    if (outcome.status !== "Completed") {
      return;
    }

    // Seen to finish rather than vanishing; a failed or unknown one stays until it is cleared, since it
    // is saying something somebody should read.
    if (this.#linger <= 0) {
      this.#drop(entry);
      return;
    }

    const timer = setTimeout(() => {
      this.#lingering.delete(timer);
      this.#drop(entry);
    }, this.#linger);
    (timer as { unref?: () => void }).unref?.();
    this.#lingering.add(timer);
  }

  #drop(entry: Mutable<PendingCommand>): void {
    const index = this.#pending.indexOf(entry);
    if (index < 0) {
      return;
    }

    this.#pending.splice(index, 1);
    this.#tell(this.#pendingListeners);
  }

  #remove(predicate: (entry: Mutable<PendingCommand>) => boolean): void {
    for (let index = this.#pending.length - 1; index >= 0; index--) {
      if (predicate(this.#pending[index]!)) {
        this.#pending.splice(index, 1);
      }
    }
  }

  #tell(listeners: ReadonlySet<() => void>): void {
    for (const listener of listeners) {
      try {
        listener();
      } catch {
        // A screen that throws while redrawing must not stop the next one being told.
      }
    }
  }
}

/**
 * The commands of the client `sources` came from: one function per command on `send`, what this
 * caller may send, and what is still pending.
 */
export function createCommands<C>(sources: object, options?: CommandsOptions<C>): ScryCommands<C> {
  return new ScryCommands<C>(sources, options);
}

// What a payload says of a file, which is all of it a payload holds.
const filePlan: Plan = {
  kind: "object",
  members: [
    { key: "name", wire: "name", plan: valuePlan({ scalar: "string" }) },
    { key: "contentType", wire: "contentType", plan: valuePlan({ scalar: "string" }) },
    { key: "length", wire: "length", plan: valuePlan({ scalar: "double" }), optional: true }
  ]
};

// The next receipt, or the abort: a transport that does not end its connection when told to still
// cannot hold a command's follower, or the sender, past being closed.
function nextOf<T>(receipts: AsyncIterator<T>, signal: AbortSignal): Promise<IteratorResult<T>> {
  if (signal.aborted) {
    return Promise.reject(signal.reason);
  }

  return untilAborted(receipts.next(), signal);
}

// What the promise settles with, or the signal's reason once it aborts. The promise goes on, and its
// failure is handled here, so one nobody waits for any longer is not an unhandled rejection.
function untilAborted<T>(promise: Promise<T>, signal: AbortSignal | undefined): Promise<T> {
  if (signal === undefined) {
    return promise;
  }

  return new Promise((resolve, reject) => {
    const aborted = () => reject(signal.reason);
    signal.addEventListener("abort", aborted, { once: true });
    promise.then(
      value => {
        signal.removeEventListener("abort", aborted);
        resolve(value);
      },
      error => {
        signal.removeEventListener("abort", aborted);
        reject(error);
      });
  });
}

// Whether a first answer that is not a receipt is the server refusing the command, which it does only
// before accepting it: a coded refusal, a denial, a stale client, or a server that serves no commands. A
// failure the server could not name, or one from something in the way, says nothing.
function wasRefused(error: unknown): boolean {
  if (error instanceof ScryRequestError) {
    return error.code !== "ExecutionFailed" &&
           error.code !== "Unknown";
  }

  return error instanceof ScryStaleClientError ||
         error instanceof ScryNotServedError;
}

// Ends a connection's receipts. Awaited nowhere: a generator still waiting inside its transport
// finishes its own step before it can return, and that wait is the transport's, not the command's.
function done(receipts: AsyncIterator<unknown> | undefined): void {
  receipts?.return?.()?.catch(() => {});
}

type Decided =
  | { readonly status: "Completed"; readonly result: unknown }
  | { readonly status: "Failed"; readonly error: string; readonly errors: readonly OutcomeError[] }
  | { readonly status: "Unknown"; readonly error: string };

// Each error's member by the name this client writes the payload with, found in the description by the
// server's name; one the description does not have, from a server newer than the client, keeps the
// server's.
function outcomeErrors(info: CommandInfo, errors: readonly CommandError[] | undefined): readonly OutcomeError[] {
  if (errors === undefined) {
    return [];
  }

  return errors.map(_ => {
    const member = _.member;
    if (member === undefined) {
      return _;
    }

    const key = Object.entries(info.payload).find(([, payload]) => payload.name === member)?.[0] ?? member;
    return { ..._, member: key };
  });
}

// A value nothing here describes, as plain JSON: a number as one where that loses nothing of it, and
// otherwise as the text the server wrote.
function plain(json: Json | undefined): unknown {
  if (json instanceof RawNumber) {
    const value = Number(json.text);
    if (Number.isSafeInteger(value) ||
        String(value) === json.text) {
      return value;
    }

    return json.text;
  }

  if (Array.isArray(json)) {
    return json.map(plain);
  }

  if (isObject(json)) {
    return Object.fromEntries(Object.entries(json).map(([key, value]) => [key, plain(value)]));
  }

  return json;
}

function final(request: Request, decided: Decided): FinalOutcome<unknown> {
  return finalOf(request.info.name, request.id, decided);
}

function finalOf(command: string, id: string, decided: Decided): FinalOutcome<unknown> {
  const outcome = { command, id, ...decided } as Mutable<FinalOutcome<unknown>>;
  outcome.completion = Promise.resolve(outcome);
  return outcome;
}

// Whether the promise settled within the wait, either way, the wait ran out, or the caller stopped waiting.
function waitFor(settling: Promise<unknown>, milliseconds: number, signal: AbortSignal | undefined): Promise<"settled" | "timeout" | "aborted"> {
  if (signal?.aborted === true) {
    return Promise.resolve("aborted");
  }

  return new Promise(resolve => {
    let timer: ReturnType<typeof setTimeout> | undefined;
    const done = (how: "settled" | "timeout" | "aborted") => {
      clearTimeout(timer);
      signal?.removeEventListener("abort", aborted);
      resolve(how);
    };
    const aborted = () => done("aborted");
    signal?.addEventListener("abort", aborted, { once: true });
    if (Number.isFinite(milliseconds)) {
      timer = setTimeout(() => done("timeout"), Math.max(0, milliseconds));
    }

    // Settled either way: what it settled with is read by whoever awaits it next.
    void settling.then(() => done("settled"), () => done("settled"));
  });
}

// What ended a connection a pending command was being answered on. The command was accepted before any
// of these, so none can say it was not done (only a receipt says that), and what asking again would not
// get past leaves the outcome unknown.
function endingOf(error: unknown, reattached: boolean): "again" | "lost" | "refused" {
  // Asked for by id and not found: pruned, never held on this node, or asked of a server that no longer
  // serves commands at all.
  if (reattached &&
      ((error instanceof ScryRequestError && error.status === 404) || error instanceof ScryNotServedError)) {
    return "lost";
  }

  if (error instanceof ScryRequestError) {
    // About the moment rather than the command.
    if (error.code === "ExecutionFailed") {
      return "again";
    }

    if (error.code === "Unknown" &&
        (error.status >= 500 || error.status === 408 || error.status === 429)) {
      return "again";
    }

    // A rejection asking again would meet again: an expired token's 401, a denial.
    return "refused";
  }

  // fetch's own failures: the connection could not be made, or was cut.
  if (error instanceof TypeError ||
      error instanceof DOMException) {
    return "again";
  }

  return "refused";
}

// Why a server would not answer for a command, as a person reads it: the endpoint's own message where
// there is one, and otherwise the status alone, since a gateway's page is not a reason.
function refusal(error: unknown): string {
  if (!(error instanceof ScryRequestError)) {
    return (error as Error).message ?? String(error);
  }

  if (error.code === "Unknown") {
    return `answered ${error.status}`;
  }

  return error.message;
}

// A version 4 UUID, from getRandomValues, which a page served over plain HTTP still has where
// randomUUID is not.
function newId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = (bytes[6]! & 0x0f) | 0x40;
  bytes[8] = (bytes[8]! & 0x3f) | 0x80;
  const hex = [...bytes].map(_ => _.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
