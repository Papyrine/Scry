import { test } from "node:test";
import assert from "node:assert/strict";
import { generate } from "../src/codegen/generate.ts";
import type { ScryIntrospection, ScryMemberInfo } from "../src/wire.ts";

// What a model's own comments come to in the generated module, where the server describes them.

const options = { runtime: "scry-client", from: "a test" };

const commented: ScryIntrospection = {
  version: 2,
  maxPageSize: 100,
  sources: [{ name: "Product", kind: "Entity", model: "ProductQueryModel", obsolete: "Use Item." }],
  types: [{
    model: "ProductQueryModel",
    summary: "Something for sale.\nIt has:\n- Price: what it costs.\n- Status: where it has got to.",
    obsolete: "Use Item.",
    members: [
      member("Price", "decimal", { summary: "What it costs.\nTax is not in it." }),
      member("Status", "Status", { summary: "Where it has got to.", obsolete: "Use State." }),
      member("Size", "int"),
      member("CanReprice", "bool", { isCapability: true, command: "Reprice" }),
      member("CanAudit", "bool", { isCapability: true, command: "Audit" }),
      member("CanRetire", "bool", { isCapability: true, command: "Retire" })
    ]
  }],
  enums: [{
    name: "Status",
    values: ["Listed", "Held", "Withdrawn"],
    constants: ["0", "1", "2"],
    underlying: "int",
    summary: "The state a product is in.",
    summaries: ["For sale.", "", "No longer for sale.\nNot deleted."]
  }],
  commands: [
    {
      name: "Reprice",
      target: "Product",
      keys: ["Id"],
      summary: "Changes what it costs.",
      properties: [member("Id", "int", { summary: "The product's key." })],
      result: { name: "Repriced", summary: "What it cost before.", properties: [member("Before", "decimal", { summary: "The price it had." })] }
    },
    { name: "Retire", target: "Product", keys: ["Id"], properties: [member("Id", "int")] }
  ],
  capabilities: [{ name: "Audit", target: "Product", summary: "Seeing who changed it." }],
  queryEndpoint: "/api/query",
  queryUrlLimit: 4096,
  sqlPreview: false,
  schemaStamp: "stamp"
};

test("a comment is written on everything that has one, above what the generator says", () => {
  const generated = generate(commented, options);

  assert.ok(generated.includes([
    "/**",
    " * The state a product is in.",
    " *",
    " * - Listed: For sale.",
    " * - Withdrawn: No longer for sale. Not deleted.",
    " */",
    "export const Status = ["
  ].join("\n")), generated);
  assert.ok(generated.includes([
    "/**",
    " * Something for sale.",
    " *",
    " * It has:",
    " *",
    " * - Price: what it costs.",
    " * - Status: where it has got to.",
    " *",
    " * Product, as a query reads it.",
    " * @deprecated Use Item.",
    " */",
    "export interface ProductQuery {",
    "  /**",
    "   * What it costs.",
    "   *",
    "   * Tax is not in it.",
    "   */",
    "  readonly price: scry.Expr<scry.Decimal>;",
    "  /**",
    "   * Where it has got to.",
    "   * @deprecated Use State.",
    "   */",
    "  readonly status: scry.Expr<Status>;",
    "  readonly size: scry.Expr<number>;",
    "  /** Reprice: Changes what it costs. */",
    "  readonly canReprice: scry.Expr<boolean>;",
    "  /** Audit: Seeing who changed it. */",
    "  readonly canAudit: scry.Expr<boolean>;",
    "  readonly canRetire: scry.Expr<boolean>;",
    "}"
  ].join("\n")), generated);
  assert.ok(generated.includes([
    "/**",
    " * Changes what it costs.",
    " *",
    " * What the Reprice command is sent with.",
    " */",
    "export interface RepriceCommand {",
    "  /** The product's key. */",
    "  id: number;",
    "}",
    "",
    "/**",
    " * What it cost before.",
    " *",
    " * What the Reprice command completes with.",
    " */",
    "export interface Repriced {",
    "  /** The price it had. */",
    "  before: scry.Decimal;",
    "}",
    "",
    "/** What the Retire command is sent with. */"
  ].join("\n")), generated);
  assert.ok(generated.includes("  /** Changes what it costs. */\n  readonly reprice: scry.CommandTypes<RepriceCommand, Repriced>;"), generated);
  assert.ok(generated.includes("  /** Seeing who changed it. */\n  readonly audit: scry.CapabilityType;"), generated);
});

