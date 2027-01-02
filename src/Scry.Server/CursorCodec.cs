/// <summary>
/// Encodes and decodes opaque, sealed keyset paging cursors. A cursor carries the ordering-key values
/// of a page's last row, or of its first where it leads back, as tagged constants; the server turns
/// them back into a seek predicate. It is
/// sealed with authenticated encryption (AES-GCM under a key derived from <c>CursorKey</c>),
/// which enforces the opaque-cursor contract two ways: a tampered or garbage token is refused early,
/// and the key values — which can be a <c>[Sensitive]</c> member's — never travel in the clear through
/// the URL of the page asked for. It is not an authorization control: a decoded cursor is re-validated and
/// policy-filtered like any other predicate. Shape: <c>base64url(nonce || ciphertext || tag)</c>, the
/// nonce made from the payload unless an ordering key is <c>[Sensitive]</c>.
/// </summary>
static class CursorCodec
{
    // The signed payload: the tagged ordering-key values of the row the page asked for starts past,
    // plus a stamp of the ordering they were read in and the way it is read — see OrderStamp.
    sealed record Payload(IReadOnlyList<CursorValue> Keys, string Order);

    sealed record CursorValue(string? Value, ClrTypeTag Tag);

    const int nonceSize = 12;
    const int tagSize = 16;

    /// <summary>Seals the ordering-key values of a page's row, and the ordering they were read in.</summary>
    /// <param name="keys">The values, as <see cref="TagValue"/> spells them.</param>
    /// <param name="order">The ordering's <see cref="OrderStamp"/>.</param>
    /// <param name="signingKey">The server's key.</param>
    /// <param name="repeatable">
    /// Whether the same values in the same ordering are sealed into the same cursor every time. The
    /// next page is asked for by a URL the cursor is part of, so one that came out different each time
    /// would make every next page a URL nobody has asked for before, and no cache could ever be told
    /// that the copy it holds is still current. What it gives away is that two cursors stop at the same
    /// row, and nothing about the row — so an ordering over a <c>[Sensitive]</c> member is not sealed
    /// this way: two equal cursors there would say that the member's value has not changed.
    /// </param>
    public static string Encode(
        IReadOnlyList<(string? Value, ClrTypeTag Tag)> keys,
        string order,
        byte[] signingKey,
        bool repeatable)
    {
        var payload = new Payload([.. keys.Select(_ => new CursorValue(_.Value, _.Tag))], order);
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, ScryJson.Options);

        var token = new byte[nonceSize + json.Length + tagSize];
        var nonce = token.AsSpan(0, nonceSize);
        var ciphertext = token.AsSpan(nonceSize, json.Length);
        var tag = token.AsSpan(nonceSize + json.Length, tagSize);
        if (repeatable)
        {
            Derive(json, signingKey, nonce);
        }
        else
        {
            RandomNumberGenerator.Fill(nonce);
        }

