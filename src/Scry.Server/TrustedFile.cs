/// <summary>
/// The file a trusted list is kept in: client usage's layout for a query, with a mark that says what it
/// is and with nothing in it that changes where no query has. It is committed, and a person reads each
/// change to it.
/// </summary>
/// <remarks>
/// It grants access, so it is never to be had by renaming a file that does not. Client usage's file is
/// refused here and this one is refused there, each by the mark.
/// </remarks>
static class TrustedFile
{
    const int version = 1;

    /// <summary>The member that says a file is a trusted list, which client usage's has not.</summary>
    public const string Mark = "trusted";

    public static void Save(string path, IReadOnlyList<TrustedRelease> releases)
    {
        using var buffer = new PooledBufferWriter();
        using (var json = new Utf8JsonWriter(buffer, UsageFile.Layout))
        {
            json.WriteStartObject();
            json.WriteNumber("version"u8, version);
            json.WriteBoolean(Mark, true);
            json.WriteStartArray("clients"u8);
            foreach (var release in releases.OrderBy(_ => _.Release, StringComparer.Ordinal))
            {
                json.WriteStartObject();
                if (release.Release is { } name)
                {
                    json.WriteString("release"u8, name);
                }

                UsageFile.WriteShapes(json, "queries"u8, release.Queries);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        ChangedFile.Write(Path.GetFullPath(path), [.. buffer.WrittenMemory.Span, (byte) '\n']);
    }

    /// <exception cref="InvalidDataException">The file is not a trusted list, or is one that cannot be used.</exception>
    public static IReadOnlyList<TrustedRelease> Load(string path)
    {
        // language=json
        var content = File.ReadAllText(path);
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (!IsMarked(root))
            {
                throw new InvalidDataException($"'{path}' is not a list of trusted queries. Only {nameof(ScryMemoryUsageStore)}.{nameof(ScryMemoryUsageStore.ExportTrusted)} writes one, from what a test of the client sent: a record of client usage also holds what anybody else sent, and is never trusted.");
            }

            var written = root.GetProperty("version").GetInt32();
            if (written != version)
            {
                throw new InvalidDataException($"The list of trusted queries in '{path}' is version {written}, and this server reads version {version}.");
            }

            return [.. root.GetProperty("clients").EnumerateArray().Select(_ => Read(_, path))];
        }
        catch (Exception exception)
            when (UsageFile.IsUnreadable(exception))
        {
            throw new InvalidDataException($"'{path}' does not hold a list of trusted queries that can be read: {exception.Message}", exception);
        }
    }

    static TrustedRelease Read(JsonElement element, string path)
    {
        var release = element.TryGetProperty("release", out var name) ? name.GetString() : null;

        // ExportTrusted does not write one. What is missing from it would be refused to a real client.
        if (element.TryGetProperty("incomplete", out var incomplete) &&
            incomplete.GetBoolean())
        {
            throw new InvalidDataException($"The list of trusted queries in '{path}' says that {Name(release)} is incomplete: something it sent was left out because a limit was reached, so this server would refuse it. Record it again with higher limits.");
        }

        return new(release, [.. UsageFile.ReadShapes(element, "queries", ScryUsageKind.Query)]);
    }

    /// <summary>Whether what a file holds says that it is a trusted list.</summary>
    public static bool IsMarked(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(Mark, out var mark) &&
        mark.ValueKind == JsonValueKind.True;

    /// <summary>Whether there is a file at <paramref name="path"/>, and it is a trusted list.</summary>
    public static bool IsAt(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return IsMarked(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>What is said to somebody using a trusted list as client usage's file.</summary>
    public static string NotUsage(string path) =>
        $"'{path}' is a list of trusted queries, which {nameof(ScryMemoryUsageStore)}.{nameof(ScryMemoryUsageStore.ExportTrusted)} alone writes, and not a record of client usage. Keep the two in files of their own: what is in this one is answered to anybody who asks it.";

    public static string Name(string? release) =>
        release is null ? "the client with no release" : $"release '{release}'";

    /// <summary>
    /// What <paramref name="after"/> has and <paramref name="before"/> has not, and the other way, to be
    /// read by whoever reviews the change. Empty where they hold the same.
    /// </summary>
    public static string Compare(IReadOnlyList<TrustedRelease> before, IReadOnlyList<TrustedRelease> after)
    {
        var builder = new StringBuilder();
        foreach (var release in before.Concat(after)
                     .Select(_ => _.Release)
                     .Distinct()
                     .Order(StringComparer.Ordinal))
        {
            var was = Lines(before, release);
            var now = Lines(after, release);
            List<string> changes =
            [
                // First, since it is the one to question: a shipped client may still send it.
                .. was.Except(now, StringComparer.Ordinal).Select(_ => $"  - {_}"),
                .. now.Except(was, StringComparer.Ordinal).Select(_ => $"  + {_}")
            ];
            if (changes.Count == 0)
            {
                continue;
            }

            builder.Append(Name(release)).Append('\n');
            foreach (var change in changes)
            {
                builder.Append(change).Append('\n');
            }
        }

        return builder.ToString();
    }

    static List<string> Lines(IReadOnlyList<TrustedRelease> releases, string? release) =>
    [
        .. releases
            .Where(_ => _.Release == release)
            .SelectMany(_ => _.Queries)
            .OrderBy(_ => _.Shape, StringComparer.Ordinal)
            .SelectMany(Lines)
    ];

    static IEnumerable<string> Lines(ScryUsageShape query) =>
        query.Conditions
            .Select(_ => _.Condition)
            .Order(StringComparer.Ordinal)
            .Select(_ => $"{query.Shape} where {_}")
            .Prepend(query.Shape);
}

/// <summary>What one release of a client asks, as a trusted list keeps it.</summary>
/// <param name="Release">What people call it. Null where it was given no name.</param>
/// <param name="Queries">Its queries, each with the filters it was sent with.</param>
sealed record TrustedRelease(string? Release, IReadOnlyList<ScryUsageShape> Queries);
