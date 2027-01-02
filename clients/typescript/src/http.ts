// Sends requests to the endpoint MapScry mapped, over fetch: a query, or a batch of them, as a URL where
// it fits in one and reads nothing sensitive, which is what lets the caller's own cache keep the answer,
// and as a body otherwise. What the server says about itself on every response, its schema stamp and its
// URL budget, is read off whichever response says it. Beside the query endpoint MapScry maps
// `…/batch`, `…/stream` (newline-delimited JSON) and `…/subscribe` (server-sent events), and, where
// commands are on, `…/command`, `…/command/{id}` and `…/capabilities`, and, where the server keeps a
// command mailbox, `…/command/mailbox` (server-sent events) and `…/command/mailbox/ack`.

import { QueryUrl, ScryBinary, ScryCommandProtocol, ScryLive, ScryStream, WireFormat } from "./wire.ts";
import type { QueryRequest } from "./wire.ts";
import { refused, ScryNotServedError, ScryRequestError, ScryWireError, statusFor, type ServerSaid } from "./errors.ts";
import { formFor, type Form } from "./request/url.ts";
import { framed, type UploadPart } from "./commands/upload.ts";
import { parseJson } from "./response/json.ts";
import { boundaryOf, isBinary, readMultipart, sections } from "./response/multipart.ts";
import { refusalIn } from "./response/refusal.ts";
import type { Answer, AttachmentAnswer, BatchContext, LiveContext, LiveEvent, RequestContext, StreamLine, Transport } from "./query/query.ts";

export interface HttpOptions {
  /** The endpoint MapScry was given: absolute, or relative to a page's own origin in a browser. */
  readonly endpoint: string | URL;
  /** The fetch to send with. The global one by default. */
  readonly fetch?: typeof fetch;
  /** Headers every request carries, such as an authorization; a function is asked each time. */
  readonly headers?: Readonly<Record<string, string>> | (() => Readonly<Record<string, string>> | Promise<Readonly<Record<string, string>>>);
}

const json = "application/json; charset=utf-8";

// A command is answered as JSON where the server decided it at once, and as events where it did not.
const receiptTypes = `application/json, ${ScryLive.ContentType}`;

