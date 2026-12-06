# Performance

This page measures the time and memory allocations four pieces of work take: the server preparing a request, the server writing a response, the client reading one, and the [disclosure audit](#the-disclosure-audit), both recording an answer and answering questions of the record the SQL Server store keeps.

For writing and reading, the server and the client each have two ways of doing the same work. The server can shape a result into dictionaries, serialize them into a `JsonElement`, and then serialize the envelope around it a second time. Or it can write the rows directly from the projected values into the response buffer, for a single query or for every entry of a batch. The client can decode a response body to a string and read the payload through a `JsonElement`, or it can read the UTF-8 bytes exactly as they arrived. Each pair produces identical bytes and identical results. The only difference is what each spends to get there.

The HTTP endpoint and the typed client use the second way in each pair. The benchmarks measure both arms so the difference stays visible and a regression cannot go unnoticed.


## Running them

```
dotnet run -c Release --project Benchmarks -- --filter '*'
```

Release is mandatory, because BenchmarkDotNet refuses a Debug build. The project is deliberately in no solution, because a solution build sets `SolutionDir` for every project it builds, and the Release packing of the `src` projects would then look for their package icon under `Benchmarks/` and fail.

The server benchmarks are [`Benchmarks/ResponseBenchmarks.cs`](../Benchmarks/ResponseBenchmarks.cs), [`Benchmarks/PageBenchmarks.cs`](../Benchmarks/PageBenchmarks.cs), [`Benchmarks/BatchBenchmarks.cs`](../Benchmarks/BatchBenchmarks.cs), [`Benchmarks/TerminalBenchmarks.cs`](../Benchmarks/TerminalBenchmarks.cs), [`Benchmarks/PreparationBenchmarks.cs`](../Benchmarks/PreparationBenchmarks.cs) and [`Benchmarks/DisclosureBenchmarks.cs`](../Benchmarks/DisclosureBenchmarks.cs), and the client benchmarks are [`Benchmarks/ClientReadBenchmarks.cs`](../Benchmarks/ClientReadBenchmarks.cs) and [`Benchmarks/TranslationBenchmarks.cs`](../Benchmarks/TranslationBenchmarks.cs). The second measures how long the client takes to translate a captured query into the wire request, and this page records no figures for it. Rows come from an in-memory `[QueryablePoco]` source, so the benchmarks measure shaping and serialization alone, with no database and no I/O. `PreparationBenchmarks` composes over entity sets on a context that cannot reach a database instead, for the reason [its section](#preparing-a-request) gives, and still touches no database. Three exceptions do touch a disk or a database: the journaled arm of the disclosure benchmark, which exists to measure the cost of a flush to disk, and [`Benchmarks/DisclosureReadBenchmarks.cs`](../Benchmarks/DisclosureReadBenchmarks.cs) and [`Benchmarks/DisclosureScaleBenchmarks.cs`](../Benchmarks/DisclosureScaleBenchmarks.cs), which run their questions against a database.


## Writing a response

Each row has nine scalar members, which makes it wide enough for shaping and serialization to dominate the cost.

| Result | Rows | Dictionaries + `JsonElement` + serialize | Written from projected rows |
| --- | --- | --- | --- |
| List | 1000 | 2391 KB / 3097 µs | **905 KB / 1354 µs** |
| List | 100 | 256 KB / 602 µs | **143 KB** / 896 µs |
| List | 1 | 22 KB / 473 µs | 61 KB / 870 µs |
| Page | 1000 | 2433 KB / 3247 µs | **948 KB / 1779 µs** |
| Page | 100 | 269 KB / 967 µs | **157 KB** / 1199 µs |
| Page | 1 | 32 KB / 826 µs | 71 KB / 1134 µs |

A page costs almost the same as a list (948 KB against 905 KB at a thousand rows), because the same rows go through the same writer, with the `items`/`hasMore`/`cursor` envelope written around them. The rest of the difference comes from the ordering a page requires, which the list in this benchmark does not use.

The general path is what `ScryProcessor.Execute` returns, and it serves every transport other than the HTTP endpoint. The endpoint itself falls back to it for any result the writer cannot reproduce byte-for-byte. `FastWriterGoldenTests` checks that the two produce exactly the same bytes.

A third arm of the same benchmark measures what that fallback costs. Currently the only result that takes it is the response to a drifted client: a request whose schema stamp differs from the server's, so the response carries the enum alias table. At a thousand rows it allocates **2588 KB**, against the writer's 905 KB. That is the general path's own cost plus the fixed cost of HTTP, and nothing more. The envelope is serialized into the same response buffer that a written result fills, rather than into a separate array that is then sent in a single write.


### Outgrowing the buffer

When a response grows past [`ResponseSpillThreshold`](server.md#response-size) (64 KB by default), its buffer is drained to the response as it is written, instead of growing to hold the whole result. A wide row here is a little over 200 bytes, so the thousand-row figures above measure the drained path and the hundred-row figures do not. The tables happen to straddle the threshold.

Total allocations are the same either way. The same bytes are produced and written; the difference is how many of them are in memory at once. When a large list is held whole, it is in memory twice, as the projected rows and as the serialized bytes, and the buffer grows to the size of the result. When it is drained, the buffer stays at the threshold and the rows are pulled one at a time.

So this is a difference in peak memory, which the allocation column cannot show. It also has a cost. Past the threshold, a response has no `Content-Length`, since a length can only describe a body that is complete when the headers are sent. And a failure part-way through can no longer be reported with a `500`. [Wire format](wire-format.md#response) describes what a reader sees instead.

Every query the endpoint sends to the database is asynchronous: the rows of a list or a page, a folded terminal, a denied-row probe, a cached policy's refresh, and an attachment's bytes. So writing a response never blocks a request thread on the database, and a caller that disconnects cancels the round trip it was waiting on. The benchmark does not show this either, because it reads an in-memory source, where there is nothing to await.


## Writing a batch

A batch is the same work repeated, so this benchmark varies the number of entries and keeps each entry at a hundred rows.

| Entries | Rows each | Dictionaries + `JsonElement` + serialize | Written from projected rows |
| --- | --- | --- | --- |
| 1 | 100 | 256 KB / 640 µs | **144 KB** / 935 µs |
| 5 | 100 | 1280 KB / 3426 µs | **567 KB** / 3475 µs |
| 20 | 100 | 5117 KB / 12663 µs | **2146 KB** / 12623 µs |

Measured as the growth from 1 entry to 20, each entry costs 256 KB on the general path and 105 KB through the writer (**−59%**). The times are about even at a hundred rows per entry because, as the single-response table shows, that is roughly where the two arms cross.

The difference is that the general path builds a dictionary per row and a `JsonElement` per entry, and then serializes every one of those elements a second time when it writes the envelope. The batch endpoint writes each entry's rows into the envelope as it goes, so the payload's bytes are produced only once.

A batch also pays the cost of HTTP once, however many entries it contains, so the fixed cost that dominates a single small response is shared across the batch.


## Folding to a value

A terminal (a count, an aggregate, a `First`) costs the same whatever the source contains, because there is no row count for its cost to scale with. So its cost cannot be seen in a single request, where the measurement is almost all the fixed cost each arm pays. This benchmark sends terminals as batch entries, which divides that fixed cost out. The source is kept narrow so that the pipeline work, which costs both arms the same, does not hide the rest.

| Per entry | Dictionary + `JsonElement` + serialize | Written from the projected values |
| --- | --- | --- |
| Scalar | 9.6 KB | 10.0 KB |
| Single row | 24.3 KB | 26.2 KB |
| *List of one row, for comparison* | *19.8 KB* | *25.4 KB* |

Read the third row before the second. A list of one row goes through the same writer and shows the same gap. So the second row does not show a cost of terminals. It shows the fixed cost the writer pays for any result, which it spreads over the rows in that result. With one row there is nothing to spread it over, whatever shape the result has. The same effect explains the single-row entries in the tables above. `TerminalBenchmarks` has no arm for the third row, so a run of it reports only the first two.

So going through the writer saves a terminal nothing here. What it gains is that the writer is one path for every result kind: a terminal is written by the same code that the golden tests already check against the general path byte for byte, instead of being the one shape with code of its own.


## Preparing a request

This section measures what the server spends on a request before it queries the database: validating the request, resolving its source, applying its policies, rebinding it onto EF, and planning its projection. `PreparationBenchmarks` prepares each request through `ScryProcessor.Stream` and drops the rows without reading them, so nothing executes and nothing goes over HTTP. The sources are entity sets on a context that cannot reach a database, so the query is composed through EF's own provider, which compiles nothing until a query is enumerated. The other benchmarks read through the in-memory provider, which compiles the whole tree on every enumeration and would hide this cost.

| Shape | Allocated |
| --- | --- |
| A predicate and a projection | 5.82 KB |
| Temporal reads, one through a nullable | 5.48 KB |
| A membership list | 4.95 KB |
| An inner join | 4.69 KB |
| A row policy | 5.88 KB |
| A deduplicated projection, ordered | 4.92 KB |
| The baseline carried into EF's translation | 13.05 KB |
| *The request's JSON alone, for comparison* | *4.17 KB* |

A whole preparation takes a few microseconds and a few kilobytes. A server-side source generator could not improve on that: nothing here is compiled per request, and the projection comes from the client, so there is no shape to generate ahead of time. Nothing uses reflection per request either. Resolving a source's set, composing an operator, reading a temporal part or an optional's `Value`, applying a policy and keying the row writer each use a delegate or a lookup that is built once.

The last row takes the same request on through EF's pre-execution work (funcletizing, hashing, the compiled-query lookup, the command text), so the server's share can be compared with the provider's. The table gives allocations only. As the note below says, the timings of these arms vary by a third between runs, and a difference of two microseconds between two arms is within that variation.


## The disclosure audit

This section measures what the [disclosure audit](disclosure-audit.md) adds to an answer. All three arms of `DisclosureBenchmarks` use the HTTP endpoint to return the same wide list, so they include the same fixed transport cost and can be compared directly, which the pairs above cannot.

| Rows | Audit off | Recorded, the sink discarding it | Recorded through a journal |
| --- | --- | --- | --- |
| 1 | 57 KB / 815 µs | 64 KB / 898 µs | 71 KB / 1221 µs |
| 100 | 139 KB / 825 µs | 210 KB / 1021 µs | 272 KB / 1583 µs |
| 1000 | 902 KB / 1451 µs | 1373 KB / 1823 µs | 1960 KB / 4318 µs |

**Audit off is the baseline**: a host that never turned the audit on, which pays only a null check where a capture would be made ([What it costs](disclosure-audit.md#what-it-costs)). The first column is a few kilobytes lower than the first table on the page because the hosts in this benchmark write no logs, while that benchmark leaves the console logger on.

**Recording is paid per row.** The middle arm turns the audit on with a sink that discards whatever it receives, so it measures the capture alone: each row's bytes are hashed and copied into the batch, its key is read from a hidden slot that the answer does not include and written into the record, and the batch is built. Measured as the growth from 1 row to 1000:

| Per row | Audit off | Recorded | Through a journal |
| --- | --- | --- | --- |
| Allocated | 0.85 KB | 1.31 KB | 1.89 KB |
| Time | 0.64 µs | 0.93 µs | 3.10 µs |

So for a row a little over 200 bytes long, the capture adds about half a kilobyte and three tenths of a microsecond, plus about 7 KB per answer, whatever the answer contains. This row has no binary member, so it is serialized once either way: the bytes that are hashed are the bytes that are sent. A row with a binary member is written a second time for the record, with the binary value replaced by its digest. So is a row with a value the host [left out of the record](disclosure-audit.md#leaving-a-member-out), with a marker in place of the value. Neither case is measured here.

**The disk sets the cost of a durable accept.** The journal adds a write and a flush before the answer is sent. For a small answer, the flush is most of the third column: a third to two thirds of a millisecond on this machine, depending on the run. The rest grows with the amount written. This is the one figure on this page that reflects the machine more than the code, and it is the least stable. The SQL outbox pays for a committed insert at the same point. Nothing here measures that, because it is a round trip to a database and the benchmark has no database.

The table does not show the database's share of recording either. A key slot is a column added to the query, and a navigation guarded by a policy adds one correlated subquery for its key. The benchmark reads an in-memory source, where reading a key is a property read.

### Asking the record

`DisclosureReadBenchmarks` measures what it costs to ask the SQL Server store the questions the record exists to answer. It runs against a database, as `DisclosureScaleBenchmarks` [below](#at-a-million-answers) does: LocalDB, on the same machine as the other benchmarks, over three records built by hand. `Repeated` is one answer of a thousand rows, given five hundred times. `Drifting` is five hundred answers of a thousand rows, each differing by one row from the one before, which is what a live query leaves behind. `Small` is ten thousand answers of one row each. A question answered a page at a time is read to the end, at two hundred lines a page. For the two large records, who received a row is five hundred lines, or three pages. For the small record, what a caller received is a thousand lines, or five pages, which is most of why the small record is the slow one for the questions about a caller.

These are timings of a database on a developer's machine, and they vary. The same build, measured twice a few minutes apart, gave figures that differed by a third, and in one case by two thirds. Read them for their size and for how they grow, not to the millisecond.

The record is kept in [segments](disclosure-audit.md#sql-server), and every question reads through a view over all of them. The table shows the same three records, with their answers divided evenly, in the order they were given, across one segment, six and twenty-four:

| Question | Record | 1 segment | 6 | 24 |
| --- | --- | --- | --- | --- |
| Who received a row | Repeated | 11 ms | 17 ms | 34 ms |
| | Drifting | 9.9 ms | 13 ms | 32 ms |
| | Small | 2.9 ms | 5.6 ms | 13 ms |
| What a caller received | Repeated | 0.46 ms | 0.52 ms | 0.73 ms |
| | Drifting | 0.46 ms | 0.53 ms | 0.73 ms |
| | Small | 12.3 ms | 18.5 ms | 21.2 ms |
| Whether a caller was sent a member | Repeated | 1.9 ms | 2.9 ms | 12.7 ms |
| | Drifting | 1.8 ms | 4.3 ms | 22.8 ms |
| | Small | 21.9 ms | 37.2 ms | 93.0 ms |
| An answer put back together | Repeated | 5.4 ms | 5.5 ms | 5.5 ms |
| | Drifting | 7.6 ms | 6.8 ms | 5.8 ms |
| | Small | 0.17 ms | 0.17 ms | 0.22 ms |

**Putting an answer back together costs the same however many segments there are.** The store first finds which segment holds the answer, by searching all of them, and then reads everything else from that one segment. The other three questions read every segment, so they grow with the number of segments, though more slowly than the number itself. Who received a row costs about three times as much over twenty-four segments as over one. What a caller received costs hardly more at all, since it is one index seek in each segment. Whether a caller was sent a member grows the most, because the store then looks into each of the caller's answers, and the database searches every segment for each one even though the statement tells it the answer's own segment.

That last point is how the database reads a view over segments. It skips a segment only when the segment's number is written into the statement. If the statement says that a row's segment is the same as some other row's, or passes the number as a parameter, the database searches every segment and finds nothing in most of them. So an answer is put back together by a statement written for its one segment, and a question that covers every segment pays for every segment.

**A question about a span of time reads only the segments that overlap the span.** A segment's span is recorded when the store rolls on from it to a new segment, and the statement for a question with a span names only the segments the span can reach. For the last twentieth of the time the record covers:

| Question | Record | 1 segment | 6 | 24 |
| --- | --- | --- | --- | --- |
| Who received a row, lately | Repeated | 1.4 ms | 1.4 ms | 6.3 ms |
| | Drifting | 0.85 ms | 0.89 ms | 7.0 ms |
| | Small | 0.68 ms | 3.5 ms | 6.9 ms |
| What a caller received, lately | Repeated | 0.25 ms | 0.09 ms | 0.14 ms |
| | Drifting | 0.43 ms | 0.10 ms | 0.13 ms |
| | Small | 1.2 ms | 0.92 ms | 0.93 ms |

What a caller received in a span is quicker with segments than without, because the one or two segments the span reaches are a fraction of the record. Past a few segments, who received a row in a span is not quicker, although [the row's receipts](#a-rows-receipts-in-time-order) are read only from the segments the span reaches. A listing read a page at a time gains in the same way from its second page on, because each page begins where the last one ended, which makes it a span of time.

**Each segment keeps its own copy of what answers share.** Leaving out the receipts, which do not depend on how the record is divided, the repeated record is 2.6 MB in one segment, 13 MB in six and 52 MB in twenty-four, because each segment stores the thousand rows once and their content once. The drifting record is 20 MB, 24 MB and 58 MB, and the small one 15 MB, 20 MB and 36 MB. So segments are for retiring old parts of the record, and they have a cost: a few long segments cost less to read and to store than many short ones.

**Runs store what answers share only once.** A list of units is stored as [runs that other lists can share](disclosure-audit-internals.md#the-sql-server-store). The drifting record has thirty-two thousand unit rows, against the five hundred thousand units in its answers. That is the first answer's thousand, then for each later answer the run or two that its changed row disturbs (some sixty units), with a line for each of the twenty-five runs its list is made of. A repeated answer is one list however it is stored, and an answer of one row is a run of one unit, so runs save space only where answers are similar without being identical. Reading through runs takes two more joins, from where a unit's batch, its list and its run start. That costs less than the timings above vary between benchmark runs.


### At a million answers

`DisclosureScaleBenchmarks` asks the same questions of a record the size a busy host produces: a million answers from a thousand callers, each of one to ten rows out of a hundred thousand, a second apart, so about eleven and a half days of answers. Every row is in about fifty answers, and the row the benchmark asks about is in ten thousand. Each caller has a thousand answers. A listing is read for its first page only, two hundred lines, as a screen would read it, and the row's receipts are also read to the end, as an export would read them. Each question runs while the database does nothing else. The questions about a caller and an answer were also run while a second record in the same database accepted answers from four writers and moved them on from its outbox as they arrived, a few thousand answers in the time each case ran. Those cells show idle / writing.

| Question | 1 segment | 6 | 24 |
| --- | --- | --- | --- |
| Who received a row | 4.5 ms | 5.5 ms | 13 ms |
| Every receipt of that row | 0.26 s | 0.29 s | 0.64 s |
| Who received a row, lately | 4.9 ms | 5.2 ms | 7.8 ms |
| What a caller received | 1.2 ms / 1.7 ms | 2.0 ms / 2.6 ms | 2.0 ms / 2.3 ms |
| What a caller received, lately | 0.40 ms / 0.62 ms | 0.44 ms / 0.66 ms | 0.58 ms / 0.85 ms |
| Whether a caller was sent a member | 3.0 ms / 3.5 ms | 5.7 ms / 6.5 ms | 13 ms / 16 ms |
| An answer put back together | 0.23 ms / 0.43 ms | 0.26 ms / 0.52 ms | 0.26 ms / 0.45 ms |

**A record a hundred times the size makes the questions about a caller or an answer no slower.** What a caller received, whether it was sent a member, and an answer put back together cost here what they cost on the records a hundredth the size above, at every segment count. Each is an index seek to the caller's or the answer's own entries, and the rest of the record is never read.

**Nor does it slow the questions about a row, read a page at a time.** For a row in ten thousand answers, one page takes a few milliseconds and all fifty pages a quarter of a second, for the reason the next section gives. Over twenty-four segments the two row questions without a span cost two to three times what they cost over one, since without a span a page of receipts reads every segment begun before the point the page starts from, which for the first page is all of them. The member question grows the most with the number of segments, as it does at the smaller size.

**Writing another record at the same time makes every question slower.** The database also had four writers and a mover to serve. The idle / writing pairs show the cost: the questions that take several milliseconds slowed by about a sixth to a quarter, those of a millisecond or two by a sixth to two fifths, and those under a millisecond by about half or more, up to double. None changed in kind.

The record's answers repeat every hundred thousand, so in one segment each list is stored once for every ten answers. With more segments it is stored once per segment, since segments share nothing, and that accounts for most of how the record grows with the number of segments. Accepting the answers that fill the record and moving them on took 13 to 19 minutes. LocalDB limits a database to ten gigabytes, so the next size up needs a full SQL Server.


### A row's receipts in time order

Who received a row is read from `DisclosureReceipt`, which indexes each row a unit was read from by the time its answer was given, newest first, and then what was sent in a page of receipts is read from the one or two segments the page reaches ([how](disclosure-audit-internals.md#the-sql-server-store)). So a page costs a page's worth of work however many answers included the row. Only a first page with no span reads the receipts of every segment.

**Receipts are the one part of the record that grows with every row sent.** A receipt is about 105 to 112 bytes. Runs store a row once however many answers included it; receipts store it once per answer, which is the price of being able to list in order who received it. Where answers repeat a few large lists, receipts are most of the record:

| Record | Size | Of which receipts |
| --- | --- | --- |
| Repeated, 1 segment | 54 MB | 52 MB |
| Drifting, 1 segment | 72 MB | 52 MB |
| Small, 1 segment | 12 MB | 1.1 MB |
| A million answers, 1 segment | 1.8 GB | 0.6 GB |
| A million answers, 24 segments | 4.7 GB | 0.6 GB |

The small record here was filled separately from the one the segment sizes above were measured on, which is why the two differ by a few megabytes.


## Reading a response

| | Rows | Body as a string, payload via `JsonElement` | Body as the UTF-8 it arrived as |
| --- | --- | --- | --- |
| Response | 1000 | 1011 KB / 955 µs | **499 KB / 646 µs** |
| Response | 100 | 99 KB / 86 µs | **51 KB / 64 µs** |
| Response | 1 | 2.3 KB / 1.5 µs | **1.6 KB / 1.0 µs** |
| One streamed row | — | 1064 B / 1102 ns | **488 B / 403 ns** |

The client reads the bytes as they arrived. The string-and-`JsonElement` arm is measured alongside it because that is what most transports use by default, and because the gap between the two is what `QueryResponse` gains by keeping its payload as bytes until something reads it.

At a thousand rows the UTF-8 arm causes no gen-2 collections at all, against 143.6 per 1000 operations for the other arm, because nothing on that path is large enough or lives long enough to reach the large object heap. That matters most in WebAssembly, and on any client whose process runs long enough for allocations to add up.


## Reading the numbers

**Allocations are the reliable figure.** They repeat between runs to within a few bytes. Times vary with whatever else the machine is doing. Two runs of the same build here differed by a third or more in wall-clock time (one arm by 43%), while the allocation columns were identical to the byte. Treat the timings as approximate, and the ratios as more meaningful than the absolute values.

**Only the fast arm pays for HTTP.** It goes through the real endpoint over a loopback round trip, while the general-path arm calls the processor directly. So each fast-arm figure includes a fixed cost that the figure beside it does not, which is why at **one row it looks worse**: 2.8× the allocations for a list. Nothing is wrong there; the fixed cost dominates. Read the growth from 1 row to 1000 instead, which is what each path adds per row:

| Per row | Dictionaries + `JsonElement` + serialize | Written from projected rows | |
| --- | --- | --- | --- |
| List | 2.37 KB / 2.63 µs | 0.85 KB / 0.48 µs | −64% / −82% |
| Page | 2.40 KB / 2.42 µs | 0.88 KB / 0.65 µs | −63% / −73% |

The crossover is around a hundred rows.

**These are one machine's numbers,** taken on Windows 11 with .NET 10.0.12 (x64, RyuJIT AVX2) under BenchmarkDotNet 0.15.2, on a developer machine rather than dedicated hardware. The project has targeted .NET 11 since they were taken, and they have not been measured on it. They show the shape of the difference and make a regression obvious; they are not a specification. Re-run them rather than relying on them.


## Where the difference comes from

- **The writer walks the projection's shape.** The projection produces an `object[]` of the requested leaves. The writer walks a tree of member names, which are camel-cased and JSON-escaped once when the tree is built rather than per row, and writes the values straight out of that array.
- **A shape's writer is built once per process.** The tree is cached by shape, not by the plan that requested it, so a projection sent a second time reuses the writer built for the first. Building it costs a node and an escaped name per member. Over a thousand rows that is negligible; over one row it would be the largest cost of the request. Shapes come from the client, so the cache stops growing at a limit, and a shape that arrives after that builds its own writer for that request only.
- **The payload's bytes are produced once.** The writer writes the complete envelope, from version to stamp, as it goes. The general path serializes rows into a document and then serializes that document into the response, so the same bytes are produced twice, with a parse in between. A batch pays that per entry, and its envelope then makes a second pass over all of them at once.
- **UTF-8 end to end.** Requests and responses are both serialized to UTF-8 and read as UTF-8 on both sides. Decoding a body to a string transcodes all of it, only for the JSON reader to transcode it straight back.
- **A response is read once, into the array it is kept in.** The client waits only for the headers, then reads the body straight off the connection into an array sized from the length the server declared. A binary part is read into its own array the same way. If HttpClient buffered the body itself, it would copy it into a stream of its own and then out again. The declared length only sizes the array, and the read never trusts it: a body that ends short of it is reported as a wire failure.
- **Pooled buffers.** A response is written into an array-pool buffer, which returns each intermediate array to the pool as it grows. A buffer that doubles from 256 bytes discards every intermediate array on the way up instead, and the last few are large enough to land on the large object heap.
- **A large response is drained rather than grown.** Past the threshold, the buffer is written out and reset instead of doubling again, so a result of any size needs at most the threshold's worth of buffer. Below the threshold nothing changes: the response is written once, whole, with its length declared.

See [Wire format](wire-format.md) for what is actually written, and [Server](server.md) for where in the pipeline it happens.
