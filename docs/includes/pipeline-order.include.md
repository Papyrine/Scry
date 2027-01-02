The diagram shows every order the server accepts. A join is any of the four join operators, and a set operation is `Union`, `Concat`, `Intersect` or `Except`.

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

What the diagram leaves out:

- `IgnoreQueryFilters` can be written anywhere in the chain. The client moves it to the front.
- A query has at most one `GroupBy`, `Select`, `Distinct` and `SelectMany`, and one join or one set operation, not both.
- After `OfType` the query reads the derived type, and after `SelectMany` the element.
- A `Where` after a `GroupBy` filters the groups, and reads only the key and aggregates.
- A `RightJoin` cannot follow a `Where`, `OfType`, `Skip` or `Take` ([Joins](querying.md#joins)).
- An `OrderBy` after a `Distinct` names one of the projected members ([Deduplicating](querying.md#deduplicating)).

Which terminals can end each state:

| State | Terminals |
| --- | --- |
| Rows, unordered | Any, except `LastAsync` and `ToPageAsync`, which need an ordering. |
| Rows, ordered | Any. |
| Projected rows | A list terminal, `FirstAsync`, `SingleAsync`, `CountAsync`, `LongCountAsync` or `AnyAsync`. `LastAsync` and `ToPageAsync` too, if ordered before the `Select`. |
| Projected groups | A list terminal, `FirstAsync` or `SingleAsync`. Without a `Distinct`, `CountAsync`, `LongCountAsync` and `AnyAsync` too. |
| Deduplicated rows | A list terminal, `FirstAsync` or `SingleAsync`. Over up to eight plain members, `CountAsync`, `LongCountAsync` and `AnyAsync` too. |
| Joined rows | A list terminal, `CountAsync`, `LongCountAsync`, `AnyAsync`, `FirstAsync` or `SingleAsync`. |
| Combined rows | A list terminal, `CountAsync`, `LongCountAsync` or `AnyAsync`. |

Only the first two states accept a terminal with a predicate. The `OrDefault` forms go wherever the plain ones do. A list terminal is one marked list or stream in the [terminal table](querying.md#terminals). `ElementAtAsync` needs what `Skip` needs, and `MinByAsync` and `MaxByAsync` what `OrderBy` needs.
