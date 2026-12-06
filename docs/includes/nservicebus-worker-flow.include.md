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
    A-->>Client: the command's outcome
    Bus->>A: ScryChanged
    Bus->>B: ScryChanged
    Note over A,B: each server runs its live queries over Order again
```

The reply goes only to the server that sent the command. The event goes to every server, and it can arrive before or after the reply.
