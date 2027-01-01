// How a request travels: in a URL where it can, which is what lets the caller's own cache store the
// answer, and as a body where it cannot. The URL form is the request's UTF-8 bytes deflated, with no
// zlib header, and written as unpadded base64url in one `q` parameter (QueryUrl.Encode on the .NET side).
// Two deflaters may write one request as different bytes. That costs nothing: a cache belongs to one
// client, which has one.

import { QueryUrl } from "../wire.ts";

const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

/** Bytes as base64url, unpadded. */
export function base64Url(bytes: Uint8Array): string {
  let out = "";
  for (let index = 0; index < bytes.length; index += 3) {
    const first = bytes[index]!;
    const second = bytes[index + 1];
    const third = bytes[index + 2];
    out += alphabet.charAt(first >> 2);
    out += alphabet.charAt(((first & 0x03) << 4) | ((second ?? 0) >> 4));
    if (second === undefined) {
      break;
    }

    out += alphabet.charAt(((second & 0x0f) << 2) | ((third ?? 0) >> 6));
    if (third === undefined) {
      break;
    }

    out += alphabet.charAt(third & 0x3f);
  }

  return out;
}

/**
 * A serialized request, or a serialized batch, as the value of the URL form's parameter. Rejects where
 * the platform cannot deflate without a zlib header, which a browser from before 2023 cannot.
 */
export async function encodeQuery(json: string): Promise<string> {
  return encoded(new TextEncoder().encode(json), new CompressionStream("deflate-raw"));
}

/**
 * The serialized request, or batch, an encoded one was made from: what a handler that sees only an
 * address needs to say what was asked. Rejects where the value was not written by either side's encoder.
 */
export async function decodeQuery(query: string): Promise<string> {
  const deflated = Uint8Array.from(atob(query.replaceAll("-", "+").replaceAll("_", "/")), character => character.charCodeAt(0));
  const inflated = new Blob([deflated]).stream().pipeThrough(new DecompressionStream("deflate-raw"));
  return await new Response(inflated).text();
}

async function encoded(bytes: Uint8Array<ArrayBuffer>, deflate: CompressionStream): Promise<string> {
  const deflated = new Response(new Blob([bytes]).stream().pipeThrough(deflate));
  return base64Url(new Uint8Array(await deflated.arrayBuffer()));
}

export type Form =
  | { readonly kind: "url"; readonly query: string }
  | { readonly kind: "body"; readonly body: string };

/**
 * The form a serialized request travels in: a URL when its encoding fits the server's limit (which every
 * response advertises, and introspection carries before any has been read), a body otherwise. A query
 * reading a member the model marks sensitive always travels as a body, and so does a batch holding one.
 * The server requires that only where such a member is compared with a constant, so this is the cautious
 * side of its rule; the bytes of the request are the same either way. So does one longer than a server
 * will inflate, and any on a platform that cannot deflate: a URL is what lets an answer be kept, and
 * nothing else is lost without one.
 */
export async function formFor(json: string, sensitive: boolean, urlLimit: number = QueryUrl.MaxLength): Promise<Form> {
  const body: Form = { kind: "body", body: json };
  if (sensitive ||
      urlLimit <= 0) {
    return body;
  }

  const bytes = new TextEncoder().encode(json);
  const deflate = deflater();
  if (deflate === undefined ||
      bytes.length > QueryUrl.MaxRequestLength) {
    return body;
  }

  const query = await encoded(bytes, deflate);
  if (query.length > urlLimit) {
    return body;
  }

  return { kind: "url", query };
}

// Absent, or there without this format: either throws, and there is no other way to ask.
function deflater(): CompressionStream | undefined {
  try {
    return new CompressionStream("deflate-raw");
  } catch {
    return undefined;
  }
}
