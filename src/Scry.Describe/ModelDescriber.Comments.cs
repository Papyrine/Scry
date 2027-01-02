static partial class ModelDescriber
{
    /// <summary>The description with the summaries the extract has, as the server adds them.</summary>
    /// <remarks>
    /// Mirrors <c>Schema.WithComments</c>, a pass over the finished description for the reason that is:
    /// what is described without comments is what it was before there were any.
    /// </remarks>
    static ScryIntrospection WithComments(ScryIntrospection description, ModelExtract extract)
    {
        var sources = extract.Sources.ToDictionary(_ => _.ModelName, StringComparer.Ordinal);
        var enums = extract.Enums.ToDictionary(_ => _.Name, StringComparer.Ordinal);
        var commands = extract.Commands.ToDictionary(_ => _.Name, StringComparer.Ordinal);
        var results = extract.Results.ToDictionary(_ => _.Name, StringComparer.Ordinal);
        var capabilities = extract.Capabilities.ToDictionary(_ => _.Name, StringComparer.Ordinal);
        return description with
        {
            Types =
            [
                .. description.Types.Select(type => type with
                {
                    Summary = sources[type.Model].Summary,
                    Members = Described(type.Members, sources[type.Model].Properties)
                })
            ],
            Enums =
            [
                .. description.Enums.Select(enumeration => enumeration with
                {
                    Summary = enums[enumeration.Name].Summary,
                    Summaries = Summaries(enumeration, enums[enumeration.Name])
                })
            ],
            Commands =
            [
                .. description.Commands.Select(command => command with
                {
                    Summary = commands[command.Name].Summary,
                    Properties = Described(command.Properties, commands[command.Name].Properties),
                    Result = command.Result is { } result
                        ? result with
                        {
                            Summary = results[result.Name].Summary,
                            Properties = Described(result.Properties, results[result.Name].Properties)
                        }
                        : null
                })
            ],
            Capabilities = description.Capabilities is { } described
                ?
                [
                    .. described.Select(capability => capability with
                    {
                        Summary = capabilities[capability.Name].Summary
                    })
                ]
                : null
        };
    }

    static IReadOnlyList<ScryMemberInfo> Described(IReadOnlyList<ScryMemberInfo> members, EquatableArray<PropertyInfo> properties)
    {
        var summaries = properties.ToDictionary(_ => _.Name, _ => _.Summary, StringComparer.Ordinal);
        return
        [
            .. members.Select(member => member with {Summary = summaries[member.Name]})
        ];
    }

    // The extract has an enum's in declaration order, as it has its members; the description is in
    // EnumOrder's.
    static IReadOnlyList<string>? Summaries(ScryEnumInfo described, EnumInfo enumeration)
    {
        if (enumeration.Summaries.Length == 0)
        {
            return null;
        }

        var summaries = enumeration.Members
            .Zip(enumeration.Summaries, (name, summary) => (name, summary))
            .ToDictionary(_ => _.name, _ => _.summary, StringComparer.Ordinal);
        return [.. described.Values.Select(_ => summaries[_])];
    }
}
