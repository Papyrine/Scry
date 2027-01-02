/// <summary>
/// Writes a list result straight from projected <c>object[]</c> rows to UTF-8 — no per-row
/// dictionaries, no <see cref="JsonElement"/> round trip, no reflection walk over the envelope — and
/// the batch envelope that carries several of them. Byte-for-byte identical to serializing the
/// equivalent <see cref="QueryResponse"/> or <see cref="QueryBatchResponse"/>, the enum aliases a
/// drifted client is answered with included: that identity is pinned by the integration golden tests,
/// and any case this writer cannot reproduce exactly stays on the general path instead.
/// </summary>
static class ResponseWriter
{
    static JsonEncodedText version = JsonEncodedText.Encode("version");
    static JsonEncodedText kind = JsonEncodedText.Encode("kind");
    static JsonEncodedText payload = JsonEncodedText.Encode("payload");
    static JsonEncodedText stamp = JsonEncodedText.Encode("stamp");
    static JsonEncodedText enumAliases = JsonEncodedText.Encode("enumAliases");
    static JsonEncodedText multiple = JsonEncodedText.Encode("multiple");
    static JsonTypeInfo<IReadOnlyList<EnumAlias>> aliasesInfo =
        (JsonTypeInfo<IReadOnlyList<EnumAlias>>) ScryJson.Options.GetTypeInfo(typeof(IReadOnlyList<EnumAlias>));
    static JsonEncodedText list = JsonEncodedText.Encode(nameof(ResultKind.List));
    static JsonEncodedText page = JsonEncodedText.Encode(nameof(ResultKind.Page));
    static JsonEncodedText scalar = JsonEncodedText.Encode(nameof(ResultKind.Scalar));
    static JsonEncodedText single = JsonEncodedText.Encode(nameof(ResultKind.Single));
    static JsonEncodedText items = JsonEncodedText.Encode("items");
    static JsonEncodedText hasMore = JsonEncodedText.Encode("hasMore");
    static JsonEncodedText cursor = JsonEncodedText.Encode("cursor");
    static JsonEncodedText previous = JsonEncodedText.Encode("previous");
    static JsonEncodedText results = JsonEncodedText.Encode("results");
    static JsonEncodedText response = JsonEncodedText.Encode("response");
    static JsonEncodedText error = JsonEncodedText.Encode("error");
    static JsonEncodedText status = JsonEncodedText.Encode("status");
    static JsonEncodedText code = JsonEncodedText.Encode("code");
    static JsonEncodedText badRequest = JsonEncodedText.Encode(nameof(HttpStatusCode.BadRequest));
    static JsonEncodedText forbidden = JsonEncodedText.Encode(nameof(HttpStatusCode.Forbidden));
    static JsonEncodedText internalServerError = JsonEncodedText.Encode(nameof(HttpStatusCode.InternalServerError));
    static JsonEncodedText validation = JsonEncodedText.Encode(nameof(ScryErrorCode.Validation));
    static JsonEncodedText stale = JsonEncodedText.Encode(nameof(ScryErrorCode.StaleClient));
    static JsonEncodedText denied = JsonEncodedText.Encode(nameof(ScryErrorCode.Forbidden));
    static JsonEncodedText executionFailed = JsonEncodedText.Encode(nameof(ScryErrorCode.ExecutionFailed));
    static JsonEncodedText invalidCursor = JsonEncodedText.Encode(nameof(ScryErrorCode.InvalidCursor));
    static JsonEncodedText unlistedQuery = JsonEncodedText.Encode(nameof(ScryErrorCode.UnlistedQuery));