export function httpTransport(options: HttpOptions): Transport {
  const send = options.fetch ?? globalThis.fetch;
  const endpoint = String(options.endpoint);
  const base = withoutTrailingSlashes(endpoint);
  const beside = (route: string) => `${base}/${route}`;
  // The longest URL this transport asks with: what the server advertises, never past what a refusal
  // in front of it proved.
  let advertised: number | undefined;
  let ingress = Number.POSITIVE_INFINITY;

  async function headers(): Promise<Record<string, string>> {
    if (typeof options.headers === "function") {
      return { ...await options.headers() };
    }

    return { ...options.headers };
  }

  async function ask(url: string, form: Form, context: RequestContext): Promise<Response> {
    if (form.kind === "url") {
      const separator = url.includes("?") ? "&" : "?";
      return send(`${url}${separator}${QueryUrl.Parameter}=${form.query}`, {
        method: "GET",
        headers: written(await headers(), context.headers),
        ...signalled(context.signal)
      });
    }

    return post(url, form.body, {}, context.signal, context.headers);
  }

  // A query or a batch, asked in the form it can travel in, and asked again as a body where a URL was
  // refused for being one.
  async function exchange(url: string, context: RequestContext): Promise<Answer> {
    let form = await formFor(context.json, context.sensitive, limit(context));
    let response = await ask(url, form, context);
    let server = learn(response);

    // A URL refused before it reached the server carries no budget to learn from, so the query is
    // asked again as a body, and nothing as long is asked as a URL again: nothing at all after a 405,
    // which says no URL form is mapped here.
    if (form.kind === "url") {
      const ceiling = urlCeiling(response, form.query.length);
      if (ceiling !== undefined) {
        ingress = Math.min(ingress, ceiling);
        form = { kind: "body", body: context.json };
        response = await ask(url, form, context);
        server = { ...server, ...learn(response) };
      }
    }

    // The server marks a member sensitive that this client was generated before, and refuses the
    // URL for it: worth one more round trip, as the same request in a body.
    if (form.kind === "url" &&
        !response.ok) {
      const text = await response.text();
      if (refusalIn(tryParse(text))?.requiresBody !== true) {
        context.onResponseHeaders?.(response.headers);
        throw failure(response.status, text, server);
      }

      form = { kind: "body", body: context.json };
      response = await ask(url, form, context);
      server = { ...server, ...learn(response) };
    }

    context.onResponseHeaders?.(response.headers);
    return read(response, server);
  }

  async function post(url: string, body: string | Blob, extra: Record<string, string>, signal: AbortSignal | undefined, query?: Headers): Promise<Response> {
    return send(url, {
      method: "POST",
      headers: { ...written(await headers(), query), "Content-Type": json, ...extra },
      body,
      ...signalled(signal)
    });
  }

  // What the server says about itself, from any response: its refusals carry it too.
  function learn(response: Response): ServerSaid {
    const limit = response.headers.get(WireFormat.UrlLimitHeader);
    if (limit !== null &&
        /^\d+$/.test(limit)) {
      advertised = Number(limit);
    }

    const stamp = response.headers.get(WireFormat.SchemaStampHeader);
    const version = response.headers.get(WireFormat.VersionHeader);
    return {
      ...(stamp === null ? {} : { stamp }),
      // One this client cannot read says nothing of how new the server is.
      ...(version !== null && /^[1-9]\d*$/.test(version) ? { wireVersion: Number(version) } : {})
    };
  }

  function limit(context: RequestContext): number {
    return Math.min(advertised ?? context.urlLimit, ingress);
  }

  async function refuse(response: Response, server: ServerSaid): Promise<never> {
    throw failure(response.status, await response.text(), server);
  }

  // A response's JSON, or where it carries binary parts, its parts and then the envelope after them.
  async function read(response: Response, server: ServerSaid): Promise<Answer> {
    if (!response.ok) {
      return refuse(response, server);
    }

    if (mediaType(response) !== ScryBinary.ContentType) {
      return answered(await response.text(), server);
    }

    const { envelope, parts } = await readMultipart(bodyOf(response), boundaryOf(response.headers.get("Content-Type")!));
    return { ...answered(envelope, server), parts };
  }

  async function get(url: string, accept: string, signal: AbortSignal | undefined): Promise<Response> {
    return send(url, { method: "GET", headers: { ...await headers(), Accept: accept }, ...signalled(signal) });
  }

  // A command's receipts, however they were answered: one as JSON, or a stream of them as events,
  // framed as a live query's answers are and ended by the outcome, by an end the server sent to bound
  // the stream's life, or cut.
  async function* receipts(response: Response, bareRefusalIsNotServing: boolean, signal: AbortSignal): AsyncIterable<Answer> {
    const server = learn(response);
    if (!response.ok) {
      const text = await response.text();

      // No such route, and no word from the endpoint: the server maps none, since commands are off. A
      // 404 with the endpoint's own body is about the target, not the route.
      if (bareRefusalIsNotServing &&
          (response.status === 404 || response.status === 405) &&
          (refusalIn(tryParse(text))?.error ?? "").length === 0) {
        throw notServingCommands();
      }

      throw failure(response.status, text, server);
    }

    const type = mediaType(response);
    if (type === "application/json") {
      yield answered(await response.text(), server);
      return;
    }

    // A success that is neither is somebody else's answer: a single-page app's fallback route serving
    // its index page for a path the server does not map, usually.
    if (type !== ScryLive.ContentType) {
      throw notServingCommands();
    }

    for await (const event of events(lines(response, signal))) {
      if (event.event === ScryLive.Result) {
        yield answered(event.data, server);
        continue;
      }

      if (event.event === ScryLive.Error) {
        throw failure(statusFor(refusalIn(tryParse(event.data))?.code), event.data, server);
      }

      if (event.event === ScryLive.End) {
        return;
      }

      // A heartbeat, or an event from a server newer than this client.
    }
  }

  return {
    query(_request: QueryRequest, context: RequestContext): Promise<Answer> {
      return exchange(endpoint, context);
    },

    batch(context: BatchContext): Promise<Answer> {
      return exchange(beside("batch"), context);
    },

    async *stream(_request: QueryRequest, context: RequestContext): AsyncIterable<string | StreamLine> {
      const connection = linked(context.signal);
      try {
        const response = await post(beside("stream"), context.json, {}, connection.signal, context.headers);
        context.onResponseHeaders?.(response.headers);
        const server = learn(response);
        if (!response.ok) {
          await refuse(response, server);
        }

        const type = mediaType(response);
        if (type === ScryBinary.ContentType) {
          yield* streamedParts(bodyOf(response), boundaryOf(response.headers.get("Content-Type")!), connection.signal);
          return;
        }

        if (type !== ScryStream.ContentType) {
          throw new ScryWireError(`The stream was answered as '${type}', not newline-delimited JSON.`);
        }

        yield* lines(response, connection.signal);
      } finally {
        connection.abort();
      }
    },

    async *subscribe(_request: QueryRequest, context: LiveContext): AsyncIterable<LiveEvent> {
      const connection = linked(context.signal);
      try {
        const extra: Record<string, string> = { Accept: ScryLive.ContentType };
        if (context.lastEventId !== undefined) {
          extra[ScryLive.LastEventIdHeader] = context.lastEventId;
        }

        const response = await post(beside(ScryLive.Route), context.json, extra, connection.signal, context.headers);
        context.onResponseHeaders?.(response.headers);
        const server = learn(response);
        if (response.status === 404 ||
            response.status === 405) {
          throw new ScryNotServedError("This server is not serving live queries: ScryOptions.MaxSubscriptions maps the route, at how many it may hold open at once.");
        }

        if (!response.ok) {
          await refuse(response, server);
        }

        if (mediaType(response) !== ScryLive.ContentType) {
          throw new ScryNotServedError("This server is not serving live queries: the route did not answer with an event stream.");
        }

        yield* events(lines(response, connection.signal));
      } finally {
        connection.abort();
      }
    },

    async *command(body: string, signal: AbortSignal): AsyncIterable<Answer> {
      const connection = linked(signal);
      try {
        const response = await post(beside(ScryCommandProtocol.Route), body, { Accept: receiptTypes }, connection.signal);
        yield* receipts(response, true, connection.signal);
      } finally {
        connection.abort();
      }
    },

    async *upload(command: string, files: readonly UploadPart[], signal: AbortSignal): AsyncIterable<Answer> {
      const connection = linked(signal);
      try {
        const { contentType, body } = framed(command, files);
        const response = await post(beside(ScryCommandProtocol.Route), body, { Accept: receiptTypes, "Content-Type": contentType }, connection.signal);
        yield* receipts(response, true, connection.signal);
      } finally {
        connection.abort();
      }
    },

    async *receipt(id: string, signal: AbortSignal): AsyncIterable<Answer> {
      const connection = linked(signal);
      try {
        const response = await get(beside(`${ScryCommandProtocol.Route}/${encodeURIComponent(id)}`), receiptTypes, connection.signal);
        yield* receipts(response, false, connection.signal);
      } finally {
        connection.abort();
      }
    },

    async *mailbox(signal: AbortSignal): AsyncIterable<Answer> {
      const connection = linked(signal);
      try {
        const response = await get(beside(ScryCommandProtocol.MailboxRoute), ScryLive.ContentType, connection.signal);
        const server = learn(response);
        if (!response.ok) {
          const text = await response.text();

          // No such route, and no word from the endpoint: the server maps none, since it keeps no mailbox.
          if ((response.status === 404 || response.status === 405) &&
              (refusalIn(tryParse(text))?.error ?? "").length === 0) {
            throw notKeepingMailbox();
          }

          throw failure(response.status, text, server);
        }

        // A success that is not a stream is somebody else's answer, as a command's is.
        if (mediaType(response) !== ScryLive.ContentType) {
          throw notKeepingMailbox();
        }

        for await (const event of events(lines(response, connection.signal))) {
          if (event.event === ScryLive.Result) {
            yield answered(event.data, server);
            continue;
          }

          if (event.event === ScryLive.Error) {
            throw failure(statusFor(refusalIn(tryParse(event.data))?.code), event.data, server);
          }

          if (event.event === ScryLive.End) {
            return;
          }

          // A heartbeat, or an event from a server newer than this client.
        }
      } finally {
        connection.abort();
      }
    },

    async acknowledge(body: string, signal?: AbortSignal): Promise<void> {
      const response = await post(beside(ScryCommandProtocol.AcknowledgeRoute), body, {}, signal);
      const server = learn(response);
      if (response.ok) {
        await response.body?.cancel();
        return;
      }

      const text = await response.text();
      if ((response.status === 404 || response.status === 405) &&
          (refusalIn(tryParse(text))?.error ?? "").length === 0) {
        throw notKeepingMailbox();
      }

      throw failure(response.status, text, server);
    },

    async attachment(body: string, signal?: AbortSignal): Promise<AttachmentAnswer> {
      const response = await post(beside("attachment"), body, {}, signal);
      const server = learn(response);

      // The row was readable and the value is null.
      if (response.status === 204) {
        await response.body?.cancel();
        return server;
      }

      // Refused, absent or hidden by a row policy, which the server answers alike and with nothing.
      if (response.status === 404 &&
          (await response.clone().text()).length === 0) {
        throw new ScryRequestError(404, "Unknown", "The server would not hand the attachment over: its row is absent, hidden by a policy, or refused by the attachment's check, which it answers alike.", false, server.stamp, undefined, server.wireVersion);
      }

      if (!response.ok) {
        return refuse(response, server);
      }

      const length = response.headers.get("Content-Length");
      return {
        ...server,
        content: {
          contentType: response.headers.get("Content-Type") ?? ScryBinary.PartContentType,
          length: length === null ? undefined : Number(length),
          // Piped at once: fetch cancels the body of a Response collected unread, and nothing keeps this
          // Response once the content is handed over. A body locked to a pipe is one it leaves alone.
          body: response.body === null
            ? new ReadableStream({ start: _ => _.close() })
            : response.body.pipeThrough(new TransformStream<Uint8Array, Uint8Array>())
        }
      };
    },

    async capabilities(signal?: AbortSignal): Promise<Answer | undefined> {
      const response = await get(beside(ScryCommandProtocol.CapabilitiesRoute), "application/json", signal);
      const server = learn(response);

      // No route: commands are off, and there is nothing this caller may send.
      if (response.status === 404 ||
          response.status === 405) {
        return undefined;
      }

      const text = await response.text();
      if (!response.ok) {
        throw failure(response.status, text, server);
      }

      if (mediaType(response) !== "application/json") {
        return undefined;
      }

      return answered(text, server);
    }
  };
}

