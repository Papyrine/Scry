// A query: a source and the operators applied to it, typed by the states the server's pipeline grammar
// moves through, so an ordering the server would refuse does not compile. Each operator returns a new
// query; a terminal builds the request and sends it.

import type {
  EnumAlias,
  InSourceNode,
  JoinMember,
  JoinOp,
  Node,
  QueryOp,
  QueryRequest,
  ResultKind,
  SetKind,
  SetOp
} from "../wire.ts";
import type { Scalar, ScrySchema, ValueInfo } from "../runtime/schema.ts";
import { serializeRequest } from "../request/json.ts";
import { parseJson, RawNumber, type Json } from "../response/json.ts";
import { Decoder, valuePlan, type Attach, type AttachmentBinding, type Plan, type PlanMember } from "../response/decode.ts";
import { refused, ScryRequestError, ScryStaleClientError, ScryWireError, statusFor, type ServerSaid } from "../errors.ts";
import { isObject, refusalIn } from "../response/refusal.ts";
import { backoff, LiveQuery, type RetryPolicy } from "./live.ts";
import type * as scry from "../runtime/types.ts";
import type { UploadPart } from "../commands/upload.ts";
import { ScryStream, WireFormat } from "../wire.ts";
import { AttachmentReference, Collection, Expression, Grouping, Scope, groupKey, refuseAttachment, row, type GroupKey, type Side } from "./expression.ts";
import { AttachmentHandle } from "./attachment.ts";
import { projectionOf, wireName } from "./projection.ts";

/** What a transport is handed to send a batch with. */
export interface BatchContext {
  /** The request serialized: the bytes it travels as. */
  readonly json: string;
  /** It reads a member the model marks sensitive, or a query of the batch does, so it travels as a body. */
  readonly sensitive: boolean;
  /** The longest URL the description says the server wants, until a response says otherwise. */
  readonly urlLimit: number;
  /** Ends the request, and any stream it opened. */
  readonly signal?: AbortSignal;
}

/** What a transport is handed beside the request. */
export interface RequestContext extends BatchContext {
  /**
   * Headers this query's request carries beside the transport's own, as `withHeader` and
   * `withHeaders` wrote them: the same ones on a request sent again as a body.
   */
  readonly headers?: Headers;
  /** Told the headers of the response that answered, a refusal's included, as `onResponseHeaders` reads them. */
  readonly onResponseHeaders?: (headers: Headers) => void;
}

/** What a live query's connection is opened with besides. */
export interface LiveContext extends RequestContext {
  /** The id of the last answer held, which the server does not send again if it is still the answer. */
  readonly lastEventId: string | undefined;
  readonly signal: AbortSignal;
}

/** One server-sent event of a live query: result, unchanged, ping, error or end. */
export interface LiveEvent {
  readonly event: string;
  readonly id?: string;
  readonly data: string;
}

/**
 * A response's JSON as the server wrote it, or already read (as a batch's entry is), and the schema
 * stamp and the wire version its headers carried with it.
 */
export interface Answer extends ServerSaid {
  readonly text?: string;
  readonly json?: Json;
  /** The binary parts a multipart response carried before its JSON, which its placeholders index. */
  readonly parts?: readonly Uint8Array[];
}

/**
 * What an attachment's fetch was answered with: its bytes, or nothing where the stored value is null,
 * and the schema stamp and the wire version the response carried.
 */
export interface AttachmentAnswer extends ServerSaid {
  readonly content?: {
    readonly contentType: string;
    readonly length: number | undefined;
    readonly body: ReadableStream<Uint8Array>;
  };
}

/** A line of a stream, and the binary parts that arrived before it, which its placeholders index. */
export interface StreamLine {
  readonly line: string;
  readonly parts?: readonly Uint8Array[];
}

/**
 * Sends a request and answers with the server's response. A transport that cannot batch, stream or
 * hold a query open leaves those out, and a query asking for one is refused saying so.
 */
export interface Transport {
  query(request: QueryRequest, context: RequestContext): Promise<Answer>;
  /** Sends a serialized QueryBatchRequest, and answers with the batch's response. */
  batch?(context: BatchContext): Promise<Answer>;
  /**
   * A streamed answer, a line of JSON at a time: its opening marker, its rows, and its closing one,
   * each with the binary parts its row references where it has any.
   */
  stream?(request: QueryRequest, context: RequestContext): AsyncIterable<string | StreamLine>;
  /** A live query's events, for one connection: until the server ends it or the signal aborts. */
  subscribe?(request: QueryRequest, context: LiveContext): AsyncIterable<LiveEvent>;
  /**
   * A serialized CommandRequest, answered with its receipts: the outcome where the server decided it at
   * once, and otherwise the pending receipt, then the outcome. Ends early where the connection did.
   */
  command?(json: string, signal: AbortSignal): AsyncIterable<Answer>;
  /**
   * A serialized CommandRequest describing files, and the files themselves, answered as `command` is.
   * Absent from a transport that cannot carry one, and a command with a file is then refused before
   * anything is sent.
   */
  upload?(json: string, files: readonly UploadPart[], signal: AbortSignal): AsyncIterable<Answer>;
  /** A command already sent, asked for again by its id, answered as `command` is. */
  receipt?(id: string, signal: AbortSignal): AsyncIterable<Answer>;
  /** The commands this caller may send, or nothing where the server serves none. */
  capabilities?(signal?: AbortSignal): Promise<Answer | undefined>;
  /**
   * The caller's command mailbox, for one connection: a CommandMailbox at a time, the first listing
   * everything it holds, until the server ends it or the signal aborts. Throws `ScryNotServedError`
   * where the server keeps none.
   */
  mailbox?(signal: AbortSignal): AsyncIterable<Answer>;
  /** A serialized CommandAcknowledgement: the outcomes that reached this caller, not to be told again. */
  acknowledge?(json: string, signal?: AbortSignal): Promise<void>;
  /** A serialized AttachmentRequest, answered with the attachment's bytes as they arrive. */
  attachment?(json: string, signal?: AbortSignal): Promise<AttachmentAnswer>;
}

export interface ScryOptions {
  readonly transport?: Transport;
  /**
   * What a query projecting nothing asks for. `"model"`, the default, projects the model's scalar
   * members, as a generated C# client does; `"server"` leaves it to the server, as a C# source built
   * by hand does.
   */
  readonly defaultProjection?: "model" | "server";
  /** Whether each request carries the description's schema stamp, as a generated C# client's do. */
  readonly stamp?: boolean;
  /**
   * Told once, the first time a response shows the server's model is not the one this client was
   * generated from, or that the server writes a newer wire format than this client reads: time to
   * generate again, or to reload a deployed app. The two stamps are the same where only the format has
   * moved, and the server's is empty where no response has carried one.
   */
  readonly onSchemaStale?: (stamps: { readonly client: string; readonly server: string; readonly serverWireVersion: number }) => void;
  /** When a live query asks again after its connection ends. By default at once, then backing off to thirty seconds. */
  readonly retry?: RetryPolicy;
}

/** A page of rows, in the order the query asks for, and what the pages either side of it are asked for with. */
export interface Page<R> {
  readonly items: R[];
  readonly hasMore: boolean;
  /** Asks for the page after this one. Absent on the last page, and on one that is paged by offset. */
  readonly cursor?: string;
  /**
   * Asks for the page before this one, in the same place as `cursor`. Absent on the first page, on an
   * empty one, and wherever a page carries no cursor of either kind; a server released before a page
   * could be read backward sends none at all.
   */
  readonly previous?: string;
}

