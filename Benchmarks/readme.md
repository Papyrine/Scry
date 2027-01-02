# Benchmarks

These benchmarks measure what the plan-driven response writer gains over the dictionary-and-`JsonElement` path that a non-HTTP transport still takes. The writer writes rows straight from the projected values, for one query, a page, or every entry of a batch. Others measure the server preparing a request, the client reading a response and translating a query, and the disclosure audit. Their figures, and how to read them, are on [Performance](../docs/performance.md).

```bash
dotnet run -c Release --project Benchmarks -- --filter '*'
dotnet run -c Release --project Benchmarks -- --list flat
```

Release is mandatory, because BenchmarkDotNet refuses a Debug build. The project is deliberately in no solution: a solution build sets `SolutionDir` for every project it builds, and the Release packing of the `src` projects would then look for their package icon under `Benchmarks/` and fail.


## Method

The response benchmarks read a `[QueryablePoco]` supplied in memory, so no database is involved. Each gets real rows to shape and serialize, both arms pay the same provider overhead, and the difference between them is exactly the shaping and serialization under test.

`ResponseBenchmarks` returns a list of 1, 100 or 1000 rows. `Legacy` is `ScryProcessor.Execute` plus `ScryJson.Serialize`: a dictionary per row, a `JsonElement` payload, then a second serialization of the envelope. `Endpoint` is the HTTP endpoint, which writes rows straight from the projected values. The two produce byte-identical output, which `FastWriterGoldenTests` in `IntegrationTests` checks.

`Drifted` is a third arm of that same pair: the endpoint answering a client whose schema stamp does not match. The row writer answers that client too, with the enum alias table written into the envelope after the stamp, so the arm measures what the table adds. `Grade` carries a `[PreviousNames]` value for this arm, because the table is sent only where there is a renamed value as well as a mismatched stamp. The setup checks that the response came back with that table, in place of trusting the arm to measure what it names.

`PageBenchmarks` is the same pair for a page of 1, 100 or 1000 rows, written by the same row writer with the page's envelope around the rows. It raises `MaxPageSize` to 2000, so the largest page is not capped at the default of 1000, and supplies one row more than the page holds, so every page has a next one and carries a cursor. The `page envelope` case in `FastWriterGoldenTests` checks that the two arms write the same bytes.

`BatchBenchmarks` is the same pair for a batch. There the general path pays that cost per entry, then serializes every one of those elements again as part of the envelope. The benchmark fixes the rows at a hundred and varies the number of entries instead, since what a batch adds is the per-entry work, repeated.

`TerminalBenchmarks` is the same pair for results that are not rows: one projected row, and a count. A terminal costs the same however many rows the source has, so the benchmark sends the terminals as batch entries to divide out the fixed cost each arm pays. It keeps the source narrow, so that the pipeline work both arms share does not bury the difference.


## Reading the output

Only the endpoint arm pays for HTTP framing and a loopback round trip, so its absolute totals include a constant that the other arm's do not. Compare the **marginal** cost instead: the growth from 1 row to 1000. That subtracts each arm's own fixed cost and leaves what each adds per row, in both time and allocation.

Expect the endpoint arm to *lose* at one row, where the measurement is almost entirely that transport constant, and to win by a wide margin at a thousand. If a run shows otherwise, investigate it before trusting any other number in the table.

The allocation column deserves as much attention as the time column: at a thousand rows the difference is on the order of a megabyte per response, which is GC pressure rather than a one-off cost.


## Preparing a request

`PreparationBenchmarks` measures what the server spends on a request before it queries the database: validating the request, resolving its source, applying its policies, rebinding it onto EF, and planning its projection. Each arm prepares a request through `ScryProcessor.Stream` and discards the rows without reading them, so nothing is executed and nothing crosses HTTP.

The sources are entity sets on the same unreachable context, rather than the in-memory rows the other benchmarks read. The endpoint composes over EF's provider, and EF compiles nothing until a query is enumerated. An in-memory provider compiles the whole tree on every enumeration, which would bury the cost being measured. An arm that enumerated by mistake would fail on the connection string rather than quietly measure a round trip.

`Filtered` is the plain path and the baseline. Each of the other arms adds one shape whose preparation has a cost of its own: temporal reads, a membership list, a join, a row policy, or a deduplicated projection. The setup reads back each arm's SQL and refuses to run unless it contains the operator the arm names. `Translated` continues the baseline into EF's own pre-execution work (funcletizing, hashing, the compiled-query lookup, the command text), so the server's share can be compared with the provider's. `Deserialize` measures deserializing the request's JSON, and nothing else.

