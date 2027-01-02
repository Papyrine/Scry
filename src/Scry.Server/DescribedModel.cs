/// <summary>A server's description of its model, looked up by name.</summary>
sealed class DescribedModel(ScryIntrospection description)
{
    const string list = "global::System.Collections.Generic.IReadOnlyList<";

    Dictionary<string, ScryTypeInfo> types = description.Types.ToDictionary(_ => _.Model, StringComparer.Ordinal);
    Dictionary<string, ScryEnumInfo> enums = description.Enums.ToDictionary(_ => _.Name, StringComparer.Ordinal);

    public ScryIntrospection Description => description;

    public ScryTypeInfo? Type(string model) =>
        types.GetValueOrDefault(model);

    /// <summary>The type a source returns rows of.</summary>
    public ScryTypeInfo? Source(string name)
    {
        if (description.Sources.FirstOrDefault(_ => _.Name == name) is { } source)
        {
            return Type(source.Model);
        }

        return null;
    }

    public ScryCommandInfo? Command(string name) =>
        description.Commands.FirstOrDefault(_ => _.Name == name);

    /// <summary>A member of a type, or of what it derives from: a type is described with its own alone.</summary>
    public ScryMemberInfo? Member(ScryTypeInfo? type, string name)
    {
        while (type is not null)
        {
            if (type.Members.FirstOrDefault(_ => _.Name == name) is { } member)
            {
                return member;
            }

            type = type.Base is { } parent ? Type(parent) : null;
        }

        return null;
    }

    /// <summary>
    /// The enum a member is of, or is a list of. Null where it is neither, and for an enum of the BCL's,
    /// which is not described.
    /// </summary>
    public ScryEnumInfo? Enum(ScryMemberInfo member) =>
        enums.GetValueOrDefault(Element(member.TypeDisplay));

    /// <summary>The type a navigation or a collection reaches. Null where it reaches none.</summary>
    public ScryTypeInfo? Target(ScryMemberInfo member) =>
        Type(Element(member.TypeDisplay));

    // What a display names once a list and a question mark have been taken off it.
    static string Element(string display)
    {
        if (display.StartsWith(list, StringComparison.Ordinal))
        {
            display = display[list.Length..].TrimEnd('>');
        }

        return display.TrimEnd('?');
    }

    /// <summary>A display as a person writes it, without the namespaces generated code needs.</summary>
    public static string Shown(string display) =>
        display
            .Replace("global::System.Collections.Generic.", "", StringComparison.Ordinal)
            .Replace("global::System.", "", StringComparison.Ordinal)
            .Replace("global::Scry.", "", StringComparison.Ordinal);
}