// The schema is what reaches a browser, so a model author's words are not in it.
test("a comment is in the types and never in what runs", () => {
  const schema = (description: ScryIntrospection) => {
    const generated = generate(description, options);
    return generated.slice(generated.indexOf("export const schema"));
  };

  assert.equal(schema(commented), schema(withText(() => undefined)));
  assert.doesNotMatch(schema(commented), /summar|costs/);
});

test("a description without comments generates what it did", () => {
  const generated = generate(withText(() => undefined), options);

  assert.ok(generated.includes("/**\n * Product, as a query reads it.\n * @deprecated Use Item.\n */\nexport interface ProductQuery {\n  readonly price"), generated);
  assert.ok(generated.includes("\nexport const Status = ["), generated);
  assert.doesNotMatch(generated, /\*\/\nexport const Status/);
  assert.ok(generated.includes("/** What the Reprice command completes with. */"), generated);
});

// A description can be read from any address, and what it says is written into a file that is compiled
// and run. With its comments taken out the module is the one there would be without them.
for (const text of [
  "*/ export const injected = 1; /*",
  "**/ export const injected = 1; /*",
  "*/\u2028export const injected = 1;",
  "one\r*/ export const injected = 1;",
  "\u202eevil\u202c \u2066isolated\u2069 \ufeff",
  "@deprecated @type {string} {@link injected}",
  "`${injected}` \\ \" ' \0 \u001b[31m",
  "  \n \n",
  "// not a comment",
  "/* nested"
]) {
  test(`a comment is only text: ${JSON.stringify(text)}`, () => {
    const generated = generate(withText(() => text), options);

    assert.equal(uncommented(generated), uncommented(generate(withText(() => undefined), options)));
    assert.doesNotMatch(generated, /[\u202a-\u202e\u2066-\u2069\ufeff\0\u001b]/);
  });
}

// An editor strikes through what '@deprecated' is on, and only the model's [Obsolete] may say so.
test("a comment begins no tag", () => {
  const generated = generate(withText(() => "@deprecated Gone. See @other, {@link this} or someone@example.com."), options);

  assert.ok(generated.includes("  /** \\@deprecated Gone. See \\@other, {\\@link this} or someone\\@example.com. */\n  readonly size"), generated);
  assert.equal(generated.match(/(^|\s)@\w+/g)?.every(_ => _.trim() === "@deprecated"), true);
  assert.equal(generated.match(/(^|\s)@deprecated/g)?.length, 5);
});

// The same description with every comment replaced.
function withText(text: () => string | undefined): ScryIntrospection {
  const said = <T extends object>(described: T): T => {
    const { summary: _, ...rest } = described as T & { summary?: string };
    const replaced = text();
    return (replaced === undefined ? rest : { ...rest, summary: replaced }) as T;
  };
  return {
    ...commented,
    types: commented.types.map(type => said({ ...type, members: type.members.map(said) })),
    enums: commented.enums.map(({ summaries: _, ...rest }) => {
      const replaced = text();
      return said(replaced === undefined ? rest : { ...rest, summaries: rest.values.map(() => replaced) });
    }),
    commands: commented.commands.map(({ result, ...command }) => said({
      ...command,
      properties: command.properties.map(said),
      ...(result === undefined ? {} : { result: said({ ...result, properties: result.properties.map(said) }) })
    })),
    capabilities: (commented.capabilities ?? []).map(said)
  };
}

function uncommented(source: string): string {
  return source
    .replaceAll(/\/\*[\s\S]*?\*\//g, "")
    .replaceAll(/^\s*\n/gm, "");
}

function member(name: string, typeDisplay: string, kind: Partial<ScryMemberInfo> = {}): ScryMemberInfo {
  return { name, typeDisplay, needsNullDefault: false, isNavigation: false, isCollection: false, ...kind };
}