/** What a terminal is sent with. */
export interface QueryOptions {
  /**
   * Abandons the request: the terminal rejects with the signal's reason, and a stream ends with it. A
   * live query ends for good, every connection it holds closed: a loop over it ends with the reason, and
   * a subscription stops as its own stop would. A query added to a batch is sent with the batch, so the
   * signal handed to its `send` is the one that counts there.
   */
  readonly signal?: AbortSignal;
}

type Shape<P> = scry.Shape<P>;

type Condition = scry.Expr<boolean> | scry.Expr<boolean | null>;
type Average<T> = T extends scry.Decimal ? scry.Decimal : number;

type QueryOf<T> = T extends scry.SourceTypes<infer Q, unknown> ? Q : never;
type RowOf<T> = T extends scry.SourceTypes<unknown, infer R> ? R : never;

/** What every query can end with. */
export interface Final<R> {
  toList(options?: QueryOptions): Promise<R[]>;
  first(options?: QueryOptions): Promise<R>;
  firstOrDefault(options?: QueryOptions): Promise<R | null>;
  single(options?: QueryOptions): Promise<R>;
  singleOrDefault(options?: QueryOptions): Promise<R | null>;
  last(options?: QueryOptions): Promise<R>;
  lastOrDefault(options?: QueryOptions): Promise<R | null>;
  elementAt(index: number, options?: QueryOptions): Promise<R>;
  count(options?: QueryOptions): Promise<number>;
  longCount(options?: QueryOptions): Promise<bigint>;
  any(options?: QueryOptions): Promise<boolean>;
  /** A page of the server's size. */
  page(options?: QueryOptions): Promise<Page<R>>;
  /**
   * A page of `size` rows, or the server's size where it is undefined: the first, or the one a page's
   * `cursor` or `previous` asks for, under the same ordering.
   */
  page(size: number | undefined, options?: QueryOptions): Promise<Page<R>>;
  page(size: number | undefined, cursor: string | undefined, options?: QueryOptions): Promise<Page<R>>;
  /** The rows as they arrive, rather than once the last of them has. */
  stream(options?: QueryOptions): AsyncIterable<R>;
  /** The rows, now and again whenever they change: each answer the whole current result. */
  live(options?: QueryOptions): LiveQuery<R[]>;
  liveCount(options?: QueryOptions): LiveQuery<number>;
  liveLongCount(options?: QueryOptions): LiveQuery<bigint>;
  liveAny(options?: QueryOptions): LiveQuery<boolean>;
  liveFirstOrDefault(options?: QueryOptions): LiveQuery<R | null>;
  liveSingleOrDefault(options?: QueryOptions): LiveQuery<R | null>;
  /** The request a list of the rows sends, without sending it. */
  toRequest(): QueryRequest;
  /**
   * Reads the rows the server's query filters hide (the soft-deleted ones, typically) as well as the
   * rest. It applies to the whole query wherever it is written, so the request carries it first. The
   * server lifts only the filters its host allows, for the callers it allows, and refuses any other
   * caller's query rather than answering it without them. Never on a query used as another's side.
   */
  ignoreQueryFilters(): this;
  /**
   * Sends a header with this query's request alone, beside the transport's own. Nothing of it enters
   * the request, so the query is the same bytes with it or without; and whatever a client sends, the
   * server reads as the client's word, never as an authorization.
   */
  withHeader(name: string, value: string): this;
  /** Writes the headers of this query's request, once per request: once per connection for a live query. */
  withHeaders(configure: (headers: Headers) => void): this;
  /** Reads the headers of the response that answers this query, a refusal's included, before it is read. */
  onResponseHeaders(read: (headers: Headers) => void): this;
}

