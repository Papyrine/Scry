/// <summary>
/// How the page writes the things every view shows: a time, an address, a number of bytes, a piece
/// of JSON. In one place so that a time reads the same in a table as in a heading.
/// </summary>
static class Show
{
    /// <summary>
    /// A time in UTC, to the second. Always UTC and never the reader's own zone: two people reading
    /// the same record of who saw what, in two places, should be reading the same times.
    /// </summary>
    public static string When(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static string When(DateTimeOffset? at)
    {
        if (at is { } known)
        {
            return When(known);
        }

        return "";
    }

    /// <summary>The start of an address, which is enough to tell two versions of a row apart at a glance.</summary>
    public static string Short(string address)
    {
        if (address.Length <= 10)
        {
            return address;
        }

        return $"{address[..10]}…";
    }

    public static string Bytes(long count)
    {
        if (count < 1024)
        {
            return $"{count.ToString(CultureInfo.InvariantCulture)} B";
        }

        if (count < 1024 * 1024)
        {
            return $"{(count / 1024d).ToString("0.#", CultureInfo.InvariantCulture)} KB";
        }

        return $"{(count / (1024d * 1024)).ToString("0.#", CultureInfo.InvariantCulture)} MB";
    }

    /// <summary>A length of time in the largest whole unit it is: days, hours, minutes or seconds.</summary>
    public static string Span(TimeSpan span)
    {
        if (span.Ticks % TimeSpan.TicksPerDay == 0)
        {
            return Count((long) span.TotalDays, "day");
        }

        if (span.Ticks % TimeSpan.TicksPerHour == 0)
        {
            return Count((long) span.TotalHours, "hour");
        }

        if (span.Ticks % TimeSpan.TicksPerMinute == 0)
        {
            return Count((long) span.TotalMinutes, "minute");
        }

        return Count((long) Math.Ceiling(span.TotalSeconds), "second");
    }

    static string Count(long count, string unit)
    {
        var number = count.ToString("N0", CultureInfo.InvariantCulture);
        if (count == 1)
        {
            return $"{number} {unit}";
        }

        return $"{number} {unit}s";
    }

    /// <summary>Who an answer was recorded under, with a name for nobody.</summary>
    public static string Caller(string? caller) =>
        caller ?? "(nobody)";

    /// <summary>
    /// JSON laid out to be read, where the text is JSON. Anything else — SQL, a marker for content
    /// the store no longer holds — is shown as it is.
    /// </summary>
    public static string Json([StringSyntax(Syntax.Any)] string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(
                       buffer,
                       new()
                       {
                           Indented = true
                       }))
            {
                document.WriteTo(writer);
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int) buffer.Length);
        }
        catch (JsonException)
        {
            return text;
        }
    }

    /// <summary>What a time field shows before anything is typed in it: the one form it reads.</summary>
    public const string TimeHint = "2026-03-01 09:00";

    /// <summary>What a <c>To</c> field says of itself: a date alone in it means the whole of that day.</summary>
    public const string ToHint = "A date alone is the whole of that day.";

    // A date, or a date and a time, written the one way that means the same wherever it is read. A
    // field the browser draws would show it in the reader's own order of day and month, under a
    // heading that says UTC, and be read differently by two people looking at one link. The last form
    // is the one an address carries a day's last instant in.
    [DateTimeFormat]
    static string[] forms =
    [
        "yyyy-MM-dd",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-ddTHH:mm",
        "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.FFFFFFF"
    ];

    // The last instant of a day, which is what a bare date means as a To bound: both bounds are
    // inclusive, so the day's first instant would leave the day out.
    static TimeSpan dayEnd = TimeSpan.FromDays(1) - TimeSpan.FromTicks(1);

    /// <summary>
    /// The instant a typed time names, or null where it names none: nothing typed, or something this
    /// page does not read as a time. There is no zone to type, and one zone on the page: UTC.
    /// </summary>
    public static DateTimeOffset? Instant(string? typed)
    {
        if (DateTime.TryParseExact((typed ?? "").Trim(), forms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.Zero);
        }

        return null;
    }

    /// <summary>Whether something was typed that is not a time. Nothing typed is not a mistake.</summary>
    public static bool Mistyped(string? typed) =>
        !string.IsNullOrWhiteSpace(typed) &&
        Instant(typed) is null;

    /// <summary>A typed time as an address carries it, or null where there is none to carry.</summary>
    public static string? Stamp(string? typed) =>
        Instant(typed)?.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// A typed <c>To</c> bound as an address carries it. A date alone means the whole of that day, so
    /// it is carried as the day's last instant; anything else is carried as <see cref="Stamp"/> carries it.
    /// </summary>
    public static string? StampTo(string? typed)
    {
        if (Instant(typed) is not { } instant)
        {
            return null;
        }

        if (IsDate(typed))
        {
            return instant.Add(dayEnd).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
        }

        return Stamp(typed);
    }

    // Whether what was typed is a date alone.
    static bool IsDate(string? typed) =>
        DateTime.TryParseExact((typed ?? "").Trim(), forms[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>What an address carries as a time, as its field shows it: to the minute, unless it has seconds.</summary>
    public static string Typed(string? stamp)
    {
        if (Instant(stamp) is not { } instant)
        {
            return "";
        }

        if (instant.Second == 0)
        {
            return instant.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        return instant.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What an address carries as a <c>To</c> bound, as its field shows it: a day's last instant is
    /// the date alone that meant it, and anything else is as <see cref="Typed"/> shows it.
    /// </summary>
    public static string TypedTo(string? stamp)
    {
        if (Instant(stamp) is { } instant &&
            instant.TimeOfDay == dayEnd)
        {
            return instant.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        return Typed(stamp);
    }
}