    /// <summary>Writes the whole list envelope — version, kind, rows, stamp — returning the row count.</summary>
    /// <remarks>
    /// The rows are pulled asynchronously, so the read that fills the envelope never blocks a request
    /// thread on the database. <paramref name="spill"/> is what makes that worth doing: a list is the
    /// one result whose size the server does not bound, and given permission it is sent as it is
    /// written rather than held whole. Null — the batch's per-entry buffer — never sends anything early.
    /// <para>
    /// <paramref name="capture"/> is where the disclosure audit records each row as it is written,
    /// and null where that audit is off. What it has gathered is accepted before every drain: bytes
    /// that leave early leave on record.
    /// </para>
    /// </remarks>
    public static async ValueTask<int> WriteListAsync(
        IBufferWriter<byte> output,
        ResponseSpill? spill,
        QueryExecutor.RowSet set,
        string schemaStamp,
        IReadOnlyList<EnumAlias>? aliases,
        DisclosureCapture? capture,
        Cancel cancel)
    {
        await using var json = new Utf8JsonWriter(output);
        json.WriteStartObject();
        json.WriteNumber(version, WireFormat.Version);
        json.WriteString(kind, list);
        json.WritePropertyName(payload);
        json.WriteStartArray();

        var writer = set.Plan.Writer;
        var rows = 0;
        await foreach (var row in QueryExecutor.Enumerate(set, cancel))
        {
            WriteRow(json, set.Plan, writer, Row(row, set), set.Binary, capture);
            rows++;
            if (spill?.ShouldDrain(json.BytesPending) == true)
            {
                // Flushed first: until it is, the writer holds a span into the buffer that draining
                // hands straight back for overwriting.
                await json.FlushAsync(cancel);
                if (capture is not null)
                {
                    await capture.FlushAsync(cancel);
                }

                await spill.DrainAsync(cancel);
            }
        }

        json.WriteEndArray();
        json.WriteString(stamp, schemaStamp);
        WriteAliases(json, aliases);
        json.WriteEndObject();
        await json.FlushAsync(cancel);
        return rows;
    }

    /// <summary>
    /// Writes the whole page envelope — the same header a list carries, then the
    /// <see cref="ScryPage{T}"/> shape around the rows — returning the row count.
    /// </summary>
    /// <remarks>
    /// The member order and the omitted null cursors are <see cref="ScryPage{T}"/>'s own, as
    /// <c>ScryJson.Options</c> renders it: <c>items</c>, <c>hasMore</c>, then <c>cursor</c> and
    /// <c>previous</c>, each only when there is one (<c>DefaultIgnoreCondition</c> is
    /// <c>WhenWritingNull</c>). The rows themselves go through the same shape writer a list's do, so a
    /// page and a list of the same projection are written by the same code.
    /// </remarks>
    public static async ValueTask<int> WritePageAsync(
        IBufferWriter<byte> output,
        ResponseSpill? spill,
        QueryExecutor.PageSet set,
        string schemaStamp,
        IReadOnlyList<EnumAlias>? aliases,
        DisclosureCapture? capture,
        Cancel cancel)
    {
        await using var json = new Utf8JsonWriter(output);
        json.WriteStartObject();
        json.WriteNumber(version, WireFormat.Version);
        json.WriteString(kind, page);
        json.WritePropertyName(payload);
        json.WriteStartObject();
        json.WritePropertyName(items);
        json.WriteStartArray();

        var writer = set.Plan.Writer;
        foreach (var row in set.Rows)
        {
            WriteRow(json, set.Plan, writer, row, set.Binary, capture);
            if (spill?.ShouldDrain(json.BytesPending) == true)
            {
                await json.FlushAsync(cancel);
                if (capture is not null)
                {
                    await capture.FlushAsync(cancel);
                }

                await spill.DrainAsync(cancel);
            }
        }

        json.WriteEndArray();
        json.WriteBoolean(hasMore, set.HasMore);
        if (set.Cursor is { } resume)
        {
            json.WriteString(cursor, resume);
        }

        if (set.Previous is { } before)
        {
            json.WriteString(previous, before);
        }

        json.WriteEndObject();
        json.WriteString(stamp, schemaStamp);
        WriteAliases(json, aliases);
        json.WriteEndObject();
        await json.FlushAsync(cancel);
        return set.Rows.Count;
    }

