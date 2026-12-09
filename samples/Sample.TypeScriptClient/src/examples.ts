// What the docs show beyond what main.ts runs, kept here so that the sample's type-check compiles every
// example they quote. Nothing calls these.

import { and, createBatch, createCommands, createScry, eq, gt, httpTransport, resultOf, startsWith } from "scry-client";
import { schema, type Commands, type Sources } from "./scry.generated.ts";

declare function token(): string;
declare function show(text: string): void;
declare const correlationId: string;

// begin-snippet: typescriptTransport
const scry = createScry<Sources>(schema, {
  transport: httpTransport({
    endpoint: "https://example.test/api/query",
    headers: () => ({ Authorization: `Bearer ${token()}` })
  })
});
// end-snippet

// A page on another origin than its API, signed in by a cookie, which a browser sends across origins only
// when the request asks it to.
export function crossOrigin(): void {
  // begin-snippet: typescriptCrossOrigin
  const scry = createScry<Sources>(schema, {
    transport: httpTransport({
      endpoint: "https://api.example.test/api/query",
      fetch: (input, init) => fetch(input, { ...init, credentials: "include" })
    })
  });
  // end-snippet
}

export async function where(): Promise<void> {
  // begin-snippet: typescriptWhere
  const rows = await scry.employee
      .where(_ => and(_.active, eq(_.status, "FullTime"), startsWith(_.manager.name, "A")))
      .orderBy(_ => _.name)
      .select(_ => (
          {
            name: _.name,
            manager: _.manager.name,
            department: {
              name: _.department.name
            }
          }))
      .toList();
  // { name: string; manager: string | null; department: { name: string | null } }[]
  // end-snippet
  show(JSON.stringify(rows));
}

// The query docs/comparisons.md shows five ways, written as Sample.WebClient's index page writes it in C#.
export async function comparison(): Promise<void> {
  // begin-snippet: typescriptClientQuery
  const employees = await scry.employee
      .where(_ => _.active)
      .orderBy(_ => _.name)
      .select(_ => (
          {
            name: _.name,
            status: _.status,
            manager: _.manager.name,
            department: _.department.name
          }))
      .toList();
  // end-snippet
  show(JSON.stringify(employees));
}

export async function stream(): Promise<void> {
  // begin-snippet: typescriptStream
  let stream = scry
      .order
      .orderBy(_ => _.id)
      .select(_ => ({id: _.id, amount: _.amount}))
      .stream();
  for await (const order of stream) {
    show(`${order.id}: ${order.amount}`);
  }
  // end-snippet
}

export async function batch(): Promise<void> {
  // begin-snippet: typescriptBatch
  const batch = createBatch(scry);
  const count = batch.add(_ => _.employee.count());
  const names =
      batch
          .add(_ => _.employee.orderBy(_ => _.name)
              .select(_ => ({ name: _.name }))
              .toList());
  await batch.send();

  show(`${await count} employees, the first ${(await names)[0]?.name}`);
  // end-snippet
}

export async function headers(): Promise<string | null> {
  let trace: string | null = null;
  // begin-snippet: typescriptHeaders
  const rows = await scry.order
    .withHeader("X-Correlation", correlationId)
    .onResponseHeaders(_ => trace = _.get("X-Trace"))
    .where(_ => gt(_.amount, 100))
    .select(_ => ({ id: _.id, amount: _.amount }))
    .toList();
  // end-snippet
  show(`${rows.length} orders`);
  return trace;
}

export async function cancel(): Promise<void> {
  // begin-snippet: typescriptCancel
  const signal = AbortSignal.timeout(5_000);
  const active =
      await scry
          .employee
          .count(_ => _.active, { signal });
  const first =
      await scry
          .employee
          .orderBy(_ => _.name)
          .select(_ => ({ name: _.name }))
          .page(20, { signal });
  // end-snippet
  show(`${active} active, the first page starting at ${first.items[0]?.name}`);
}

export function liveCount(): () => void {
  // begin-snippet: typescriptLiveCount
  const stop = scry.employee
    .liveCount(_ => _.active)
    .subscribe(
      active => show(`${active} active`),
      error => show(`The live query ended: ${(error as Error).message}`));
  // end-snippet
  return stop;
}

export async function hire(): Promise<void> {
  // begin-snippet: typescriptCommandResult
  const commands = createCommands<Commands>(scry);
  await commands.ready;
  if (!commands.can("createEmployee")) {
    return;
  }

  const hired =
      await commands
          .send
          .createEmployee({name: "Ann", departmentId: 1, status: "FullTime"});
  const {id} = resultOf(await hired.completion);
  const deletable =
      await scry.employee
          .where(_ => eq(_.id, id))
          .select(_ => ({name: _.name, deletable: _.canDeleteEmployee}))
          .single();
  // end-snippet
  show(JSON.stringify(deletable));
}

export async function followMailbox(): Promise<void> {
  // begin-snippet: typescriptMailbox
  const commands = createCommands<Commands>(scry, {
    labels: {
      setEmployeeStatus: _ => `Set 'Employee ${_.id}' status to ${_.status}`
    }
  });
  commands.onPendingChanged(() => {
    for (const command of commands.pending) {
      if (command.sentElsewhere) {
        show(`${command.label}: ${command.status}`);
      }
    }
  });
  await commands.followMailbox();
  // end-snippet
}
