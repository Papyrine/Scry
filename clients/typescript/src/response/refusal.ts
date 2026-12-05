// A ScryError body, read wherever one arrives: a refused response, a stream's error marker, a live
// query's error event, a batch's failed entry.

import { ScryErrorCode, type CommandError } from "../wire.ts";
import type { Refusal } from "../errors.ts";
import { RawNumber, type Json } from "./json.ts";

// The wire's own list, so a code the server gains is one this client reads.
const codes: readonly string[] = ScryErrorCode;

export function isObject(json: Json | undefined): json is { [key: string]: Json } {
  return typeof json === "object" &&
         json !== null &&
         !Array.isArray(json) &&
         !(json instanceof RawNumber);
}

/** The refusal a body carries, or nothing where it is not one: a proxy's own page, say. */
export function refusalIn(json: Json | undefined): Refusal | undefined {
  if (!isObject(json) ||
      typeof json["error"] !== "string") {
    return undefined;
  }

  const code = json["code"];
  const known = typeof code === "string" && codes.includes(code);
  return {
    error: json["error"],
    ...(known ? { code: code as ScryErrorCode } : {}),
    ...(json["requiresBody"] === true ? { requiresBody: true } : {}),
    ...optionalErrors(commandErrorsIn(json["errors"]))
  };
}

/**
 * A command's errors as the server sent them, each naming the payload member it is about by the
 * server's name, where it names one. Undefined where there are none; an entry that is not one is skipped.
 */
export function commandErrorsIn(json: Json | undefined): readonly CommandError[] | undefined {
  if (!Array.isArray(json)) {
    return undefined;
  }

  const errors: CommandError[] = [];
  for (const item of json) {
    if (!isObject(item) ||
        typeof item["message"] !== "string") {
      continue;
    }

    const member = item["member"];
    const index = numberOf(item["index"]);
    errors.push({
      message: item["message"],
      ...(typeof member === "string" ? { member } : {}),
      ...(index === undefined ? {} : { index })
    });
  }

  if (errors.length === 0) {
    return undefined;
  }

  return errors;
}

function optionalErrors(errors: readonly CommandError[] | undefined): { errors?: readonly CommandError[] } {
  if (errors === undefined) {
    return {};
  }

  return { errors };
}

// A body parsed here holds a number as its text; one parsed by JSON.parse, as a number.
function numberOf(json: Json | number | undefined): number | undefined {
  if (typeof json === "number") {
    return json;
  }

  if (json instanceof RawNumber) {
    return Number(json.text);
  }

  return undefined;
}