    /// <summary>
    /// Writes a folding terminal's whole envelope: a scalar's value written by the same value writer a
    /// row's leaves go through, or the one row written by the same shape writer a list's rows do.
    /// Returns what the result counts — one row or none for a single, and nothing for a scalar, which
    /// folded the rows away.
    /// </summary>
    public static int? WriteTerminal(
        IBufferWriter<byte> output,
        QueryExecutor.Terminal terminal,
        string schemaStamp,
        IReadOnlyList<EnumAlias>? aliases,
        DisclosureCapture? capture)
    {
        using var json = new Utf8JsonWriter(output);
        json.WriteStartObject();
        json.WriteNumber(version, WireFormat.Version);

        int? rows;
        if (terminal.Kind == ResultKind.Scalar)
        {
            json.WriteString(kind, scalar);
            json.WritePropertyName(payload);
            if (capture is null)
            {
                PlanShapeWriter.WriteValue(json, terminal.Value);
            }
            else
            {
                capture.WriteScalar(json, terminal.Value);
            }

            rows = null;
        }
        else
        {
            json.WriteString(kind, single);
            json.WritePropertyName(payload);
            if (terminal.Row is { } row)
            {
                var plan = terminal.Plan!;
                WriteRow(json, plan, plan.Writer, row, terminal.Binary, capture);
                rows = 1;
            }
            else
            {
                // What the query matched none of: a null payload, exactly as serializing a null row
                // produces on the general path.
                json.WriteNullValue();
                rows = 0;
            }
        }

        json.WriteString(stamp, schemaStamp);
        WriteAliases(json, aliases);
        if (terminal.Multiple)
        {
            json.WriteBoolean(multiple, true);
        }

        json.WriteEndObject();
        json.Flush();
        return rows;
    }

    // The renamed enum values a drifted client is told of, after the stamp as QueryResponse orders
    // them, and nothing where there are none: the member is omitted when it is null.
    static void WriteAliases(Utf8JsonWriter json, IReadOnlyList<EnumAlias>? aliases)
    {
        if (aliases is null)
        {
            return;
        }

        json.WritePropertyName(enumAliases);
        JsonSerializer.Serialize(json, aliases, aliasesInfo);
    }

    // One row, through the disclosure audit's capture where there is one: it writes the row itself,
    // so what it recorded and what was sent are the same bytes rather than two writes that agree.
    static void WriteRow(
        Utf8JsonWriter json,
        ProjectionPlan plan,
        PlanShapeWriter writer,
        object?[] row,
        BinaryPartCollector? binary,
        DisclosureCapture? capture)
    {
        if (capture is null)
        {
            writer.WriteRow(json, row, binary);
            return;
        }

        capture.WriteRow(json, plan, row, binary);
    }

    public static object?[] Row(object row, QueryExecutor.RowSet set)
    {
        if (set.Deduplicated)
        {
            return ExpressionBuilder.ReadDistinctRow(row);
        }

        return (object?[])row;
    }

    /// <summary>Opens a batch envelope: its version, then the array its entries are written into.</summary>
    public static void BeginBatch(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteNumber(version, WireFormat.Version);
        json.WritePropertyName(results);
        json.WriteStartArray();
    }

    /// <summary>
    /// Closes a batch envelope with the stamp the whole batch was answered by. Each entry's response
    /// carries it too, as it would alone; this one covers a batch whose every entry failed.
    /// </summary>
    public static void EndBatch(Utf8JsonWriter json, string schemaStamp)
    {
        json.WriteEndArray();
        json.WriteString(stamp, schemaStamp);
        json.WriteEndObject();
    }

    /// <summary>
    /// An entry already written — by <see cref="WriteListAsync"/>, <see cref="WritePageAsync"/> or
    /// <see cref="WriteTerminal"/>. Each produces a complete response envelope, which is exactly what the
    /// entry's <c>response</c> is — so it is inserted as it stands rather than parsed back into a
    /// document to be written out again.
    /// </summary>
    public static void WriteEntry(Utf8JsonWriter json, [Json] ReadOnlySpan<byte> written)
    {
        json.WriteStartObject();
        json.WritePropertyName(response);
        // Written by this file a moment ago, so there is nothing for validation to find.
        json.WriteRawValue(written, skipInputValidation: true);
        json.WriteEndObject();
    }