function notKeepingMailbox(): ScryNotServedError {
  return new ScryNotServedError("This server keeps no command mailbox: ScryOptions.UseCommandMailbox maps the routes.");
}

function notServingCommands(): ScryNotServedError {
  return new ScryNotServedError("This server is not serving commands: ScryOptions.MaxPendingCommands maps the routes, at how many it may have in flight at once.");
}

// The transport's headers, with a query's own written over any of the same name.
function written(configured: Record<string, string>, query: Headers | undefined): Record<string, string> {
  if (query === undefined) {
    return configured;
  }

  const headers = { ...configured };
  query.forEach((value, name) => {
    for (const key of Object.keys(headers)) {
      if (key.toLowerCase() === name) {
        delete headers[key];
      }
    }

    headers[name] = value;
  });
  return headers;
}

function signalled(signal: AbortSignal | undefined): { signal?: AbortSignal } {
  if (signal === undefined) {
    return {};
  }

  return { signal };
}

// A connection of its own, ended when the caller's signal is, for its reason, or when what reads it
// stops reading.
function linked(signal: AbortSignal | undefined): AbortController {
  const connection = new AbortController();
  if (signal === undefined) {
    return connection;
  }

  if (signal.aborted) {
    connection.abort(signal.reason);
    return connection;
  }

  const forward = () => connection.abort(signal.reason);
  signal.addEventListener("abort", forward, { once: true });
  // Each reader aborts its connection once done with it, which lets go of a signal that outlives it.
  connection.signal.addEventListener("abort", () => signal.removeEventListener("abort", forward), { once: true });
  return connection;
}

