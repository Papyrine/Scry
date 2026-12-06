The operator orderings form a state machine. The diagram draws every state a query can be in and the operators that move it from one to the next, with a condition in parentheses where one limits an edge. A join is `Join`, `LeftJoin`, `RightJoin` or `GroupJoin`, and a set operation is `Union`, `Concat`, `Intersect` or `Except`. The operators of a C# query are in an order the server accepts where they follow a path through the diagram and keep to the rules under it, which say what a diagram cannot: how often an operator may appear, and which terminals can end each state. A C# query in any other order is refused with a `400`.

```mermaid
stateDiagram-v2
    direction TB
    state "Rows, unordered" as Unordered
    state "Rows, ordered" as Ordered
    state "Groups" as Grouped
    state "Projected groups" as GroupRows
    state "Projected rows" as Projected
    state "Deduplicated rows" as Deduplicated
    state "Joined rows" as Joined
    state "Combined rows" as Combined
    [*] --> Unordered : IgnoreQueryFilters (optional)
    Unordered --> Unordered : Where, OfType,<br/>SelectMany
    Unordered --> Ordered : OrderBy
    Ordered --> Ordered : Where, OfType, OrderBy,<br/>ThenBy, Skip, Take, Reverse
    Ordered --> Unordered : SelectMany
    Unordered --> Grouped : GroupBy
    Ordered --> Grouped : GroupBy
    Grouped --> Grouped : Where (over<br/>the groups)
    Grouped --> GroupRows : Select
    GroupRows --> GroupRows : Distinct
    Unordered --> Projected : Select
    Ordered --> Projected : Select
    Projected --> Projected : Skip, Take, Reverse<br/>(if ordered before<br/>the Select)
    Unordered --> Deduplicated : Distinct
    Ordered --> Deduplicated : Distinct
    Projected --> Deduplicated : Distinct
    Deduplicated --> Deduplicated : Select (if none yet),<br/>OrderBy, Skip, Take
    Unordered --> Joined : a join
    Ordered --> Joined : a join
    Projected --> Combined : a set operation
```

The rules the diagram leaves out:

- `IgnoreQueryFilters` is the first operator or is absent, and is refused unless the host [allows it](query-filters.md). C# can write it anywhere in the chain: the client moves it to the front.
- A query has at most one `GroupBy`, one `Select`, one `Distinct` and one `SelectMany`, and one join or one set operation, not both. Nothing can follow a terminal.
- `ThenBy` follows an `OrderBy` or another `ThenBy` directly, the only place C# can write it.
- `OfType` narrows to a derived type, and `SelectMany` flattens a collection into its elements. Each changes the row: everything after `OfType` reads the derived type, so the members it declares can be named as well as the base's, and everything after `SelectMany` reads the element. `OfType` leaves the query in its state. An ordering written before a `SelectMany` does not carry across it, which is why the diagram draws `SelectMany` back to the unordered state.
- A `GroupBy` must be followed by its `Select`, and no ordering, `Skip` or `Take` can follow it. A `Where` between them filters the groups rather than the rows, and reads only the key and aggregates. A `Distinct` written between them is accepted too, and deduplicates the projected groups as one after the `Select` does.
- A `RightJoin` cannot follow a `Where`, `OfType`, `Skip` or `Take`, and its outer source cannot carry a row policy (see [Joins](querying.md#joins)).
- A set operation needs the `Select` before it, and a second source that projects the same members. The combined rows come from two sources, so there is no single root left to read, and only a terminal can follow, as after a join.
- `Distinct` deduplicates the projected rows wherever it is written, so the only operator after it that reads the row is the `Select` whose rows it deduplicates: a `Where` there would describe the rows that went into it. An `OrderBy` after it names one of the projected members, and needs a `Select` of up to eight plain members, with no nested object or collection. `Skip` and `Take` after it need that `OrderBy`, since without one they would slice an order the deduplication never defined.

Which terminals can end each state:

| State | Terminals |
| --- | --- |
| Rows, unordered | Any, except `LastAsync` and `ToPageAsync`, which need an ordering. |
| Rows, ordered | Any. |
| Projected rows | A list terminal, `FirstAsync`, `SingleAsync`, `CountAsync`, `LongCountAsync` or `AnyAsync`, and `LastAsync` and `ToPageAsync` where the ordering came before the `Select`. None with a predicate. |
| Projected groups | A list terminal, `FirstAsync` or `SingleAsync`, none with a predicate. `CountAsync`, `LongCountAsync` and `AnyAsync` too, unless a `Distinct` was written. |
| Deduplicated rows | A list terminal, `FirstAsync` or `SingleAsync`. `CountAsync`, `LongCountAsync` and `AnyAsync` too, over a `Select` of up to eight plain members. Never `AllAsync`, an aggregate or `ToPageAsync`. |
| Joined rows | A list terminal, `CountAsync`, `LongCountAsync`, `AnyAsync`, `FirstAsync` or `SingleAsync`, none with a predicate. |
| Combined rows | A list terminal, `CountAsync`, `LongCountAsync` or `AnyAsync`, none with a predicate. |

A list terminal is one whose result kind is list or stream in the [terminal table](querying.md#terminals). The `OrDefault` forms go wherever the plain ones do. `ElementAtAsync` is sent as a `Skip` and `FirstAsync`, and `MinByAsync` and `MaxByAsync` as an `OrderBy` and `FirstAsync`, so each needs a state where those can be written.