    /// <summary>
    /// An entry that was rejected or failed. Mirrors what <see cref="QueryBatchResult"/> serializes to:
    /// no <c>response</c>, and a <c>code</c> written only when it is not its default, since the member
    /// is omitted when it is.
    /// </summary>
    public static void WriteEntry(Utf8JsonWriter json, string message, HttpStatusCode entryStatus, ScryErrorCode entryCode)
    {
        json.WriteStartObject();
        json.WriteString(error, message);
        // Always 400, 403 or 500 for a reported entry, so never the default that would omit it. The
        // name, not the number: the shared options write an enum as its name, and this has to match.
        json.WriteString(status, Name(entryStatus));
        if (entryCode != ScryErrorCode.Unknown)
        {
            json.WriteString(code, Name(entryCode));
        }

        json.WriteEndObject();
    }

    static JsonEncodedText Name(HttpStatusCode entryStatus) =>
        entryStatus switch
        {
            HttpStatusCode.BadRequest => badRequest,
            HttpStatusCode.Forbidden => forbidden,
            HttpStatusCode.InternalServerError => internalServerError,
            _ => throw new ArgumentOutOfRangeException(nameof(entryStatus), entryStatus, null)
        };

    // The six an entry can carry. A code outside them is a new answer the batch has learned to give
    // without this learning to write it, which is a mismatch with QueryBatchResult rather than
    // something to encode generically.
    static JsonEncodedText Name(ScryErrorCode entryCode) =>
        entryCode switch
        {
            ScryErrorCode.Validation => validation,
            ScryErrorCode.StaleClient => stale,
            ScryErrorCode.Forbidden => denied,
            ScryErrorCode.ExecutionFailed => executionFailed,
            ScryErrorCode.InvalidCursor => invalidCursor,
            ScryErrorCode.UnlistedQuery => unlistedQuery,
            _ => throw new ArgumentOutOfRangeException(nameof(entryCode), entryCode, null)
        };
}

/// <summary>
/// The per-shape row writer: the projection's slot paths merged into one name tree, with every name
/// camel-cased and JSON-escaped once, so writing a row is a walk over precomputed
/// <see cref="JsonEncodedText"/> and boxed values.
/// </summary>
/// <remarks>
/// The tree reproduces the exact semantics of the dictionary shaping it replaces — built on original
/// (pre-camel) names, a duplicate leaf overwrites in place, and a nested path claims the position of
/// any scalar it collides with — so a pathological projection serializes identically on both paths.
/// </remarks>
sealed class PlanShapeWriter
{
    sealed class Node(string name)
    {
        public JsonEncodedText Encoded = JsonEncodedText.Encode(JsonNamingPolicy.CamelCase.ConvertName(name));
        public int Slot = -1;
        public bool Binary;
        public List<Node>? Children;
        public Dictionary<string, int>? Index;

        // The member names of a projected collection of rows, where the slot holds one object array
        // per element; null for every other leaf.
        public JsonEncodedText[]? Elements;
    }

    static JsonEncodedText bin = JsonEncodedText.Encode(ScryBinary.PartProperty);

    Node root;

    PlanShapeWriter(Node root) =>
        this.root = root;

    // Keyed on the shape rather than kept on the plan that asked for it: a ProjectionPlan is built per
    // request, so a writer held there is rebuilt for every request of the same projection. Building one
    // is a node and an escaped name per member, which only pays for itself once there are rows to
    // amortize it over — a single row never does. Shared, it is built once for the process.
    //
    // A writer is immutable once built and is published through the dictionary, so concurrent readers
    // see it whole. Two threads that both miss build identical writers and one of them wins, which is
    // the same benign race the per-plan field had.
    static ConcurrentDictionary<ShapeKey, PlanShapeWriter> writers = new();

    // A projection is the client's, so the number of distinct shapes reaching this is bounded only by
    // what a caller chooses to send. Growth stops here and a shape arriving past the limit builds its
    // own writer per request — which is what every shape did before this cache, so a caller who fills
    // it degrades the service to its previous behavior rather than to a new failure.
    const int limit = 512;

    static int cachedWriters;