        using var aes = new AesGcm(Key(signingKey), tagSize);
        aes.Encrypt(nonce, json, ciphertext, tag);
        return Base64Url.EncodeToString(token);
    }

    // The configured key is any length a host chose; AES wants exactly 32 bytes, and hashing it gets
    // there from anything without weakening a key that already was.
    static byte[] Key(byte[] signingKey) =>
        SHA256.HashData(signingKey);

    // A nonce made from what it seals, as AES-SIV makes one: equal payloads share a nonce and are then
    // the same ciphertext, which reveals that they are equal and nothing else, and different payloads
    // share one no more often than two random nonces collide. Keyed, or anyone could check a guess at
    // the payload against the nonce the token carries in the clear; and under a key of its own, since
    // the server's key also signs ETags and encrypts the payload itself.
    static void Derive(ReadOnlySpan<byte> json, byte[] signingKey, Span<byte> nonce)
    {
        Span<byte> nonceKey = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(signingKey, "scry-cursor-nonce"u8, nonceKey);
        Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
        HMACSHA256.HashData(nonceKey, json, hash);
        hash[..nonceSize].CopyTo(nonce);
    }

    /// <summary>
    /// Identifies the ordering a cursor belongs to: the source it read, the steps that changed what
    /// its rows are (a flatten, a narrowing), and every ordering key's path and direction — including
    /// the primary key appended as the tiebreaker, since that is part of the order actually seeked.
    /// Compared on resume so a cursor cannot be applied to an ordering it was not issued for.
    /// </summary>
    /// <remarks>
    /// The <b>ordering</b> rather than the whole pipeline, deliberately. Every way a cursor can produce
    /// a wrong page is a change to the order it resumes: a different key, a different direction, a
    /// different source. A changed filter is not one of those — seeking to "the rows of this set
    /// ordered after this key" stays well defined when the set narrows, so a client may filter further
    /// between pages, which forcing an identical pipeline would have refused. A flatten or a
    /// narrowing is not a filter: it changes which rows the keys are read off, so
    /// <c>Fleet.SelectMany(Machines).OrderBy(Name)</c> and <c>Fleet.OrderBy(Name)</c> stamp apart
    /// even where both types spell their keys the same.
    /// <para>
    /// Only ever compared against another stamp from this same server, and inside a sealed payload,
    /// so it is a fingerprint rather than a security boundary: it exists to catch a client changing
    /// its ordering, not to withstand one forging a cursor.
    /// </para>
    /// </remarks>
    /// <param name="source">The source's name.</param>
    /// <param name="shape">The steps that changed what the rows are, in order.</param>
    /// <param name="keys">The ordering's keys, the tiebreaker among them.</param>
    /// <param name="back">
    /// Whether the cursor is for the page before rather than the one after. In the stamp rather than
    /// beside it in the payload, where a server released before there was a way back would skip a member
    /// it does not know, seek forward, and answer a wrong page; here it finds that the stamp is not its
    /// ordering's, and refuses.
    /// </param>
    public static string OrderStamp(string source, IReadOnlyList<string> shape, IReadOnlyList<SeekKey> keys, bool back)
    {
        var builder = new StringBuilder();
        // Versions the canonical form, so a future change to what is stamped cannot silently match a
        // cursor minted under the old form. What was added for a nullable key and for a way back is
        // written only where there is one, so a forward cursor over keys that are never null, which is
        // every cursor issued before either, still stamps as it did.
        builder.Append("scry-order-v2\n");
        builder.Append(source).Append('\n');
        foreach (var step in shape)
        {
            builder.Append(step).Append('\n');
        }

        foreach (var (key, descending, nulls) in keys)
        {
            // Every seek key is a single-segment member (PlanSeek admits nothing else); anything that
            // is not stamps as its node kind, which differs from any member path and so still parts
            // two orderings that are not the same.
            builder.Append(key is MemberNode member ? string.Join('.', member.Path) : key.GetType().Name);
            builder.Append(descending ? " desc" : " asc");
            // Where a key's nulls sort is part of the order, and so is whether there can be any: a null
            // held for a key that has since been made required would be compared with, and match nothing.
            builder.Append(nulls switch
            {
                ScryNullOrder.First => " nulls first\n",
                ScryNullOrder.Last => " nulls last\n",
                _ => "\n"
            });
        }

        if (back)
        {
            builder.Append("back\n");
        }

        // Encoded into a stack buffer rather than a byte[] of its own: the canonical form is a source
        // name and a handful of member paths, so it comfortably fits one, and a rented array covers
        // the pathological case rather than the common one paying for it.
        var canonical = builder.ToString();
        var maximum = Encoding.UTF8.GetMaxByteCount(canonical.Length);
        byte[]? rented = null;
        var utf8 = maximum <= 512
            ? stackalloc byte[512]
            : rented = ArrayPool<byte>.Shared.Rent(maximum);
        try
        {
            var written = Encoding.UTF8.GetBytes(canonical, utf8);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(utf8[..written], hash);
            // 96 bits, matching the schema stamp's reasoning: compared pairwise rather than searched,
            // so the birthday bound does not apply, and 12 divides by 3 so the base64 needs no padding.
            return Base64Url.EncodeToString(hash[..12]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    public static (IReadOnlyList<ConstNode> Values, string Order) Decode(string cursor, byte[] signingKey)
    {
        byte[] token;
        try
        {
            token = Base64Url.DecodeFromChars(cursor);
        }
        catch (FormatException)
        {
            throw Reject();
        }

        // Nothing sealed is shorter than its nonce and tag around an empty document, and a document
        // is never empty.
        if (token.Length <= nonceSize + tagSize)
        {
            throw Reject();
        }

        var json = new byte[token.Length - nonceSize - tagSize];
        try
        {
            using var aes = new AesGcm(Key(signingKey), tagSize);
            aes.Decrypt(
                token.AsSpan(0, nonceSize),
                token.AsSpan(nonceSize, json.Length),
                token.AsSpan(nonceSize + json.Length, tagSize),
                json);
        }
        catch (CryptographicException)
        {
            throw Reject();
        }

        Payload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<Payload>(json, ScryJson.Options);
        }
        catch (JsonException)
        {
            throw Reject();
        }

        // A cursor minted before the ordering stamp existed carries no Order and cannot be shown to
        // belong to this query, so it is refused rather than trusted — the same "resume point lost"
        // a restart under the ephemeral signing key already produces, and the safe direction.
        if (payload is not { Keys.Count: > 0, Order.Length: > 0 })
        {
            throw Reject();
        }

        return ([.. payload.Keys.Select(_ => new ConstNode(_.Value, _.Tag))], payload.Order);
    }

    /// <summary>
    /// Converts a runtime ordering-key value into the invariant-string + tag form the wire uses for
    /// constants. Unmapped types use the <see cref="ClrTypeTag.String"/> tag — the seek side rebinds
    /// each value against the ordering member's real CLR type, so the tag is only a hint (matching the
    /// client's constant encoding).
    /// </summary>
    /// <remarks>
    /// The server's half of the mapping <c>ValueTag</c> makes on the client, which the two packages
    /// cannot share: a key spelled here differently from the constant the same value becomes there is
    /// a key the seek predicate compares against something else. The temporal spellings in particular
    /// are round-trip forms rather than default ones — a key truncated to the second or the minute
    /// seeks from a row boundary that is not the one the page ended on, which repeats or skips rows.
    /// An enum is the one deliberate difference: a client spells one by name, and a cursor by its
    /// number. The column can hold a value the enum does not declare — whose name is its number
    /// anyway — and the seek side reads a number back from a cursor, sealed and minted here, where
    /// it refuses one in a client's constant.
    /// </remarks>
    public static (string? Value, ClrTypeTag Tag) TagValue(object? value)
    {
        var culture = CultureInfo.InvariantCulture;
        return value switch
        {
            null => (null, ClrTypeTag.Null),
            string text => (text, ClrTypeTag.String),
            bool flag => (flag.ToString(), ClrTypeTag.Boolean),
            int number => (number.ToString(culture), ClrTypeTag.Int32),
            long number => (number.ToString(culture), ClrTypeTag.Int64),
            decimal number => (number.ToString(culture), ClrTypeTag.Decimal),
            double number => (number.ToString(culture), ClrTypeTag.Double),
            // A local Kind is flattened to the wall clock the provider binds anyway, so a fleet whose
            // servers sit in different zones decodes a cursor to the row the encoding one ended on.
            DateTime {Kind: DateTimeKind.Local} local => (local.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", culture), ClrTypeTag.DateTime),
            DateTime date => (date.ToString("O", culture), ClrTypeTag.DateTime),
            Date date => (date.ToString("O", culture), ClrTypeTag.DateOnly),
            DateTimeOffset stamped => (stamped.ToString("O", culture), ClrTypeTag.String),
            Time time => (time.ToString("O", culture), ClrTypeTag.String),
            Guid guid => (guid.ToString(), ClrTypeTag.Guid),
            byte[] bytes => (Convert.ToBase64String(bytes), ClrTypeTag.Bytes),
            Enum enumeration => (enumeration.ToString("D"), ClrTypeTag.Enum),
            // To the nanosecond, whatever the column holds: a key is carried back as it was read, or the
            // next page would skip a row or show one again.
            _ when NodaTypes.Contains(value.GetType()) => (NodaText.Write(value), ClrTypeTag.String),
            _ => (Convert.ToString(value, culture), ClrTypeTag.String)
        };
    }

    static ScryValidationException Reject() =>
        new("Invalid paging cursor.")
        {
            InvalidCursor = true
        };
}
