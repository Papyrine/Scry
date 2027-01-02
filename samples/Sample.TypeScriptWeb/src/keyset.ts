// Keyset paging: each page answers with an opaque cursor, which Next hands back so the server seeks
// past the last row rather than counting an offset, and with another that Previous hands back.

import { fill, messageOf, scry, status } from "./client.ts";

const pageSize = 2;

// begin-snippet: typescriptWebKeyset
let after: string | undefined;
let before: string | undefined;

async function load(from: string | undefined): Promise<void> {
  const page = await scry.employee
    .orderBy(_ => _.name)
    .select(_ => ({ name: _.name, status: _.status, department: _.department.name }))
    .page(pageSize, from);

  after = page.cursor;
  before = page.previous;
  fill("employees", page.items.map(_ => [_.name, _.status, _.department ?? ""]));
  next.disabled = !page.hasMore;
  previous.disabled = before === undefined;
}
// end-snippet

const previous = document.querySelector<HTMLButtonElement>("#previous")!;
const next = document.querySelector<HTMLButtonElement>("#next")!;

async function show(from: string | undefined): Promise<void> {
  try {
    await load(from);
  } catch (error) {
    status(messageOf(error));
  }
}

previous.addEventListener("click", () => void show(before));
next.addEventListener("click", () => void show(after));
document.getElementById("start-over")!.addEventListener("click", () => void show(undefined));
void show(undefined);