/** Rows of a model, before anything reshapes them. */
export interface Rows<Q, R, S> extends Final<R> {
  where(predicate: (_: Q) => Condition): Rows<Q, R, S>;
  orderBy(key: (_: Q) => scry.Expr<unknown>): Ordered<Q, R, S>;
  orderByDescending(key: (_: Q) => scry.Expr<unknown>): Ordered<Q, R, S>;
  skip(count: number): Rows<Q, R, S>;
  take(count: number): Rows<Q, R, S>;
  /** The rows that are of a derived source, read as it. */
  ofType<K extends keyof S>(source: K): Rows<QueryOf<S[K]>, RowOf<S[K]>, S>;
  /** The elements of a collection each row holds, as the rows. */
  selectMany<E, ER>(collection: (_: Q) => scry.Collection<E, ER>): Rows<E, ER, S>;
  groupBy<K>(key: (_: Q) => K): Grouped<Q, K>;
  select<P>(projection: (_: Q) => P): Projected<Shape<P>, S>;
  distinct(): Final<R>;
  join<IQ, IR, K, P>(inner: Rows<IQ, IR, S>, outerKey: (_: Q) => K, innerKey: (_: IQ) => K, result: (outer: Q, inner: IQ) => P): Final<Shape<P>>;
  leftJoin<IQ, IR, K, P>(inner: Rows<IQ, IR, S>, outerKey: (_: Q) => K, innerKey: (_: IQ) => K, result: (outer: Q, inner: scry.Optional<IQ>) => P): Final<Shape<P>>;
  rightJoin<IQ, IR, K, P>(inner: Rows<IQ, IR, S>, outerKey: (_: Q) => K, innerKey: (_: IQ) => K, result: (outer: scry.Optional<Q>, inner: IQ) => P): Final<Shape<P>>;
  groupJoin<IQ, IR, K, P>(inner: Rows<IQ, IR, S>, outerKey: (_: Q) => K, innerKey: (_: IQ) => K, result: (outer: Q, inner: scry.Group<IQ>) => P): Final<Shape<P>>;
  first(options?: QueryOptions): Promise<R>;
  first(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R>;
  firstOrDefault(options?: QueryOptions): Promise<R | null>;
  firstOrDefault(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R | null>;
  single(options?: QueryOptions): Promise<R>;
  single(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R>;
  singleOrDefault(options?: QueryOptions): Promise<R | null>;
  singleOrDefault(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R | null>;
  last(options?: QueryOptions): Promise<R>;
  last(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R>;
  lastOrDefault(options?: QueryOptions): Promise<R | null>;
  lastOrDefault(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<R | null>;
  count(options?: QueryOptions): Promise<number>;
  count(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<number>;
  longCount(options?: QueryOptions): Promise<bigint>;
  longCount(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<bigint>;
  any(options?: QueryOptions): Promise<boolean>;
  any(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): Promise<boolean>;
  all(predicate: (_: Q) => Condition, options?: QueryOptions): Promise<boolean>;
  sum<T>(selector: (_: Q) => scry.Expr<T>, options?: QueryOptions): Promise<T>;
  average<T>(selector: (_: Q) => scry.Expr<T>, options?: QueryOptions): Promise<Average<T>>;
  min<T>(selector: (_: Q) => scry.Expr<T>, options?: QueryOptions): Promise<T>;
  max<T>(selector: (_: Q) => scry.Expr<T>, options?: QueryOptions): Promise<T>;
  /** The row with the smallest key. */
  minBy(key: (_: Q) => scry.Expr<unknown>, options?: QueryOptions): Promise<R>;
  /** The row with the largest key. */
  maxBy(key: (_: Q) => scry.Expr<unknown>, options?: QueryOptions): Promise<R>;
  liveCount(options?: QueryOptions): LiveQuery<number>;
  liveCount(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): LiveQuery<number>;
  liveLongCount(options?: QueryOptions): LiveQuery<bigint>;
  liveLongCount(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): LiveQuery<bigint>;
  liveAny(options?: QueryOptions): LiveQuery<boolean>;
  liveAny(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): LiveQuery<boolean>;
  liveFirstOrDefault(options?: QueryOptions): LiveQuery<R | null>;
  liveFirstOrDefault(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): LiveQuery<R | null>;
  liveSingleOrDefault(options?: QueryOptions): LiveQuery<R | null>;
  liveSingleOrDefault(predicate: ((_: Q) => Condition) | undefined, options?: QueryOptions): LiveQuery<R | null>;
}

/** Rows straight after an ordering, which a further ordering refines. */
export interface Ordered<Q, R, S> extends Rows<Q, R, S> {
  thenBy(key: (_: Q) => scry.Expr<unknown>): Ordered<Q, R, S>;
  thenByDescending(key: (_: Q) => scry.Expr<unknown>): Ordered<Q, R, S>;
  reverse(): Rows<Q, R, S>;
}

/** Rows grouped by a key: filtered by what they fold to, then projected, which is required. */
export interface Grouped<Q, K> {
  where(having: (group: scry.Grouping<Q, K>) => Condition): Grouped<Q, K>;
  select<P>(projection: (group: scry.Grouping<Q, K>) => P): Projected<Shape<P>, never>;
}

/** Projected rows: deduplicated, combined with another source's, or ended. */
export interface Projected<R, S> extends Final<R> {
  distinct(): Final<R>;
  union(other: Projected<R, S>): Final<R>;
  concat(other: Projected<R, S>): Final<R>;
  intersect(other: Projected<R, S>): Final<R>;
  except(other: Projected<R, S>): Final<R>;
}

/** Every source of a description, as the root of a query. */
export type Scry<S> = {
  readonly [K in keyof S]: S[K] extends scry.SourceTypes<infer Q, infer R> ? Rows<Q, R, S> : never;
};

class Client {
  readonly schema: ScrySchema;
  readonly options: ScryOptions;
  readonly scope: Scope;
  serverStamp: string | undefined;
  // What a server that names no version is taken to be on.
  serverWireVersion = 1;
  #told = false;
  readonly #parent: Client | undefined;

  constructor(schema: ScrySchema, options: ScryOptions, parent?: Client) {
    this.schema = schema;
    this.options = options;
    this.scope = new Scope(schema);
    this.#parent = parent;
  }

  // A newer format is a newer client waiting to be fetched, as another model is. An older one is a
  // server still to be deployed, and nothing a reload would change.
  get stale(): boolean {
    return this.serverWireVersion > WireFormat.Version ||
           (this.serverStamp !== undefined && this.serverStamp !== this.schema.stamp);
  }

  // Told once rather than per response: a chatty app would otherwise be told on every query for as
  // long as the drift lasts.
  observe(stamp: string | undefined, wireVersion?: number): void {
    if (this.#parent !== undefined) {
      this.#parent.observe(stamp, wireVersion);
      return;
    }

    this.serverStamp = stamp ?? this.serverStamp;
    this.serverWireVersion = wireVersion ?? this.serverWireVersion;
    if (this.#told ||
        !this.stale) {
      return;
    }

    this.#told = true;
    this.options.onSchemaStale?.({ client: this.schema.stamp, server: this.serverStamp ?? "", serverWireVersion: this.serverWireVersion });
  }

  // What an answer's body says of the server: an envelope's, or a stream's opening marker's. One in a
  // newer format than this client reads is refused, as the C# client refuses it, rather than read as
  // the format this client does know. An older version says nothing that the headers did not.
  heard(json: { [key: string]: Json }): void {
    const stamp = typeof json["stamp"] === "string" ? json["stamp"] : undefined;
    const written = json["version"];
    const version = Number(written instanceof RawNumber ? written.text : written);
    if (version > WireFormat.Version) {
      this.observe(stamp, version);
      throw new ScryWireError(`Unsupported response wire version ${version}; this client supports up to ${WireFormat.Version}. The server is newer than the client.`);
    }

    this.observe(stamp);
  }
}

const clients = new WeakMap<object, Client>();

/** @internal What commands share with the client a set of sources was made by. */
export interface ClientState {
  readonly schema: ScrySchema;
  readonly options: ScryOptions;
  readonly scope: Scope;
  observe(stamp: string | undefined, wireVersion?: number): void;
}

/** @internal The handles a client's rows carry for their attachments. */
export function attachments(client: ClientState): Attach {
  return (root, member, keys) => new AttachmentHandle(client, root, member, keys);
}

/** @internal */
export function clientOf(scry: object): ClientState {
  const client = clients.get(scry);
  if (client === undefined) {
    throw new Error("Not a client createScry made.");
  }

  return client;
}

/**
 * The schema stamps of a client and of the server it last heard from, the wire format version that
 * server writes, and whether the client is behind it on either.
 */
export function schemaStatus(scry: object): { readonly client: string; readonly server: string | undefined; readonly serverWireVersion: number; readonly stale: boolean } {
  const client = clients.get(scry);
  if (client === undefined) {
    throw new Error("Not a client createScry made.");
  }

  return { client: client.schema.stamp, server: client.serverStamp, serverWireVersion: client.serverWireVersion, stale: client.stale };
}

type Stage = "rows" | "ordered" | "grouped" | "projected" | "final";

interface State {
  readonly client: Client;
  /** The source's name, as the request's root. */
  readonly root: string;
  /** The model the rows are, while they are rows of one. */
  readonly model: string | undefined;
  readonly ops: readonly QueryOp[];
  readonly stage: Stage;
  readonly group: GroupKey | undefined;
  /** It reads a member the model marks sensitive. */
  readonly sensitive: boolean;
  /** What its rows are once reshaped; until then, the model's. */
  readonly plan: Plan | undefined;
  /** What writes its request's headers, and what reads its response's, in the order they were added. */
  readonly configure: readonly ((headers: Headers) => void)[];
  readonly read: readonly ((headers: Headers) => void)[];
}

export function createScry<S>(schema: ScrySchema, options: ScryOptions = {}): Scry<S> {
  return sourcesOf(new Client(schema, options));
}

/**
 * @internal The same client's sources, sending through another transport: what a batch collects its
 * queries with. Drift it hears of is told as the client's own.
 */
export function rebind<S>(scry: Scry<S>, transport: (original: Transport | undefined) => Transport): Scry<S> {
  const client = clients.get(scry);
  if (client === undefined) {
    throw new Error("Not a client createScry made.");
  }

  return sourcesOf(new Client(client.schema, { ...client.options, transport: transport(client.options.transport) }, client));
}

function sourcesOf<S>(client: Client): Scry<S> {
  const { schema } = client;
  const sources: Record<string, unknown> = {};
  for (const [name, source] of Object.entries(schema.sources)) {
    Object.defineProperty(sources, name, {
      enumerable: true,
      get: () => new Query({
        client,
        root: source.name,
        model: source.model,
        ops: [],
        stage: "rows",
        group: undefined,
        sensitive: false,
        plan: undefined,
        configure: [],
        read: []
      })
    });
  }

  clients.set(sources, client);
  return sources as Scry<S>;
}

const sideOps = "only filters, and an ordering bounded by skip() or take(), cross over, in that order";

// A condition a terminal may be given or not, or in its place the options, where it has none.
type Optional = ((_: never) => unknown) | QueryOptions | undefined;

function conditionOf(predicate: Optional, options: QueryOptions | undefined): [((_: never) => unknown) | undefined, QueryOptions | undefined] {
  if (typeof predicate === "function") {
    return [predicate, options];
  }

  if (predicate === undefined) {
    return [undefined, options];
  }

  return [undefined, predicate];
}

function signalOf(options: QueryOptions | undefined): { signal?: AbortSignal } {
  if (options?.signal === undefined) {
    return {};
  }

  return { signal: options.signal };
}

function carries(plan: Plan | undefined): boolean {
  return plan?.kind === "object" &&
         (plan.attachments?.length ?? 0) > 0;
}

function withAttachments<P extends Plan & { readonly kind: "object" | "model" }>(plan: P, bindings: readonly AttachmentBinding[]): P {
  if (bindings.length === 0) {
    return plan;
  }

  return { ...plan, attachments: bindings };
}

class Query {
  readonly #state: State;

  constructor(state: State) {
    this.#state = state;
  }

  /** @internal */
  get state(): State {
    return this.#state;
  }

  #next(op: QueryOp, stage: Stage, change: Partial<State> = {}, sensitive = false): Query {
    return new Query({
      ...this.#state,
      ...change,
      ops: [...this.#state.ops, op],
      stage,
      sensitive: this.#state.sensitive || sensitive
    });
  }

  #expect(stages: readonly Stage[], what: string): void {
    if (!stages.includes(this.#state.stage)) {
      throw new Error(`${what} cannot follow what this query has already done.`);
    }
  }

  #row(side?: Side, optional = false): object {
    const model = this.#state.model;
    if (model === undefined) {
      throw new Error("The query's rows are no longer a model's.");
    }

    return row(this.#state.client.scope, model, [], optional, side);
  }

  #expression(function_: (_: never) => unknown, what: string): Expression {
    const result = (function_ as (_: unknown) => unknown)(this.#row());
    refuseAttachment(result);
    if (!(result instanceof Expression)) {
      throw new Error(`${what} has to be an expression, and this one is ${typeof result}. JavaScript's own !, && and || ask nothing of the server: use not(), and() and or().`);
    }

    return result;
  }

  where(predicate: (_: never) => unknown): Query {
    if (this.#state.stage === "grouped") {
      const group = this.#state.group!;
      const having = (predicate as (_: unknown) => unknown)(new Grouping(this.#state.client.scope, this.#state.model!, group));
      if (!(having instanceof Expression)) {
        throw new Error("A grouped query's condition has to be an expression.");
      }

      return this.#next({ $type: "where", predicate: having.node }, "grouped", {}, having.sensitive);
    }

    this.#expect(["rows", "ordered"], "where()");
    const condition = this.#expression(predicate, "A condition");
    return this.#next({ $type: "where", predicate: condition.node }, "rows", {}, condition.sensitive);
  }

  #order(key: (_: never) => unknown, first: boolean, descending: boolean): Query {
    const ordered = this.#expression(key, "An ordering's key");
    if (first) {
      this.#expect(["rows", "ordered"], "orderBy()");
      return this.#next({ $type: "orderBy", key: ordered.node, descending }, "ordered", {}, ordered.sensitive);
    }

    this.#expect(["ordered"], "thenBy()");
    return this.#next({ $type: "thenBy", key: ordered.node, descending }, "ordered", {}, ordered.sensitive);
  }

  orderBy(key: (_: never) => unknown): Query {
    return this.#order(key, true, false);
  }

  orderByDescending(key: (_: never) => unknown): Query {
    return this.#order(key, true, true);
  }

  thenBy(key: (_: never) => unknown): Query {
    return this.#order(key, false, false);
  }

  thenByDescending(key: (_: never) => unknown): Query {
    return this.#order(key, false, true);
  }

  reverse(): Query {
    this.#expect(["ordered"], "reverse()");
    return this.#next({ $type: "reverse" }, "rows");
  }

  skip(count: number): Query {
    this.#expect(["rows", "ordered"], "skip()");
    return this.#next({ $type: "skip", count }, "rows");
  }

  take(count: number): Query {
    this.#expect(["rows", "ordered"], "take()");
    return this.#next({ $type: "take", count }, "rows");
  }

  ofType(source: string): Query {
    this.#expect(["rows", "ordered"], "ofType()");
    const described = this.#state.client.schema.sources[source];
    if (described === undefined) {
      throw new Error(`'${source}' is not a source.`);
    }

    return this.#next({ $type: "ofType", type: described.name }, "rows", { model: described.model });
  }

  selectMany(collection: (_: never) => unknown): Query {
    this.#expect(["rows", "ordered"], "selectMany()");
    const flattened = (collection as (_: unknown) => unknown)(this.#row());
    if (!(flattened instanceof Collection) ||
        !("model" in flattened.element) ||
        flattened.filter !== undefined) {
      throw new Error("selectMany() flattens a collection of rows the row holds, as it is: filter the rows after it.");
    }

    return this.#next({ $type: "selectMany", path: [...flattened.path] }, "rows", { model: flattened.element.model }, flattened.sensitive);
  }

  groupBy(key: (_: never) => unknown): Query {
    this.#expect(["rows", "ordered"], "groupBy()");
    const grouped = groupKey(this.#state.client.scope, (key as (_: unknown) => unknown)(this.#row()));
    return this.#next({ $type: "groupBy", keys: [...grouped.keys] }, "grouped", { group: grouped }, grouped.sensitive);
  }

  select(projection: (_: never) => unknown): Query {
    const scope = this.#state.client.scope;
    if (this.#state.stage === "grouped") {
      const grouping = new Grouping(scope, this.#state.model!, this.#state.group!);
      const built = projectionOf((projection as (_: unknown) => unknown)(grouping), true, scope);
      return this.#next({ $type: "select", projection: built.projection }, "projected", { model: undefined, plan: built.plan }, built.sensitive);
    }

    this.#expect(["rows", "ordered"], "select()");
    const built = projectionOf((projection as (_: unknown) => unknown)(this.#row()), false, scope);
    if (built.attachments.length > 0) {
      this.#carry("selectMany()", this.#state.ops.some(_ => _.$type === "selectMany"));
    }

    return this.#next({ $type: "select", projection: built.projection }, "projected", { model: undefined, plan: built.plan }, built.sensitive);
  }

  distinct(): Query {
    this.#expect(["rows", "ordered", "projected"], "distinct()");
    this.#carry("distinct()", carries(this.#state.plan));
    return this.#next({ $type: "distinct" }, "final");
  }

  // Each of these rewrites what a row is, so a key returned beside an attachment no longer names one row
  // of the source it is fetched from.
  #carry(through: string, carried: boolean): void {
    if (carried) {
      throw new Error(`An attachment cannot be carried through ${through}: the rows it returns no longer correspond to single rows of the source the attachment is fetched from.`);
    }
  }

  join(inner: Rows<unknown, unknown, unknown>, outerKey: (_: never) => unknown, innerKey: (_: never) => unknown, result: (outer: never, inner: never) => unknown): Query {
    return this.#join("Inner", inner, outerKey, innerKey, result);
  }

  leftJoin(inner: Rows<unknown, unknown, unknown>, outerKey: (_: never) => unknown, innerKey: (_: never) => unknown, result: (outer: never, inner: never) => unknown): Query {
    return this.#join("Left", inner, outerKey, innerKey, result);
  }

  rightJoin(inner: Rows<unknown, unknown, unknown>, outerKey: (_: never) => unknown, innerKey: (_: never) => unknown, result: (outer: never, inner: never) => unknown): Query {
    return this.#join("Right", inner, outerKey, innerKey, result);
  }

  groupJoin(inner: Rows<unknown, unknown, unknown>, outerKey: (_: never) => unknown, innerKey: (_: never) => unknown, result: (outer: never, inner: never) => unknown): Query {
    return this.#join("Group", inner, outerKey, innerKey, result);
  }

  #join(kind: JoinOp["kind"], innerQuery: unknown, outerKey: (_: never) => unknown, innerKey: (_: never) => unknown, result: (outer: never, inner: never) => unknown): Query {
    this.#expect(["rows", "ordered"], "A join");
    const inner = asQuery(innerQuery, "The inner side of a join");
    const innerModel = inner.state.model;
    if (innerModel === undefined ||
        (inner.state.stage !== "rows" && inner.state.stage !== "ordered")) {
      throw new Error(`The inner side of a join is rows of a source: ${sideOps}.`);
    }

    const scope = this.#state.client.scope;
    const outerRow = this.#row("Outer", kind === "Right");
    const innerRow = row(scope, innerModel, [], kind === "Left", "Inner");
    const outer = joinKey((outerKey as (_: unknown) => unknown)(outerRow));
    const innerJoined = joinKey((innerKey as (_: unknown) => unknown)(innerRow));

    let built: unknown;
    if (kind === "Group") {
      const group = new Grouping(scope, innerModel, { keys: [], key: undefined, sensitive: false });
      built = (result as (outer: unknown, inner: unknown) => unknown)(outerRow, group);
    } else {
      built = (result as (outer: unknown, inner: unknown) => unknown)(outerRow, innerRow);
    }

    const [members, sensitive, plan] = joinMembers(built, kind);
    const side = sidePipeline(inner.state.ops, "the inner side of a join");
    const op: JoinOp = {
      $type: "join",
      root: inner.state.root,
      kind,
      outerKey: outer.node,
      innerKey: innerJoined.node,
      result: members,
      ...(side.ops === undefined ? {} : { innerOps: side.ops })
    };
    return this.#next(op, "final", { model: undefined, plan }, sensitive || outer.sensitive || innerJoined.sensitive || inner.state.sensitive);
  }

  #combine(kind: SetKind, otherQuery: unknown): Query {
    this.#expect(["projected"], `${kind.toLowerCase()}()`);
    const other = asQuery(otherQuery, `The other side of ${kind.toLowerCase()}()`);
    this.#carry(`${kind.toLowerCase()}()`, carries(this.#state.plan) || carries(other.state.plan));
    const ops = other.state.ops;
    const last = ops.at(-1);
    if (other.state.stage !== "projected" ||
        last?.$type !== "select") {
      throw new Error(`The other side of ${kind.toLowerCase()}() selects the shape both sides share, last.`);
    }

    const side = sidePipeline(ops.slice(0, -1), `the other side of ${kind.toLowerCase()}()`);
    const op: SetOp = {
      $type: "set",
      kind,
      root: other.state.root,
      projection: last.projection,
      ...(side.ops === undefined ? {} : { operandOps: side.ops })
    };
    return this.#next(op, "final", {}, other.state.sensitive);
  }

  union(other: unknown): Query {
    return this.#combine("Union", other);
  }

  concat(other: unknown): Query {
    return this.#combine("Concat", other);
  }

  intersect(other: unknown): Query {
    return this.#combine("Intersect", other);
  }

  except(other: unknown): Query {
    return this.#combine("Except", other);
  }

  // A flag on the whole query rather than a step in it, so it goes first wherever it is written, as
  // the C# client puts it: one query, one request's bytes.
  ignoreQueryFilters(): Query {
    if (this.#state.ops[0]?.$type === "ignoreQueryFilters") {
      return this;
    }

    return new Query({ ...this.#state, ops: [{ $type: "ignoreQueryFilters" }, ...this.#state.ops] });
  }

  // Headers, which are the transport's and never the request's.

  withHeader(name: string, value: string): Query {
    return this.withHeaders(_ => _.set(name, value));
  }

  withHeaders(configure: (headers: Headers) => void): Query {
    return new Query({ ...this.#state, configure: [...this.#state.configure, configure] });
  }

  onResponseHeaders(read: (headers: Headers) => void): Query {
    return new Query({ ...this.#state, read: [...this.#state.read, read] });
  }

  // What a request is handed for its headers: written once, here, so a request sent again carries the
  // same ones.
  #headers(): { headers?: Headers; onResponseHeaders?: (headers: Headers) => void } {
    const { configure, read } = this.#state;
    let headers: Headers | undefined;
    if (configure.length > 0) {
      headers = new Headers();
      for (const write of configure) {
        write(headers);
      }
    }

    let onResponseHeaders: ((headers: Headers) => void) | undefined;
    if (read.length > 0) {
      onResponseHeaders = received => {
        for (const reader of read) {
          reader(received);
        }
      };
    }

    return {
      ...(headers === undefined ? {} : { headers }),
      ...(onResponseHeaders === undefined ? {} : { onResponseHeaders })
    };
  }

  // Terminals.

  toRequest(): QueryRequest {
    return this.#prepare([]).request;
  }

  toList(options?: QueryOptions): Promise<unknown> {
    return this.#send([], "List", rows => ({ kind: "array", element: rows }), options);
  }

  async #element(op: "first" | "single" | "last", orDefault: boolean, predicate: Optional, options: QueryOptions | undefined): Promise<unknown> {
    const [condition, sent] = conditionOf(predicate, options);
    let terminal: QueryOp = { $type: op, orDefault };
    let sensitive = false;
    if (condition !== undefined) {
      this.#expect(["rows", "ordered"], `A condition on ${op}()`);
      const expression = this.#expression(condition, "A condition");
      terminal = { $type: op, orDefault, predicate: expression.node };
      sensitive = expression.sensitive;
    }

    return present(await this.#send([terminal], "Single", rows => rows, sent, sensitive), orDefault);
  }

  first(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("first", false, predicate, options);
  }

  firstOrDefault(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("first", true, predicate, options);
  }

  single(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("single", false, predicate, options);
  }

  singleOrDefault(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("single", true, predicate, options);
  }

  last(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("last", false, predicate, options);
  }

  lastOrDefault(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#element("last", true, predicate, options);
  }

  async elementAt(index: number, options?: QueryOptions): Promise<unknown> {
    return present(await this.#send([{ $type: "skip", count: index }, { $type: "first", orDefault: false }], "Single", rows => rows, options), false);
  }

  minBy(key: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.orderBy(key).first(undefined, options);
  }

  maxBy(key: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.orderByDescending(key).first(undefined, options);
  }

  #scalar(op: "count" | "longCount" | "any" | "all", predicate: Optional, options: QueryOptions | undefined): Promise<unknown> {
    const [condition, sent] = conditionOf(predicate, options);
    let answers: Scalar = "bool";
    if (op === "count") {
      answers = "int";
    }

    if (op === "longCount") {
      answers = "long";
    }

    const plan = () => valuePlan({ scalar: answers });
    if (condition === undefined) {
      if (op === "all") {
        throw new Error("all() asks whether every row meets a condition, so it needs one.");
      }

      return this.#send([{ $type: op }], "Scalar", plan, sent);
    }

    this.#expect(["rows", "ordered"], `A condition on ${op}()`);
    const expression = this.#expression(condition, "A condition");
    return this.#send([{ $type: op, predicate: expression.node }], "Scalar", plan, sent, expression.sensitive);
  }

  count(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#scalar("count", predicate, options);
  }

  longCount(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#scalar("longCount", predicate, options);
  }

  any(predicate?: Optional, options?: QueryOptions): Promise<unknown> {
    return this.#scalar("any", predicate, options);
  }

  all(predicate: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.#scalar("all", predicate, options);
  }

  #fold(function_: "Sum" | "Average" | "Min" | "Max", selector: (_: never) => unknown, options: QueryOptions | undefined): Promise<unknown> {
    this.#expect(["rows", "ordered"], `${function_.toLowerCase()}()`);
    const selected = this.#expression(selector, "What to fold");
    let value = selected.value;
    // An average of whole numbers is a double, as C#'s Average is; of decimals or floats, one of those.
    if (function_ === "Average" &&
        value !== undefined &&
        "scalar" in value &&
        value.scalar !== "decimal" &&
        value.scalar !== "float") {
      value = { scalar: "double" };
    }

    return this.#send([{ $type: "aggregate", function: function_, selector: selected.node }], "Scalar", () => valuePlan(value), options, selected.sensitive);
  }

  sum(selector: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.#fold("Sum", selector, options);
  }

  average(selector: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.#fold("Average", selector, options);
  }

  min(selector: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.#fold("Min", selector, options);
  }

  max(selector: (_: never) => unknown, options?: QueryOptions): Promise<unknown> {
    return this.#fold("Max", selector, options);
  }

  // The options may stand in for the size, or for the cursor, as the overloads of Final.page have them.
  page(size?: number | QueryOptions, cursor?: string | QueryOptions, options?: QueryOptions): Promise<unknown> {
    if (typeof size === "object") {
      return this.#page(undefined, undefined, size);
    }

    if (typeof cursor === "object") {
      return this.#page(size, undefined, cursor);
    }

    return this.#page(size, cursor, options);
  }

  #page(size: number | undefined, cursor: string | undefined, options: QueryOptions | undefined): Promise<unknown> {
    return this.#send([{
      $type: "page",
      ...(size === undefined ? {} : { size }),
      ...(cursor === undefined ? {} : { cursor })
    }], "Page", rows => ({
      kind: "object",
      members: [
        { key: "items", wire: "Items", plan: { kind: "array", element: rows } },
        { key: "hasMore", wire: "HasMore", plan: valuePlan({ scalar: "bool" }) },
        { key: "cursor", wire: "Cursor", plan: valuePlan({ scalar: "string" }), optional: true },
        { key: "previous", wire: "Previous", plan: valuePlan({ scalar: "string" }), optional: true }
      ]
    }), options);
  }

  // The request a terminal sends, whether it reads anything sensitive, and what its rows are.
  #prepare(terminal: readonly QueryOp[]): { request: QueryRequest; sensitive: boolean; rows: Plan } {
    const pipeline = [...this.#state.ops];
    const last = terminal.at(-1);
    pipeline.push(...terminal.slice(0, -1));
    const projected = this.#addDefaultProjection(pipeline, last);
    if (last !== undefined) {
      pipeline.push(last);
    }

    const { client } = this.#state;
    let request: QueryRequest = { version: WireFormat.Version, root: this.#state.root, pipeline };
    if (client.options.stamp !== false) {
      request = { ...request, stamp: client.schema.stamp };
    }

    return { request, sensitive: this.#state.sensitive || projected.sensitive, rows: this.#state.plan ?? projected.plan };
  }

  // A query writing no projection asks for the model's scalar members by name, as the C# client's
  // AddDefaultProjection does, so the rows come back keyed by the names this client knows.
  #addDefaultProjection(pipeline: QueryOp[], terminal: QueryOp | undefined): { plan: Plan; sensitive: boolean } {
    const { client, model } = this.#state;
    if (model === undefined) {
      return { plan: valuePlan(undefined), sensitive: false };
    }

    const described = client.scope.model(model);
    const members = described.defaultProjection;
    if (client.options.defaultProjection === "server" ||
        members.length === 0 ||
        terminal?.$type === "count" ||
        terminal?.$type === "longCount" ||
        terminal?.$type === "any" ||
        terminal?.$type === "all" ||
        terminal?.$type === "aggregate" ||
        ((terminal?.$type === "first" || terminal?.$type === "single" || terminal?.$type === "last") && terminal.predicate !== undefined) ||
        pipeline.some(_ => _.$type === "select" || _.$type === "groupBy" || _.$type === "join" || _.$type === "set")) {
      // The server projects the row itself, and a row it returns whole may hold anything marked.
      return { plan: withAttachments({ kind: "model", model }, this.#wholeRow(pipeline)), sensitive: client.scope.marks(model) };
    }

    // Read before the projection is added, which is the query's own and rewrites nothing.
    const attachments = this.#wholeRow(pipeline);
    pipeline.push({
      $type: "select",
      projection: { members: members.map(_ => ({ name: _, value: { $type: "node", node: { $type: "member", path: [_] } } })) }
    });

    const planned: PlanMember[] = [];
    let sensitive = described.sensitive === true;
    for (const wire of members) {
      const [key, member] = client.scope.memberNamed(model, wire);
      sensitive ||= member.sensitive === true;
      let value: ValueInfo | undefined;
      if (member.shape.kind === "value") {
        value = member.shape.value;
      }

      planned.push({ key, wire, plan: valuePlan(value) });
    }

    return { plan: withAttachments({ kind: "object", members: planned }, attachments), sensitive };
  }

  // A row returned whole carries every attachment its model declares, each fetched by the key that came
  // back with it. One whose rows were rewritten into something else carries none it could fetch.
  #wholeRow(pipeline: readonly QueryOp[]): readonly AttachmentBinding[] {
    const { client, model } = this.#state;
    if (model === undefined ||
        pipeline.some(_ => _.$type === "select" || _.$type === "groupBy" || _.$type === "join" || _.$type === "set")) {
      return [];
    }

    const scope = client.scope;
    const bindings: AttachmentBinding[] = [];
    let current: string | undefined = model;
    while (current !== undefined) {
      const described = scope.model(current);
      for (const [name, member] of Object.entries(described.members)) {
        if (member.shape.kind !== "attachment") {
          continue;
        }

        const reference = new AttachmentReference(scope, model, name, member.name, []);
        bindings.push({
          target: [name],
          root: reference.root,
          member: reference.member,
          keys: reference.keys.map(_ => ({ path: [scope.memberNamed(model, _.member)[0]], value: _.value }))
        });
      }

      current = described.base;
    }

    if (bindings.length > 0) {
      const rewritten = pipeline.find(_ => _.$type === "distinct" || _.$type === "selectMany");
      if (rewritten !== undefined) {
        this.#carry(`${rewritten.$type}()`, true);
      }
    }

    return bindings;
  }

  async #send(terminal: readonly QueryOp[], kind: ResultKind, payload: (rows: Plan) => Plan, options: QueryOptions | undefined, sensitive = false): Promise<unknown> {
    const { client } = this.#state;
    const prepared = this.#prepare(terminal);
    const transport = client.options.transport;
    if (transport === undefined) {
      throw new Error("This client has no transport to send its requests with: give createScry one, such as httpTransport().");
    }

    let answer: Answer;
    try {
      answer = await transport.query(prepared.request, {
        json: serializeRequest(prepared.request),
        sensitive: prepared.sensitive || sensitive,
        urlLimit: client.schema.queryUrlLimit,
        ...signalOf(options),
        ...this.#headers()
      });
    } catch (error) {
      if (error instanceof ScryRequestError) {
        client.observe(error.serverStamp, error.serverWireVersion);
        if (error.code === "StaleClient") {
          throw new ScryStaleClientError(error.message);
        }
      }

      throw error;
    }

    client.observe(answer.stamp, answer.wireVersion);
    let json = answer.json;
    if (json === undefined) {
      if (answer.text === undefined) {
        throw new ScryWireError("The transport answered with nothing.");
      }

      json = parseJson(answer.text);
    }

    return this.#read(json, kind, payload(prepared.rows), answer.parts);
  }

  // A response envelope's payload, read as the query's terminal answers it.
  #read(envelope: Json, kind: ResultKind, plan: Plan, parts?: readonly Uint8Array[]): unknown {
    const { client } = this.#state;
    if (isObject(envelope)) {
      client.heard(envelope);
    }

    if (!isObject(envelope) ||
        !Object.hasOwn(envelope, "payload")) {
      throw new ScryWireError("The response is not a query's answer.");
    }

    if (envelope["kind"] !== kind) {
      throw new ScryWireError(`The server answered a ${kind} query with ${JSON.stringify(envelope["kind"])}.`);
    }

    // A single that matched more than one row, in either form: the server sends neither row.
    if (envelope["multiple"] === true) {
      throw new Error("The sequence contains more than one element.");
    }

    return new Decoder(client.scope, aliases(envelope["enumAliases"]), parts, attachments(client)).decode(envelope["payload"]!, plan);
  }

  // Streaming.

  /** The rows as they arrive, rather than once the last of them has. */
  stream(options?: QueryOptions): AsyncIterable<unknown> {
    const { client } = this.#state;
    const transport = client.options.transport;
    if (transport?.stream === undefined) {
      throw new Error("This client's transport does not stream: httpTransport() does.");
    }

    const prepared = this.#prepare([]);
    const open = transport.stream.bind(transport);
    const scope = client.scope;
    const signal = options?.signal;
    const headers = () => this.#headers();
    return {
      async *[Symbol.asyncIterator]() {
        const lines = open(prepared.request, {
          json: serializeRequest(prepared.request),
          sensitive: prepared.sensitive,
          urlLimit: client.schema.queryUrlLimit,
          ...signalOf(options),
          ...headers()
        });
        let decoder: Decoder | undefined;
        let closed = false;
        try {
          for await (const item of lines) {
            let line: string;
            let parts: readonly Uint8Array[] | undefined;
            if (typeof item === "string") {
              line = item;
            } else {
              line = item.line;
              parts = item.parts;
            }

            if (line.length === 0) {
              continue;
            }

            const json = parseJson(line);
            // A marker's first member says so, and no row's member can start with '$'.
            if (isObject(json) &&
                Object.keys(json)[0] === ScryStream.MarkerProperty) {
              const marker = json[ScryStream.MarkerProperty];
              if (marker === ScryStream.Begin) {
                client.heard(json);
                decoder = new Decoder(scope, aliases(json["enumAliases"]), undefined, attachments(client));
                continue;
              }

              if (marker === ScryStream.End) {
                closed = true;
                break;
              }

              if (marker === ScryStream.Error) {
                throw streamFailure(json);
              }

              continue;
            }

            if (decoder === undefined) {
              throw new ScryWireError("The stream sent a row before its opening marker.");
            }

            decoder.parts = parts;
            yield decoder.decode(json, prepared.rows);
          }
        } catch (error) {
          // A connection abandoned part way fails however it was cut, and it was cut by the signal.
          signal?.throwIfAborted();
          throw error;
        }

        // Nor is a stream that stopped at the signal one the server cut off.
        signal?.throwIfAborted();
        // A stream commits to success before its first row, so one cut off part way looks complete
        // unless its closing marker is required.
        if (!closed) {
          throw new ScryWireError("The stream ended without its closing marker: it was cut off part way.");
        }
      }
    };
  }

  // Live queries.

  live(options?: QueryOptions): LiveQuery<unknown> {
    return this.#live([], "List", rows => ({ kind: "array", element: rows }), options);
  }

  liveCount(predicate?: Optional, options?: QueryOptions): LiveQuery<unknown> {
    return this.#liveScalar("count", "int", predicate, options);
  }

  liveLongCount(predicate?: Optional, options?: QueryOptions): LiveQuery<unknown> {
    return this.#liveScalar("longCount", "long", predicate, options);
  }

  liveAny(predicate?: Optional, options?: QueryOptions): LiveQuery<unknown> {
    return this.#liveScalar("any", "bool", predicate, options);
  }

  liveFirstOrDefault(predicate?: Optional, options?: QueryOptions): LiveQuery<unknown> {
    return this.#liveElement("first", predicate, options);
  }

  liveSingleOrDefault(predicate?: Optional, options?: QueryOptions): LiveQuery<unknown> {
    return this.#liveElement("single", predicate, options);
  }

  #liveScalar(op: "count" | "longCount" | "any", answers: Scalar, predicate: Optional, options: QueryOptions | undefined): LiveQuery<unknown> {
    const [condition, sent] = conditionOf(predicate, options);
    let terminal: QueryOp = { $type: op };
    let sensitive = false;
    if (condition !== undefined) {
      this.#expect(["rows", "ordered"], `A condition on live${op.charAt(0).toUpperCase()}${op.slice(1)}()`);
      const expression = this.#expression(condition, "A condition");
      terminal = { $type: op, predicate: expression.node };
      sensitive = expression.sensitive;
    }

    return this.#live([terminal], "Scalar", () => valuePlan({ scalar: answers }), sent, sensitive);
  }

  #liveElement(op: "first" | "single", predicate: Optional, options: QueryOptions | undefined): LiveQuery<unknown> {
    const [condition, sent] = conditionOf(predicate, options);
    let terminal: QueryOp = { $type: op, orDefault: true };
    let sensitive = false;
    if (condition !== undefined) {
      this.#expect(["rows", "ordered"], `A condition on a live ${op}`);
      const expression = this.#expression(condition, "A condition");
      terminal = { $type: op, orDefault: true, predicate: expression.node };
      sensitive = expression.sensitive;
    }

    return this.#live([terminal], "Single", rows => rows, sent, sensitive);
  }

  // The request is made now, so the values a query closes over are read once, as the C# client does.
  #live(terminal: readonly QueryOp[], kind: ResultKind, payload: (rows: Plan) => Plan, options: QueryOptions | undefined, sensitive = false): LiveQuery<unknown> {
    const { client } = this.#state;
    const transport = client.options.transport;
    if (transport?.subscribe === undefined) {
      throw new Error("This client's transport cannot hold a query open: httpTransport() can.");
    }

    const prepared = this.#prepare(terminal);
    const json = serializeRequest(prepared.request);
    const plan = payload(prepared.rows);
    const subscribe = transport.subscribe.bind(transport);
    return new LiveQuery(
      (lastEventId, signal) => subscribe(prepared.request, {
        json,
        sensitive: prepared.sensitive || sensitive,
        urlLimit: client.schema.queryUrlLimit,
        lastEventId,
        signal,
        ...this.#headers()
      }),
      data => this.#read(parseJson(data), kind, plan),
      client.options.retry ?? backoff,
      options?.signal,
      prepared.request);
  }
}

// A stream's error marker, surfaced as the same failure its status would have been before the first row.
function streamFailure(marker: { [key: string]: Json }): Error {
  const refusal = refusalIn(marker);
  if (refusal === undefined) {
    return new ScryWireError("The server ended the stream early, giving no reason.");
  }

  if (refusal.code === "StaleClient") {
    return new ScryStaleClientError(refusal.error);
  }

  return refused(statusFor(refusal.code), refusal, {});
}

// What an element terminal answers: its row, or none, which only an OrDefault one may answer with.
function present(row: unknown, orDefault: boolean): unknown {
  if (row === null &&
      !orDefault) {
    throw new Error("The sequence contains no elements.");
  }

  return row;
}

// The renames a response describes for a client generated before them.
function aliases(json: Json | undefined): EnumAlias[] | undefined {
  if (!Array.isArray(json)) {
    return undefined;
  }

  const read: EnumAlias[] = [];
  for (const alias of json) {
    if (typeof alias !== "object" ||
        alias === null ||
        Array.isArray(alias) ||
        alias instanceof RawNumber) {
      continue;
    }

    const { enumName, valueName, previousNames } = alias;
    if (typeof enumName === "string" &&
        typeof valueName === "string" &&
        Array.isArray(previousNames)) {
      read.push({ enumName, valueName, previousNames: previousNames.filter(_ => typeof _ === "string") });
    }
  }

  return read;
}

function asQuery(value: unknown, what: string): Query {
  if (!(value instanceof Query)) {
    throw new Error(`${what} is a query of this client's.`);
  }

  return value;
}

// A key built of several members joins on all of them, position by position; one of one is the member.
function joinKey(value: unknown): Expression {
  refuseAttachment(value);
  if (value instanceof Expression) {
    return value;
  }

  if (typeof value !== "object" ||
      value === null) {
    throw new Error("A join key is an expression, or an object of expressions joining on all of them.");
  }

  const parts = Object.values(value);
  for (const part of parts) {
    if (!(part instanceof Expression)) {
      throw new Error("Every member of a composite join key is an expression.");
    }
  }

  const expressions = parts as Expression[];
  if (expressions.length === 0) {
    throw new Error("A composite join key needs at least one member.");
  }

  if (expressions.length === 1) {
    return expressions[0]!;
  }

  return new Expression(
    { $type: "compositeKey", parts: expressions.map(_ => _.node) },
    { value: undefined, nullable: false },
    expressions[0]!.scope,
    expressions.some(_ => _.sensitive));
}

// A join's result names a member of either row, or over a group join an aggregate of the group.
function joinMembers(value: unknown, kind: JoinOp["kind"]): [JoinMember[], boolean, Plan] {
  if (typeof value !== "object" ||
      value === null ||
      value instanceof Expression) {
    throw new Error("A join's result is an object, each of its members read off the outer or inner row.");
  }

  const members: JoinMember[] = [];
  const planned: PlanMember[] = [];
  let sensitive = false;
  for (const [key, member] of Object.entries(value)) {
    if (!(member instanceof Expression)) {
      throw new Error(`The join's '${key}' is not read off either row.`);
    }

    sensitive ||= member.sensitive;
    const name = wireName(key);
    planned.push({ key, wire: name, plan: valuePlan(member.value) });
    if (kind === "Group" &&
        member.node.$type === "aggregate") {
      const { $type: _, ...aggregate } = member.node;
      members.push({ name, side: "Inner", path: [], aggregate });
      continue;
    }

    if (member.node.$type !== "member" ||
        member.side === undefined) {
      throw new Error(`The join's '${key}' has to be a member path on the outer or inner row.`);
    }

    members.push({ name, side: member.side, path: member.node.path });
  }

  if (members.length === 0) {
    throw new Error("A join must project at least one member.");
  }

  return [members, sensitive, { kind: "object", members: planned }];
}

// The other side of a join or a set operation crosses as a pipeline of its own:
// Where* [OrderBy ThenBy* (Skip [Take] | Take)].
function sidePipeline(ops: readonly QueryOp[], side: string): { ops?: QueryOp[] } {
  refuseLifting(ops, side);
  let stage = 0;
  for (const op of ops) {
    if (op.$type === "where" && stage === 0) {
      continue;
    }

    if (op.$type === "orderBy" && stage === 0) {
      stage = 1;
      continue;
    }

    if (op.$type === "thenBy" && stage === 1) {
      continue;
    }

    if (op.$type === "skip" && stage === 1) {
      stage = 2;
      continue;
    }

    if (op.$type === "take" && (stage === 1 || stage === 2)) {
      stage = 3;
      continue;
    }

    throw new Error(`'${op.$type}' is not supported on ${side}: ${sideOps}.`);
  }

  if (stage === 1) {
    throw new Error(`An ordering on ${side} must be bounded by skip() or take(): unbounded, a subquery discards it.`);
  }

  if (ops.length === 0) {
    return {};
  }

  return { ops: [...ops] };
}

// A membership source's filters cross as the one predicate its node carries.
function foldedFilter(ops: readonly QueryOp[]): Node | undefined {
  let predicate: Node | undefined;
  for (const op of ops) {
    if (op.$type !== "where") {
      continue;
    }

    if (predicate === undefined) {
      predicate = op.predicate;
    } else {
      predicate = { $type: "binary", op: "AndAlso", left: predicate, right: op.predicate };
    }
  }

  return predicate;
}

// Lifting the filters is the whole query's to ask, so a side asking would be asking for its outer query.
function refuseLifting(ops: readonly QueryOp[], side: string): void {
  if (ops.some(_ => _.$type === "ignoreQueryFilters")) {
    throw new Error(`ignoreQueryFilters() is not supported on ${side}: it applies to the whole query, so call it on the outer query.`);
  }
}

/** A value a source holds where its filter does, as a set to look a value up in. */
export function inSource(value: Expression, sourceQuery: unknown, selector: (_: never) => unknown): Expression {
  const source = asQuery(sourceQuery, "The source a value is looked up in");
  const { model, ops, root, client } = source.state;
  refuseLifting(ops, "a source a value is looked up in");
  if (model === undefined ||
      ops.some(_ => _.$type !== "where")) {
    throw new Error("The source a value is looked up in carries filters only.");
  }

  const selected = (selector as (_: unknown) => unknown)(row(client.scope, model, [], false));
  if (!(selected instanceof Expression)) {
    throw new Error("What a source's rows are looked up by is an expression.");
  }

  const predicate = foldedFilter(ops);
  const node: InSourceNode = {
    $type: "inSource",
    value: value.node,
    root,
    selector: selected.node,
    ...(predicate === undefined ? {} : { predicate })
  };
  return new Expression(node, { value: { scalar: "bool" }, nullable: false }, value.scope, value.sensitive || selected.sensitive || source.state.sensitive);
}