function bodyOf(response: Response): ReadableStream<Uint8Array> {
  if (response.body === null) {
    throw new ScryWireError("A multipart response arrived with no body.");
  }

  return response.body;
}

// A stream that carries binary parts: sections of lines, markers and rows, between which come the parts
// the next row references. A row's placeholders index the parts since the line before it.
async function* streamedParts(body: ReadableStream<Uint8Array>, boundary: string, signal: AbortSignal): AsyncIterable<StreamLine> {
  let parts: Uint8Array[] = [];
  for await (const section of sections(body, boundary, signal)) {
    if (isBinary(section)) {
      parts.push(section.body);
      continue;
    }

    if (section.type !== ScryStream.ContentType) {
      throw new ScryWireError(`A streamed multipart section was '${section.type}', neither a binary part nor lines.`);
    }

    for (const line of new TextDecoder().decode(section.body).split("\n")) {
      const text = line.replace(/\r$/, "");
      if (text.length === 0) {
        continue;
      }

      yield { line: text, parts };
      parts = [];
    }
  }
}

// Counted back from the end rather than matched by a pattern, which would try again at each slash of a
// run that ends in something else.
function withoutTrailingSlashes(url: string): string {
  let end = url.length;
  while (end > 0 &&
         url[end - 1] === "/") {
    end--;
  }

  return url.slice(0, end);
}

