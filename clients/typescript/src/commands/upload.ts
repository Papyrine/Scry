// The files a command carries. What is said of each travels in the command, and its bytes follow the
// command in the same request, framed as multipart/mixed: the JSON first, so that the server decides
// everything it can refuse the command for before it reads a file. Each part is framed as the C#
// client's UploadContent frames it, and a file is refused here as CommandFileRules refuses it there and
// on the server, in the same words.

import type { CommandInfo, MemberInfo, ShapeInfo } from "../runtime/schema.ts";
import type { CommandFile, Upload } from "../runtime/types.ts";
import { ScryBinary, ScryCommandProtocol, type CommandError } from "../wire.ts";

/** A file as it is sent: what the payload calls it, and its bytes. */
export interface UploadPart {
  /** The payload member the file is, by the name it travels under. */
  readonly key: string;
  readonly content: Blob;
}

type FileShape = Extract<ShapeInfo, { readonly kind: "file" }>;

const maxNameLength = 255;
const maxContentTypeLength = 255;

// RFC 9110's token, less the star, which in what a command takes means every subtype.
const token = /^[A-Za-z0-9!#$%&'+\-.^_`|~]+$/;

// A slash of either kind, a control character, a line or paragraph separator, and the characters that
// turn the direction of what follows them, which make a name read as one it is not. Half a surrogate
// pair (Cs, which matches no whole one) is not a character, and is written differently by everything
// that meets it.
const notInAName = /[/\\\p{Cc}\p{Cs}\u2028\u2029\u202a-\u202e\u2066-\u2069]/u;

const blank = /^\p{White_Space}*$/u;

/** What a payload says of a file, refusing a value that is not one. */
export function describe(value: unknown, where: string): CommandFile {
  const content = contentOf(value);
  const name = (value as { readonly name?: unknown } | null)?.name;
  if (content === undefined ||
      typeof name !== "string") {
    throw new Error(`${where} is a File, or an object of a 'name' and a Blob as its 'content'.`);
  }

  return { name, contentType: bare(content.type), length: content.size };
}

/** The files a payload carries, in the order their bytes follow it: ordinal by the server's name for each. */
export function partsOf(command: CommandInfo, payload: Record<string, unknown>): readonly UploadPart[] {
  return filesIn(command, payload).map(_ => ({ key: _.key, content: contentOf(_.value)! }));
}

/**
 * What the server would refuse the files for before reading any, in its own words, or undefined where
 * it would take them. Asked before anything is sent, since a file that is too large is refused by the
 * server only after the connection has carried much of it.
 */
export function refusedFiles(command: CommandInfo, payload: Record<string, unknown>): readonly CommandError[] | undefined {
  const errors: CommandError[] = [];
  for (const { key, member, shape, value } of filesIn(command, payload)) {
    const message = refusal(member.name, shape, describe(value, `'${key}' in the payload of '${command.name}'`));
    if (message !== undefined) {
      errors.push({ message, member: member.name });
    }
  }

  if (errors.length === 0) {
    return undefined;
  }

  return errors;
}

/**
 * The body a command travels in with its files, and the content type naming its boundary. A `Blob` of
 * the parts, so a file picked from a disk is read from there as it is sent.
 */
export function framed(json: string, files: readonly UploadPart[]): { readonly contentType: string; readonly body: Blob } {
  // Random and long, so nothing in a file can be mistaken for it, by accident or by design.
  const random = [...crypto.getRandomValues(new Uint8Array(16))].map(_ => _.toString(16).padStart(2, "0")).join("");
  const boundary = `${ScryBinary.BoundaryPrefix}${random}`;
  const pieces: (string | Blob)[] = [`--${boundary}\r\nContent-Type: application/json\r\n\r\n${json}`];
  for (const file of files) {
    pieces.push(
      `\r\n--${boundary}\r\nContent-Type: ${ScryBinary.PartContentType}\r\n${ScryCommandProtocol.FileHeader}: ${file.key}\r\n\r\n`,
      file.content);
  }

  pieces.push(`\r\n--${boundary}--\r\n`);
  return { contentType: `${ScryBinary.ContentType}; boundary=${boundary}`, body: new Blob(pieces) };
}

interface Found {
  readonly key: string;
  readonly member: MemberInfo;
  readonly shape: FileShape;
  readonly value: unknown;
}

function filesIn(command: CommandInfo, payload: Record<string, unknown>): readonly Found[] {
  const found: Found[] = [];
  for (const [key, member] of Object.entries(command.payload)) {
    const value = payload[key];
    if (member.shape.kind === "file" &&
        value !== undefined &&
        value !== null) {
      found.push({ key, member, shape: member.shape, value });
    }
  }

  return found.sort((left, right) => {
    if (left.member.name < right.member.name) {
      return -1;
    }

    return 1;
  });
}

// A File is its own content, and anything else names it beside the name. By what each can do and not by
// its class, since a page may hold one made in another frame.
function contentOf(value: unknown): Blob | undefined {
  if (isBlob(value)) {
    return value;
  }

  const content = (value as Partial<Exclude<Upload, File>> | null | undefined)?.content;
  if (isBlob(content)) {
    return content;
  }

  return undefined;
}

function isBlob(value: unknown): value is Blob {
  const blob = value as Partial<Blob> | null | undefined;
  return typeof blob?.size === "number" &&
         typeof blob.type === "string" &&
         typeof blob.stream === "function";
}

// A type often says more than itself, as in 'text/plain;charset=utf-8', or is empty where the browser
// knew none, and the server takes a type alone.
function bare(type: string): string {
  const alone = type.split(";", 1)[0]!.trim();
  if (alone.length === 0) {
    return ScryBinary.PartContentType;
  }

  return alone;
}

function refusal(member: string, shape: FileShape, file: CommandFile): string | undefined {
  if (!isName(file.name)) {
    return `The name of the file '${member}' is not one that can be taken. A name is at most ${maxNameLength} characters, and holds no slash and no control character.`;
  }

  if (!isContentType(file.contentType)) {
    return `The content type of the file '${member}' is not one. It is sent as 'type/subtype'.`;
  }

  const taken = shape.contentTypes;
  if (taken !== undefined &&
      !taken.some(_ => covers(_, file.contentType))) {
    return `The file '${member}' has to be ${taken.join(" or ")}.`;
  }

  if (file.length !== undefined &&
      file.length > shape.maxBytes) {
    return `The file '${member}' may be at most ${shape.maxBytes} bytes.`;
  }

  return undefined;
}

// One segment of a path, holding nothing that would make it read as something it is not.
function isName(name: string): boolean {
  return name.length <= maxNameLength &&
         !blank.test(name) &&
         name !== "." &&
         name !== ".." &&
         !notInAName.test(name);
}

function isContentType(type: string): boolean {
  const halves = type.split("/");
  return type.length <= maxContentTypeLength &&
         halves.length === 2 &&
         halves.every(_ => token.test(_));
}

function covers(taken: string, type: string): boolean {
  const lower = type.toLowerCase();
  if (taken.endsWith("/*")) {
    return lower.startsWith(taken.slice(0, -1).toLowerCase());
  }

  return lower === taken.toLowerCase();
}
