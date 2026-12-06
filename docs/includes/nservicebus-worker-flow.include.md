In the sample, a client sends `RepriceOrder` to one server, the server sends it on to the worker, and the worker's reply and its change event come back like this:

```mermaid
sequenceDiagram
    participant Client
    participant A as Server A
    participant Bus as NServiceBus
    participant Worker
    participant B as Server B

    Client->>A: sends RepriceOrder
    A->>Bus: RepriceOrder, routed to the worker
    Bus->>Worker: RepriceOrder
    Note over Worker: the handler saves,<br/>and the interceptor reports the save
    Worker->>Bus: the reply and a ScryChanged event,<br/>sent together once the handler's work is kept
    Bus->>A: the reply
    Note over A: finishes the command, and reports Order,<br/>its target, as changed
    A->>Bus: a ScryChanged event for Order
    A-->>Client: the command's outcome
    Bus->>A: the worker's ScryChanged
    Bus->>B: the worker's ScryChanged, and server A's
    Note over A,B: each server runs its live queries over Order again
```

The reply goes only to the server that sent the command. When it lands, that server reports `Order` as changed, since `Order` is the command's target, before it sends the outcome. Its own live queries over `Order` run again, and because it uses the NServiceBus backplane, it publishes that change as a `ScryChanged` event of its own. So every server hears of the change even from a worker that publishes nothing. The worker's event goes to every server, and it can arrive before or after the reply.