function mediaType(response: Response): string {
  return (response.headers.get("Content-Type") ?? "").split(";")[0]!.trim().toLowerCase();
}

function answered(text: string, server: ServerSaid): Answer {
  return { text, ...server };
}

function tryParse(text: string) {
  try {
    return parseJson(text);
  } catch {
    return undefined;
  }
}

function urlCeiling(response: Response, length: number): number | undefined {
  if (response.status === 405) {
    return 0;
  }

  if (response.headers.has(WireFormat.UrlLimitHeader)) {
    return undefined;
  }

  if (response.status === 400 ||
      response.status === 404 ||
      response.status === 414 ||
      response.status === 431) {
    return length - 1;
  }

  return undefined;
}

function failure(status: number, text: string, server: ServerSaid): Error {
  const refusal = refusalIn(tryParse(text));
  if (refusal === undefined) {
    let message = text;
    if (message.length === 0) {
      message = `The server answered ${status}.`;
    }

    return new ScryRequestError(status, "Unknown", message, false, server.stamp, undefined, server.wireVersion);
  }

  return refused(status, refusal, server);
}

/** A body's lines as they arrive, each without its line break; one still open when it ends is the last. */
export async function* lines(response: Response, signal?: AbortSignal): AsyncIterable<string> {
  if (response.body === null) {
    return;
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let pending = "";
  try {
    while (true) {
      if (signal?.aborted === true) {
        return;
      }

      const { done, value } = await reader.read();
      if (done) {
        break;
      }

      pending += decoder.decode(value, { stream: true });
      let start = 0;
      for (let index = 0; index < pending.length; index++) {
        const code = pending.charCodeAt(index);
        if (code !== 0x0a &&
            code !== 0x0d) {
          continue;
        }

        // A CR LF pair is one break, even when the LF has not arrived yet.
        if (code === 0x0d &&
            index === pending.length - 1) {
          break;
        }

        yield pending.slice(start, index);
        if (code === 0x0d &&
            pending.charCodeAt(index + 1) === 0x0a) {
          index++;
        }

        start = index + 1;
      }

      pending = pending.slice(start);
    }

    pending += decoder.decode();
    if (pending.length > 0) {
      yield pending.replace(/\r$/, "");
    }
  } finally {
    reader.releaseLock();
  }
}

/**
 * Server-sent events from a stream's lines, as the EventSource specification reads them: a field per
 * line, an event at each blank line, and data lines joined by line breaks. An event whose data is
 * empty is still an event where it carried a `data:` line, which is why every Scry event carries one.
 * One still open when the lines end was cut short, and is not one.
 */
export async function* events(source: AsyncIterable<string>): AsyncIterable<LiveEvent> {
  let type = "";
  let id: string | undefined;
  let data: string | undefined;
  for await (const line of source) {
    if (line.length === 0) {
      if (data !== undefined) {
        const event: LiveEvent = { event: type || "message", data };
        yield id === undefined ? event : { ...event, id };
      }

      type = "";
      id = undefined;
      data = undefined;
      continue;
    }

    if (line.startsWith(":")) {
      continue;
    }

    const colon = line.indexOf(":");
    let field = line;
    let value = "";
    if (colon >= 0) {
      field = line.slice(0, colon);
      value = line.slice(colon + 1);
      if (value.startsWith(" ")) {
        value = value.slice(1);
      }
    }

    switch (field) {
      case "event":
        type = value;
        break;
      case "id":
        id = value;
        break;
      case "data":
        data = data === undefined ? value : `${data}\n${value}`;
        break;
      default:
        break;
    }
  }
}
