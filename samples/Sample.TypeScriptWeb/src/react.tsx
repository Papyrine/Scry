// The same client under React, its queries kept by TanStack Query: one asked once, one held live by two
// components over one connection, and a command sent as a mutation. Nothing here is a hook of Scry's:
// scryQuery() gives a query to TanStack's own.

import { StrictMode, useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider, useMutation, useQuery } from "@tanstack/react-query";
import { eq, resultOf } from "scry-client";
import { scryQuery } from "scry-client/tanstack";
import { commands, messageOf, scry } from "./client.ts";

const queryClient = new QueryClient();

// begin-snippet: typescriptReactQueries
const regions = () => scryQuery(scry, _ => _.order
  .groupBy(order => order.region)
  .select(group => ({ name: group.key, orders: group.count() }))
  .toList());

const ordersIn = (region: string) => scryQuery(scry, _ => _.order
  .where(order => eq(order.region, region))
  .orderBy(order => order.id)
  .select(order => ({ id: order.id, amount: order.amount, repriceable: order.canRepriceOrder }))
  .live());
// end-snippet

// begin-snippet: typescriptReactUse
function Orders({ region }: { region: string }) {
  const { data, error, isPending } = useQuery(ordersIn(region));
  if (isPending) {
    return <p>Loading…</p>;
  }

  if (error !== null) {
    return <p role="alert">The live query ended: {error.message}</p>;
  }

  return (
    <table id="orders">
      <thead><tr><th>Id</th><th>Amount</th><th></th></tr></thead>
      <tbody>
        {data.map(order => (
          <tr key={order.id} data-id={order.id}>
            <td>{order.id}</td>
            <td>{order.amount}</td>
            <td><Reprice id={order.id} disabled={!order.repriceable} /></td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

// The same query, so the same connection and the same answer, of which this component takes a part.
function Largest({ region }: { region: string }) {
  const { data } = useQuery({
    ...ordersIn(region),
    select: orders => Math.max(...orders.map(order => Number(order.amount)))
  });
  return <p>Largest order: <span id="largest">{data?.toFixed(2)}</span></p>;
}
// end-snippet

// begin-snippet: typescriptReactCommand
function Reprice({ id, disabled }: { id: number; disabled: boolean }) {
  const reprice = useMutation({
    mutationFn: async () => {
      const sent = await commands.send.repriceOrder({ id });
      return resultOf(await sent.completion);
    }
  });
  return (
    <>
      <button disabled={disabled || reprice.isPending} onClick={() => reprice.mutate()}>Reprice</button>
      {reprice.isSuccess && " Repriced."}
      {reprice.error !== null && ` ${messageOf(reprice.error)}`}
    </>
  );
}
// end-snippet

function App() {
  const [region, setRegion] = useState("North");
  const { data } = useQuery(regions());
  return (
    <>
      <p>
        <label>
          Region{" "}
          <select id="region" value={region} onChange={event => setRegion(event.target.value)}>
            {(data ?? [{ name: region, orders: 0 }]).map(_ => <option key={_.name} value={_.name}>{_.name}</option>)}
          </select>
        </label>
      </p>
      <Largest region={region} />
      <Orders region={region} />
    </>
  );
}

createRoot(document.getElementById("app")!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <App />
    </QueryClientProvider>
  </StrictMode>);
