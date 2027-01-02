using System.Text.Json.Serialization.Metadata;

/// <summary>
/// The files a command carries, found on the command sent: which of its properties are one, what the
/// payload calls each, and what the server takes for it.
/// </summary>
static class CommandUploads
{
    /// <param name="Name">The property, as the server's class spells it: what an error names.</param>
    /// <param name="Key">The property, as the payload spells it: what names the file's bytes.</param>
    /// <param name="Limit">What the server takes, or null for a class the generator did not write.</param>
    /// <param name="File">The file as the command holds it.</param>
    public readonly record struct Upload(string Name, string Key, ScryUploadLimitAttribute? Limit, ScryUpload File);

    readonly record struct Member(string Name, string Key, ScryUploadLimitAttribute? Limit, Func<object, object?> Get);

    static ConcurrentDictionary<Type, Member[]> members = new();

    /// <summary>
    /// The files set on a command, in the order their bytes follow it: ordinal by property name, which is
    /// the order the server reads them in. Empty for a command carrying none.
    /// </summary>
    public static IReadOnlyList<Upload> Of(object command)
    {
        var declared = members.GetOrAdd(command.GetType(), Read);
        if (declared.Length == 0)
        {
            return [];
        }

        var uploads = new List<Upload>(declared.Length);
        foreach (var member in declared)
        {
            if (member.Get(command) is ScryUpload file)
            {
                uploads.Add(new(member.Name, member.Key, member.Limit, file));
            }
        }

        return uploads;
    }

    /// <summary>
    /// What the server would refuse the files for before reading any, in its own words, or null where it
    /// would take them. Asked before anything is sent: a file that is too large is refused here at once,
    /// and by the server only after the connection has carried much of it.
    /// </summary>
    public static IReadOnlyList<CommandError>? Refused(IReadOnlyList<Upload> uploads)
    {
        List<CommandError>? errors = null;
        foreach (var (name, _, limit, file) in uploads)
        {
            if (limit is not null &&
                CommandFileRules.Refusal(name, limit.MaxBytes, limit.ContentTypes, file.Name, file.ContentType, file.Length) is { } refusal)
            {
                errors ??= [];
                errors.Add(
                    new(refusal)
                    {
                        Member = name
                    });
            }
        }

        return errors;
    }

    static Member[] Read(Type type) =>
    [
        .. ScryJson.Options.GetTypeInfo(type).Properties
            .Where(_ => _.PropertyType == typeof(ScryUpload) && _.Get is not null)
            .Select(Read)
            .OrderBy(_ => _.Name, StringComparer.Ordinal)
    ];

    static Member Read(JsonPropertyInfo property)
    {
        var limit = property.AttributeProvider?
            .GetCustomAttributes(typeof(ScryUploadLimitAttribute), inherit: false)
            .OfType<ScryUploadLimitAttribute>()
            .FirstOrDefault();
        var name = (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;
        return new(name, property.Name, limit, property.Get!);
    }
}