    /// <summary>The writer for a shape, built once per process and shared by every plan of that shape.</summary>
    public static PlanShapeWriter Get(
        IReadOnlyList<IReadOnlyList<string>> shape,
        IReadOnlyList<bool>? binarySlots,
        IReadOnlyList<IReadOnlyList<string>?>? elements = null)
    {
        var key = new ShapeKey(shape, binarySlots, elements);
        if (writers.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var writer = Create(shape, binarySlots, elements);
        // Counted on the side: ConcurrentDictionary.Count takes every lock in the dictionary, and a
        // miss is what a caller sending new shapes makes every request.
        if (Volatile.Read(ref cachedWriters) < limit &&
            writers.TryAdd(key, writer))
        {
            Interlocked.Increment(ref cachedWriters);
        }

        return writer;
    }

    /// <summary>
    /// A shape's identity: its paths, segment by segment, and its binary slots. Compared by value across
    /// the lists two requests of one projection arrive as, and hashed the same way, so finding a
    /// writer allocates nothing — where a string spelling of the shape was built per request, on the
    /// hit path too. Segments are compared one at a time, so no projected name can be arranged to read
    /// as a different shape's: the names are the client's, and a caller who could collide two shapes
    /// would have one projection answered in another's member order.
    /// </summary>
    readonly struct ShapeKey(
        IReadOnlyList<IReadOnlyList<string>> shape,
        IReadOnlyList<bool>? binary,
        IReadOnlyList<IReadOnlyList<string>?>? elements) :
        IEquatable<ShapeKey>
    {
        readonly IReadOnlyList<IReadOnlyList<string>> shape = shape;
        readonly IReadOnlyList<bool>? binary = binary;
        readonly IReadOnlyList<IReadOnlyList<string>?>? elements = elements;

        public bool Equals(ShapeKey other)
        {
            if (shape.Count != other.shape.Count ||
                binary is null != other.binary is null ||
                !SameElements(other.elements))
            {
                return false;
            }

            for (var slot = 0; slot < shape.Count; slot++)
            {
                var path = shape[slot];
                var otherPath = other.shape[slot];
                if (path.Count != otherPath.Count)
                {
                    return false;
                }

                for (var segment = 0; segment < path.Count; segment++)
                {
                    if (!string.Equals(path[segment], otherPath[segment], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }

            // Same paths shaped by different binary slots are different writers, so the flags are part
            // of the identity rather than an attribute of it.
            if (binary is null)
            {
                return true;
            }

            if (binary.Count != other.binary!.Count)
            {
                return false;
            }

            for (var slot = 0; slot < binary.Count; slot++)
            {
                if (binary[slot] != other.binary[slot])
                {
                    return false;
                }
            }

            return true;
        }

        // The element names of a collection of rows are part of the identity too: the same paths
        // with differently named elements are different writers.
        bool SameElements(IReadOnlyList<IReadOnlyList<string>?>? other)
        {
            if (elements is null ||
                other is null)
            {
                return elements is null == other is null;
            }

            if (elements.Count != other.Count)
            {
                return false;
            }

            for (var slot = 0; slot < elements.Count; slot++)
            {
                var names = elements[slot];
                var otherNames = other[slot];
                if (names is null ||
                    otherNames is null)
                {
                    if (names is null != otherNames is null)
                    {
                        return false;
                    }

                    continue;
                }

                if (names.Count != otherNames.Count)
                {
                    return false;
                }

                for (var i = 0; i < names.Count; i++)
                {
                    if (!string.Equals(names[i], otherNames[i], StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public override bool Equals(object? obj) =>
            obj is ShapeKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(shape.Count);
            foreach (var path in shape)
            {
                hash.Add(path.Count);
                foreach (var segment in path)
                {
                    hash.Add(segment, StringComparer.Ordinal);
                }
            }

            if (binary is not null)
            {
                hash.Add(binary.Count);
                foreach (var slot in binary)
                {
                    hash.Add(slot);
                }
            }

            if (elements is not null)
            {
                hash.Add(elements.Count);
                foreach (var names in elements)
                {
                    hash.Add(names?.Count ?? -1);
                    if (names is null)
                    {
                        continue;
                    }

                    foreach (var name in names)
                    {
                        hash.Add(name, StringComparer.Ordinal);
                    }
                }
            }

            return hash.ToHashCode();
        }
    }

    static PlanShapeWriter Create(
        IReadOnlyList<IReadOnlyList<string>> shape,
        IReadOnlyList<bool>? binarySlots = null,
        IReadOnlyList<IReadOnlyList<string>?>? elements = null)
    {
        var root = Branch(new(""));
        for (var slot = 0; slot < shape.Count; slot++)
        {
            var path = shape[slot];
            var node = root;
            for (var segment = 0; segment < path.Count - 1; segment++)
            {
                var child = Child(node, path[segment]);
                if (child.Children is null)
                {
                    // A scalar leaf under this name gives way to the nested object, keeping its
                    // position — the same replacement the dictionary path performs.
                    child.Slot = -1;
                    Branch(child);
                }

                node = child;
            }

            var leaf = Child(node, path[^1]);
            // A repeated name overwrites in place; a leaf claiming an object's name drops its children.
            leaf.Children = null;
            leaf.Index = null;
            leaf.Slot = slot;
            leaf.Binary = binarySlots?[slot] == true;
            leaf.Elements = elements?[slot]?
                .Select(_ => JsonEncodedText.Encode(JsonNamingPolicy.CamelCase.ConvertName(_)))
                .ToArray();
        }

        return new(root);
    }

    static Node Branch(Node node)
    {
        node.Children = [];
        node.Index = new(StringComparer.Ordinal);
        return node;
    }

    static Node Child(Node parent, string name)
    {
        if (parent.Index!.TryGetValue(name, out var position))
        {
            return parent.Children![position];
        }

        var child = new Node(name);
        parent.Index[name] = parent.Children!.Count;
        parent.Children.Add(child);
        return child;
    }

    public void WriteRow(Utf8JsonWriter json, object?[] row, BinaryPartCollector? binary = null) =>
        WriteObject(json, root, row, binary);

    /// <summary>
    /// Writes a row as the disclosure audit records it: the object <see cref="WriteRow"/> writes, with
    /// each binary value named by its digest and length rather than carried. So the record of a row
    /// does not depend on whether its bytes travelled inline or as a part, and does not hold them.
    /// </summary>
    /// <remarks>
    /// Apart from <see cref="WriteObject"/> rather than a mode of it, so that writing a row for a host
    /// with the audit off is the code it always was. Takes no collector: a row is written this way
    /// beside its wire form, never instead of it, and only the wire form may claim a part's index.
    /// </remarks>
    /// <param name="json">Where the row is written.</param>
    /// <param name="row">The projected row.</param>
    /// <param name="capture">What records a binary value's digest.</param>
    /// <param name="leftOut">Per slot, whether the slot is left out of the record and marked in its place.</param>
    public void WriteCanonicalRow(Utf8JsonWriter json, object?[] row, DisclosureCapture capture, IReadOnlyList<bool>? leftOut = null) =>
        WriteCanonical(json, root, row, capture, leftOut);

    static void WriteCanonical(Utf8JsonWriter json, Node node, object?[] row, DisclosureCapture capture, IReadOnlyList<bool>? leftOut)
    {
        json.WriteStartObject();
        foreach (var child in node.Children!)
        {
            json.WritePropertyName(child.Encoded);
            if (child.Children is not null)
            {
                WriteCanonical(json, child, row, capture, leftOut);
                continue;
            }

            if (leftOut?[child.Slot] == true)
            {
                DisclosureCapture.WriteLeftOut(json);
                continue;
            }

            if (row[child.Slot] is byte[] bytes)
            {
                capture.WriteDigest(json, bytes);
                continue;
            }

            if (child.Elements is { } names)
            {
                WriteRows(json, names, row[child.Slot], capture);
                continue;
            }

            WriteCanonicalValue(json, row[child.Slot], capture);
        }

        json.WriteEndObject();
    }

    // A value as the record holds it: bytes by digest, inside a list too.
    static void WriteCanonicalValue(Utf8JsonWriter json, object? value, DisclosureCapture capture)
    {
        switch (value)
        {
            case byte[] bytes:
                capture.WriteDigest(json, bytes);
                break;
            case IList<byte[]?> list:
                json.WriteStartArray();
                foreach (var item in list)
                {
                    WriteCanonicalValue(json, item, capture);
                }

                json.WriteEndArray();
                break;
            default:
                WriteValue(json, value);
                break;
        }
    }

    /// <summary>
    /// Writes a projected collection of rows: one object per element, its members named from the plan
    /// in the order the element's values were selected. Null where the collection was unreachable.
    /// </summary>
    static void WriteRows(Utf8JsonWriter json, JsonEncodedText[] names, object? value, DisclosureCapture? capture = null)
    {
        if (value is not IEnumerable<object?[]> rows)
        {
            json.WriteNullValue();
            return;
        }

        json.WriteStartArray();
        foreach (var element in rows)
        {
            json.WriteStartObject();
            for (var i = 0; i < names.Length; i++)
            {
                json.WritePropertyName(names[i]);
                if (capture is not null)
                {
                    WriteCanonicalValue(json, element[i], capture);
                }
                else
                {
                    WriteValue(json, element[i]);
                }
            }

            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    static void WriteObject(Utf8JsonWriter json, Node node, object?[] row, BinaryPartCollector? binary)
    {
        json.WriteStartObject();
        foreach (var child in node.Children!)
        {
            json.WritePropertyName(child.Encoded);
            if (child.Children is null)
            {
                // A binary slot's value leaves as a part and {"$bin":n} holds its position — the same
                // bytes serializing a BinaryPlaceholder produces on the general path. Null stays
                // inline and produces no part.
                if (child.Binary &&
                    binary is not null &&
                    row[child.Slot] is byte[] bytes)
                {
                    json.WriteStartObject();
                    json.WriteNumber(bin, binary.Add(bytes));
                    json.WriteEndObject();
                }
                else if (child.Elements is { } names)
                {
                    WriteRows(json, names, row[child.Slot]);
                }
                else
                {
                    WriteValue(json, row[child.Slot]);
                }
            }
            else
            {
                WriteObject(json, child, row, binary);
            }
        }

        json.WriteEndObject();
    }

    /// <summary>
    /// Writes one projected value. A row's leaves go through here, and so does a scalar terminal, which
    /// is a leaf with no row around it.
    /// </summary>
    /// <remarks>
    /// The fast cases call the same <see cref="Utf8JsonWriter"/> primitives the serializer's own
    /// converters call, so their bytes are identical by construction. Everything else — enums (the
    /// name-writing tolerant converter), dates-without-time, chars, unsigned widths — goes through the
    /// serializer itself.
    /// </remarks>
    public static void WriteValue(Utf8JsonWriter json, object? value)
    {
        switch (value)
        {
            case null:
                json.WriteNullValue();
                break;
            case string text:
                json.WriteStringValue(text);
                break;
            case bool flag:
                json.WriteBooleanValue(flag);
                break;
            case int number:
                json.WriteNumberValue(number);
                break;
            case long number:
                json.WriteNumberValue(number);
                break;
            case decimal number:
                json.WriteNumberValue(number);
                break;
            case double number:
                json.WriteNumberValue(number);
                break;
            case DateTime moment:
                json.WriteStringValue(moment);
                break;
            case Guid guid:
                json.WriteStringValue(guid);
                break;
            case DateTimeOffset moment:
                json.WriteStringValue(moment);
                break;
            case float number:
                json.WriteNumberValue(number);
                break;
            case short number:
                json.WriteNumberValue(number);
                break;
            case byte number:
                json.WriteNumberValue(number);
                break;
            case byte[] bytes:
                json.WriteBase64StringValue(bytes);
                break;
            // A projected collection of values, each written as the leaf it would be on its own.
            case IList list:
                json.WriteStartArray();
                foreach (var item in list)
                {
                    WriteValue(json, item);
                }

                json.WriteEndArray();
                break;
            default:
                JsonSerializer.Serialize(json, value, value.GetType(), ScryJson.Options);
                break;
        }
    }
}
