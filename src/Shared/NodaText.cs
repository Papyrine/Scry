// Linked into Scry.Wire, Scry.Client and Scry.Server beside NodaTypes: the one text form each listed
// NodaTime type travels as. A constant, a cursor's key, a command's payload and an answer all use it, so
// the forms are part of the wire contract. docs/wire-format.md lists them.

/// <summary>The text of a NodaTime value, written and read without a reference to NodaTime.</summary>
static class NodaText
{
    const string date = "uuuu'-'MM'-'dd";
    const string time = "HH':'mm':'ss;FFFFFFFFF";

    // Followed by a space and the calendar's id, which is checked and cut off.
    const string calendar = "' 'c";
    const string iso = " ISO";

    // To the second, though what is written stops at the minute: an offset with seconds in it has no
    // ISO text, and no column holds one, so it is found here and refused.
    const string offset = "o<Z+HH:mm:ss>";
    const string noSeconds = ":00";

    /// <summary>Writes a value of one of the types <see cref="NodaTypes"/> lists.</summary>
    /// <exception cref="NotSupportedException">The value has no text that reads back as itself.</exception>
    public static string Write(object value)
    {
        var name = value.GetType().Name;
        switch (name)
        {
            case "Instant":
                return Format(value, $"{date}'T'{time}'Z'");

            case "LocalTime":
                return Format(value, time);

            case "LocalDate":
                return InIso(name, Format(value, $"{date}{calendar}"));

            case "LocalDateTime":
                return InIso(name, Format(value, $"{date}'T'{time}{calendar}"));

            case "OffsetDateTime":
                return InMinutes(InIso(name, Format(value, $"{date}'T'{time}{offset}{calendar}")));

            default:
                throw new NotSupportedException($"'{name}' is not a NodaTime type Scry carries.");
        }
    }

    // Each of them is IFormattable and reads a pattern of NodaTime's as its format.
    static string Format(object value, string pattern) =>
        ((IFormattable) value).ToString(pattern, CultureInfo.InvariantCulture);

    // A date in another calendar has that calendar's year, month and day, and the same text read back
    // would be another day.
    static string InIso(string name, string text)
    {
        if (text.EndsWith(iso, StringComparison.Ordinal))
        {
            return text[..^iso.Length];
        }

        var id = text[(text.LastIndexOf(' ') + 1)..];
        throw new NotSupportedException($"A {name} in the {id} calendar cannot be carried: its text would be read as a day of the ISO calendar. Call WithCalendar(CalendarSystem.Iso) first.");
    }

    static string InMinutes(string text)
    {
        if (text[^1] == 'Z')
        {
            return text;
        }

        if (text.EndsWith(noSeconds, StringComparison.Ordinal))
        {
            return text[..^noSeconds.Length];
        }

        throw new NotSupportedException("An OffsetDateTime whose offset is not a whole number of minutes cannot be carried: neither ISO 8601 nor a database column has room for the seconds.");
    }

    /// <summary>Reads text as a value of one of the types <see cref="NodaTypes"/> lists.</summary>
    /// <exception cref="FormatException">The text is not a value of the type.</exception>
    public static object Read(string text, Type type)
    {
        var value = converters.GetOrAdd(type, Converter).ConvertFromInvariantString(text)!;
        if (type.Name == "OffsetDateTime")
        {
            try
            {
                Write(value);
            }
            catch (NotSupportedException exception)
            {
                throw new FormatException(exception.Message);
            }
        }

        return value;
    }

    /// <summary>
    /// Whether a value is one a database column can hold: a year from 1 to 9999, in steps of 100
    /// nanoseconds. A provider cuts a finer parameter down to what its type holds and says nothing, so
    /// a comparison with one leaves out a row it should return, or returns one it should not.
    /// </summary>
    public static bool FitsAColumn(object value)
    {
        var text = Write(value);
        if (text[0] == '-' ||
            text.StartsWith("0000-", StringComparison.Ordinal))
        {
            return false;
        }

        var point = text.IndexOf('.');
        if (point < 0)
        {
            return true;
        }

        var digits = 0;
        for (var i = point + 1; i < text.Length && char.IsAsciiDigit(text[i]); i++)
        {
            digits++;
        }

        return digits <= 7;
    }

    static ConcurrentDictionary<Type, TypeConverter> converters = new();

    // Every listed type names a converter of its own, which reads the same ISO forms with the invariant
    // culture. Read off the attribute and not asked of TypeDescriptor, which in a trimmed application
    // may refuse a type nobody registered. The attribute's type name is one the trimmer follows, so the
    // converter and its constructor are kept wherever the type is.
    static TypeConverter Converter(Type type)
    {
        if (type.GetCustomAttribute<TypeConverterAttribute>() is not { } attribute ||
            Type.GetType(attribute.ConverterTypeName) is not { } converter)
        {
            throw new NotSupportedException($"'{type.FullName}' declares no converter to read its text with. Scry reads the types of NodaTime 3.");
        }

        return (TypeConverter) Activator.CreateInstance(converter)!;
    }
}
