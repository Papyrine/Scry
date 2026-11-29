The legal operator orderings form a small state machine. Any transition not drawn is illegal:

```mermaid
stateDiagram-v2
    direction TB
    [*] --> Source
    Source --> Restricting: Where / OrderBy / ThenBy / Skip / Take
    Restricting --> Restricting: (any order, any number)
    Source --> Restricting: OfType
    Restricting --> Restricting: OfType
    Source --> Restricting: SelectMany
    Restricting --> Restricting: SelectMany
    Source --> Grouped: GroupBy
    Restricting --> Grouped: GroupBy
    Grouped --> Grouped: Where (HAVING)
    Restricting --> Restricting: Reverse
    Source --> Projected: Select
    Restricting --> Projected: Select
    Grouped --> Projected: Select (mandatory)
    Source --> Deduplicated: Distinct
    Restricting --> Deduplicated: Distinct
    Projected --> Deduplicated: Distinct
    Deduplicated --> Projected: Select
    Deduplicated --> Deduplicated: OrderBy / Skip / Take
    Source --> [*]: terminal
    Restricting --> [*]: terminal
    Projected --> Combined: Union / Concat / Intersect / Except
    Combined --> [*]: terminal
    Projected --> [*]: terminal
    Deduplicated --> [*]: terminal
```

No ordering, `Skip` or `Take` can follow `GroupBy`, a `GroupBy` needs a `Select` before any
terminal, and a query can have only one `GroupBy` and one `Select`. A `Where` after `GroupBy` is the
one exception: it filters the groups rather than the rows, and reads only the key and aggregates.
`ThenBy` and `Reverse` without a preceding `OrderBy` are rejected, and nothing can follow a terminal.

A set operation combines the projected rows with a second source, so, as with a join, only a terminal
can follow it. The combined rows come from two sources, so there is no single root left to read.

`OfType` narrows to a derived type. The query stays in the restricting state, but now reads that
type, so the members the derived type declares can be named, and the base's members still can.

`SelectMany` flattens a collection into its elements. The query stays in the restricting state, but
against a different row: everything after it is written against the element. A query can have only
one `SelectMany`, and an ordering written before it does not carry across.

`Distinct` deduplicates the projected rows, so the only operators that can follow it are the `Select`
whose rows it deduplicates (if not already written), a terminal (but not `All`, an aggregate or a
page), and, over a flat projection of up to eight members, an `OrderBy` naming one of them, with `Skip`
and `Take` over the resulting order. A filter after it would describe the rows that went into it, and
paging without an ordering would slice an order the deduplication never defined.
