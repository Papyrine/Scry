// Linked into Scry.Server, Scry.Client and Scry.SourceGenerator: the server and the generator have to
// agree about which [CommandFile] is one, and the client refuses a file before sending it in the words the
// server would have. The generator also builds for netstandard2.0, so this has to compile there too.

/// <summary>
/// What a command's file is held to before any of it is read: what the model may ask for, and what a
/// sender may say.
/// </summary>
static class CommandFileRules
{
    public const int MaxNameLength = 255;

    const int maxContentTypeLength = 255;

    /// <summary>
    /// What is wrong with how a payload property declares a file, written to follow the property's name,
    /// or null where nothing is: the property and the attribute have to come together, and what the
    /// attribute says has to mean something.
    /// </summary>
    /// <param name="isFile">Whether the property is a <c>ScryFile</c>.</param>
    /// <param name="maxBytes">What its <c>[CommandFile]</c> says, or null where it carries none.</param>
    /// <param name="contentTypes">The types its <c>[CommandFile]</c> names.</param>
    public static string? Problem(bool isFile, long? maxBytes, IEnumerable<string?> contentTypes)
    {
        if (maxBytes is not { } largest)
        {
            if (isFile)
            {
                return "is a ScryFile with no [CommandFile], so nothing says how large a file it takes. Give it one, as [CommandFile(5_000_000, \"image/png\")].";
            }

            return null;
        }

        if (!isFile)
        {
            return "carries [CommandFile] but is not a ScryFile. A file a command carries is declared as a ScryFile, which is read as it arrives; any other property is sent inside the command, and is held to ScryOptions.MaxCommandBytes.";
        }

        if (largest <= 0)
        {
            return $"takes a file of at most {largest} bytes. Give its [CommandFile] a largest size above zero.";
        }

        foreach (var contentType in contentTypes)
        {
            if (contentType is null ||
                !IsContentType(contentType, allowAny: true))
            {
                return $"takes '{contentType}', which is not a content type. Write each as 'type/subtype', or as 'type/*' to take every subtype of one.";
            }
        }

        return null;
    }

    /// <summary>
    /// What is wrong with what a sender says of a file, or null where nothing is. Names the property and
    /// never repeats what was said, which is the sender's to choose and would otherwise reach whoever
    /// reads the error.
    /// </summary>
    public static string? Refusal(string property, long maxBytes, IReadOnlyList<string> contentTypes, string name, string contentType, long? length)
    {
        if (!IsName(name))
        {
            return $"The name of the file '{property}' is not one that can be taken. A name is at most {MaxNameLength} characters, and holds no slash and no control character.";
        }

        if (!IsContentType(contentType, allowAny: false))
        {
            return $"The content type of the file '{property}' is not one. It is sent as 'type/subtype'.";
        }

        if (!Takes(contentTypes, contentType))
        {
            return $"The file '{property}' has to be {string.Join(" or ", contentTypes)}.";
        }

        if (length is < 0)
        {
            return $"The length of the file '{property}' is not one.";
        }

        if (length > maxBytes)
        {
            return TooLarge(property, maxBytes);
        }

        return null;
    }

    public static string TooLarge(string property, long maxBytes) =>
        $"The file '{property}' may be at most {maxBytes} bytes.";

    /// <summary>
    /// Whether <paramref name="contentType"/> is among the types taken, which are none where any is. One
    /// that is itself a <c>type/*</c> is, where that whole type is.
    /// </summary>
    public static bool Takes(IReadOnlyList<string> contentTypes, string contentType)
    {
        if (contentTypes.Count == 0)
        {
            return true;
        }

        foreach (var taken in contentTypes)
        {
            if (string.Equals(taken, contentType, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (taken.EndsWith("/*", StringComparison.Ordinal) &&
                contentType.StartsWith(taken.Substring(0, taken.Length - 1), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Bare: two tokens and nothing after them. A parameter, as in 'text/plain; charset=utf-8', would give
    // one type more than one spelling.
    static bool IsContentType(string value, bool allowAny)
    {
        if (value.Length > maxContentTypeLength)
        {
            return false;
        }

        var slash = value.IndexOf('/');
        if (slash <= 0 ||
            slash == value.Length - 1)
        {
            return false;
        }

        var subtype = value.Substring(slash + 1);
        return IsToken(value.Substring(0, slash)) &&
               (IsToken(subtype) || (allowAny && subtype == "*"));
    }

    // RFC 9110's token, less the star, which here means every subtype.
    static bool IsToken(string value)
    {
        foreach (var ch in value)
        {
            if (ch is (>= 'a' and <= 'z') or
                (>= 'A' and <= 'Z') or
                (>= '0' and <= '9') or
                '!' or '#' or '$' or '%' or '&' or '\'' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~')
            {
                continue;
            }

            return false;
        }

        return true;
    }

    // One segment of a path, holding nothing that would make it read as something it is not. Refused rather
    // than cleaned: a cleaned name is a different name, and two can become the same one.
    static bool IsName(string value)
    {
        if (value.Length > MaxNameLength ||
            string.IsNullOrWhiteSpace(value) ||
            value is "." or "..")
        {
            return false;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch is '/' or '\\' ||
                char.IsControl(ch) ||
                IsDirectional(ch) ||
                ch is '\u2028' or '\u2029')
            {
                return false;
            }

            if (!char.IsSurrogate(ch))
            {
                continue;
            }

            // Half a pair is not a character, and is written differently by everything that meets it.
            if (!char.IsHighSurrogate(ch) ||
                i + 1 == value.Length ||
                !char.IsLowSurrogate(value[i + 1]))
            {
                return false;
            }

            i++;
        }

        return true;
    }

    // The characters that turn the direction of what follows, which make 'photo<202E>gpj.exe' read as
    // 'photoexe.jpg'. The marks a right-to-left name needs are not among them.
    static bool IsDirectional(char ch) =>
        ch is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