These arms include no transport and no execution, so their absolute figures are the cost of preparation itself. Allocations are the number to compare between runs. The one thing the endpoint does that `Stream` does not is the sensitivity walk. The client runs the same walk, and it costs one pass over the request.


## The client

`ClientReadBenchmarks` measures the client reading a response of 1, 100 or 1000 rows, the counterpart of the writing measured above. `Text` decodes the body to a string and reads the payload through a `JsonElement`. `Utf8` reads the bytes as they arrived, straight into the row type, which is what the client does. `StreamedRowBenchmarks`, in the same file, is the same pair for one row of a stream, a cost a stream pays once per row: `Element` and `Utf8`. Neither involves a server or HTTP: each reads a body made once in its setup.

`TranslationBenchmarks` measures `ToScryRequest`, the client turning a captured query into the wire request, which it does once per send. `Captured` reads only plain captured variables, and is the baseline. `Calls`, `Arithmetic` and `Constructed` each read one other shape of closure state: method calls, arithmetic, and values the query constructs, such as an array tested for membership. `Mixed` combines them. The queries are built once in the setup, so the arms measure the translation rather than the building of the expression tree, and nothing is sent.


## Client usage

`ClientUsageBenchmarks` measures what recording [client usage](../docs/client-usage.md) adds to a query. `Off` and `On` are the HTTP endpoint answering one row, without and with a store in memory. `Alone` records the same request with nothing around it. What recording costs is read from `Alone`, since the endpoint's own time moves by more than that between one run and the next. The setup refuses to run unless the two endpoints return the same bytes and the request was recorded.


## Trusted queries

`TrustedQueryBenchmarks` measures what a list of [trusted queries](../docs/trusted-queries.md) adds to a query, and what refusing one costs. Like the preparation benchmarks, it has no transport and no database, since a lookup is small beside either.

`Off` and `Listed` are one query, on a server with no list and on one whose list it is on, so the difference between them is the lookup. `LargestOff` and `LargestRefused` are one request as large as the limits allow: the same query, with a filter of some four thousand nodes that is not on the list. With no list it is validated and rebound. With one it is refused, and that is the most a caller can have the list do. Every arm is run once in the setup, where the last fails unless it is refused for being on no list.


## The disclosure audit

`DisclosureBenchmarks` measures what the [disclosure audit](../docs/disclosure-audit.md) adds to an answer. All three arms are the HTTP endpoint returning the same wide list, so they share the transport constant and can be compared with each other directly, which the pair at the top cannot.

`Off` is a host that never turned the audit on, and is the baseline. `Recorded` turns the audit on with a sink that discards everything it receives, so the arm measures the capture alone: hashing each row and copying it into the batch, reading and writing its key, and building the batch. `Journaled` puts the journal in front of that sink, which adds a write and a flush to disk before the answer is sent.

The setup refuses to run unless all three return the same bytes. The hosts write no logs. A host's console output for a request comes to a few kilobytes, while recording adds under 8 KB to a one-row answer, so logging left on would be a large part of the smallest difference here.

`Off` sends the same request to the same endpoint as `ResponseBenchmarks.Endpoint`, so the two agree to within the cost of those log lines, a few kilobytes per request. Neither can show by itself that a host with the audit off pays nothing for it, since both run the current code. That needs a comparison of `ResponseBenchmarks.Endpoint` on the commit before a change and on the commit after. Repeat it after any change that touches the response path.

The journaled arm's time is set by the disk. It is the one figure here that reflects the machine more than the code, and it is the least steady: its fixed part halved between two runs.

`DisclosureReadBenchmarks` runs the questions the record exists to answer against the SQL Server store, over three records that it fills first. Like `DisclosureScaleBenchmarks` below, it needs a database: LocalDB's default instance, in databases named `ScryDisclosureBench_*`, which it creates once and reuses on later runs. The size of each record, table by table, is written to `scry_bench_disclosure_*.txt` in the temporary directory.

`DisclosureScaleBenchmarks` runs the same questions against a million answers, kept in one segment, in six and in twenty-four, both idle and while another record is being written in the same database. Filling the three takes about forty minutes and 8 GB, once, in databases named `ScryDisclosureScale_*`. Set `SCRY_BENCH_ANSWERS` to fill a smaller record for a trial run. The size of each record is written to `scry_bench_scale_*.txt`.
