// The model's own comments, out of the documentation file the compiler writes beside its DLL. A pass of
// its own over the finished extract, so a model with no such file is read as it was before there was one.
static partial class MetadataModelReader
{
    /// <summary>
    /// The extract with a summary on everything in it that the model documents, or as it was where the
    /// model's documentation file is missing or cannot be read.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>Schema.Comments</c>, which finds the same declarations by
    /// reflection. What is then read for them, and what may not be, is <see cref="DocSummaries"/>,
    /// which both compile.
    /// </remarks>
    static ModelExtract WithComments(
        ModelExtract extract,
        string dllPath,
        MetadataReader reader,
        SignatureDecoder decoder,
        List<Discovered> discovered,
        List<TypeDefinition> commandTypes,
        List<TypeDefinition> capabilityTypes)
    {
        var summaries = DocSummaries.Read(
            Path.ChangeExtension(dllPath, ".xml"),
            () => Subjects(extract, reader, decoder, discovered, commandTypes, capabilityTypes));
        if (summaries is null)
        {
            return extract;
        }

        return extract with
        {
            Sources = new(
                [
                    .. extract.Sources.Select(source =>
                        source with
                        {
                            Summary = summaries.Of(DocKind.Model, source.ModelName),
                            Properties = Described(source.Properties, summaries, DocKind.Model, source.ModelName)
                        })
                ]),
            Enums = new(
                [
                    .. extract.Enums.Select(enumeration =>
                        enumeration with
                        {
                            Summary = summaries.Of(DocKind.Enum, enumeration.Name),
                            Summaries = new([.. summaries.Of(DocKind.Enum, enumeration.Name, enumeration.Members) ?? []])
                        })
                ]),
            Commands = new(
                [
                    .. extract.Commands.Select(command =>
                        command with
                        {
                            Summary = summaries.Of(DocKind.Command, command.Name),
                            Properties = Described(command.Properties, summaries, DocKind.Command, command.Name)
                        })
                ]),
            Results = new(
                [
                    .. extract.Results.Select(result =>
                        result with
                        {
                            Summary = summaries.Of(DocKind.Result, result.Name),
                            Properties = Described(result.Properties, summaries, DocKind.Result, result.Name)
                        })
                ]),
            Capabilities = new(
                [
                    .. extract.Capabilities.Select(capability =>
                        capability with
                        {
                            Summary = summaries.Of(DocKind.Capability, capability.Name)
                        })
                ])
        };
    }

    // A capability member is declared by nothing in the model. What is said of it is the command's or the
    // capability's, which the emitted code reads from there.
    static EquatableArray<PropertyInfo> Described(EquatableArray<PropertyInfo> properties, DocSummaries summaries, DocKind kind, string name) =>
        new(
        [
            .. properties.Select(property =>
                property.Capability is null
                    ? property with {Summary = summaries.Of(kind, name, property.Name)}
                    : property)
        ]);

    // Everything in the extract, and nothing else: what was hidden, or misdeclared, is not in it.
    static IReadOnlyList<DocSubject> Subjects(
        ModelExtract extract,
        MetadataReader reader,
        SignatureDecoder decoder,
        List<Discovered> discovered,
        List<TypeDefinition> commandTypes,
        List<TypeDefinition> capabilityTypes)
    {
        var subjects = new List<DocSubject>();
        var models = discovered.ToDictionary(_ => _.ModelName, StringComparer.Ordinal);
        foreach (var source in extract.Sources)
        {
            var entry = models[source.ModelName];
            subjects.Add(
                new(
                    DocKind.Model,
                    source.ModelName,
                    TypeId(entry.FullName),
                    entry.ClrName,
                    Members(reader, entry.Type, decoder, source.Properties, _ => IsPublicInstance(reader, _)),
                    source.BaseModelName is { } baseName ? TypeId(models[baseName].FullName) : null));
        }

        foreach (var enumeration in extract.Enums)
        {
            var name = DocName(enumeration.FullName);
            subjects.Add(
                new(
                    DocKind.Enum,
                    enumeration.Name,
                    TypeId(enumeration.FullName),
                    enumeration.Name,
                    [.. enumeration.Members.Select(_ => new DocMember(_, [$"F:{name}.{_}"]))]));
        }

        var definitions = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var handle in reader.TypeDefinitions)
        {
            var definition = reader.GetTypeDefinition(handle);
            definitions[FullName(reader, definition)] = definition;
        }

        var results = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in commandTypes)
        {
            var arguments = CommandArguments(reader, type, decoder);
            var name = arguments.Name ?? reader.GetString(type.Name);
            var command = extract.Commands.FirstOrDefault(_ => _.Name == name);
            if (command.Name is null)
            {
                continue;
            }

            subjects.Add(
                new(
                    DocKind.Command,
                    name,
                    TypeId(FullName(reader, type)),
                    name,
                    Members(
                        reader,
                        type,
                        decoder,
                        command.Properties,
                        _ => HasPublicInstanceGetter(reader, _) && HasPublicInstanceSetter(reader, _))));

            if (command.ResultName is not { } resultName ||
                !results.Add(resultName))
            {
                continue;
            }

            var answered = definitions[arguments.Result!];
            subjects.Add(
                new(
                    DocKind.Result,
                    resultName,
                    TypeId(arguments.Result!),
                    resultName,
                    Members(
                        reader,
                        answered,
                        decoder,
                        extract.Results.Single(_ => _.Name == resultName).Properties,
                        _ => HasPublicInstanceGetter(reader, _))));
        }

        foreach (var type in capabilityTypes)
        {
            var name = CapabilityArguments(reader, type, decoder).Name ?? reader.GetString(type.Name);
            if (extract.Capabilities.Any(_ => _.Name == name))
            {
                subjects.Add(new(DocKind.Capability, name, TypeId(FullName(reader, type)), name, []));
            }
        }

        return subjects;
    }

    static IReadOnlyList<DocMember> Members(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        EquatableArray<PropertyInfo> visible,
        Func<PropertyDefinition, bool> reads)
    {
        var names = new HashSet<string>(
            visible.Where(_ => _.Capability is null).Select(_ => _.Name),
            StringComparer.Ordinal);
        var chain = Chain(reader, type, decoder).ToList();
        var members = new List<DocMember>();
        foreach (var entry in PropertiesAlongTheChain(reader, type, decoder, reads))
        {
            var name = reader.GetString(entry.Property.Name);
            if (names.Contains(name))
            {
                members.Add(new(name, DeclarationIds(reader, chain, entry, name)));
            }
        }

        return members;
    }

    // The property's own declaration, each it overrides, and then each it implements: where an editor
    // looks for the comment of a property that has none. Mirrors Schema.DeclarationIds.
    static List<string> DeclarationIds(MetadataReader reader, List<Level> chain, ChainProperty entry, string name)
    {
        var declaring = FullName(reader, entry.Declaring);
        var index = chain.FindIndex(_ => FullName(reader, _.Type) == declaring);
        var ids = new List<string> {PropertyId(declaring, name)};
        var current = entry.Property;
        for (var above = index + 1; above < chain.Count && Overrides(reader, current); above++)
        {
            if (DeclaredProperty(reader, chain[above].Type, name) is not { } overridden)
            {
                continue;
            }

            ids.Add(PropertyId(FullName(reader, chain[above].Type), name));
            current = overridden;
        }

        // What implements an interface is virtual, whether or not it is declared so.
        if (IsVirtual(reader, entry.Property))
        {
            var implemented = new SortedSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var level in chain.Skip(index))
            {
                CollectImplemented(reader, level.Type, name, visited, implemented);
            }

            ids.AddRange(implemented);
        }

        return ids;
    }

    static bool IsVirtual(MetadataReader reader, PropertyDefinition property)
    {
        var accessors = property.GetAccessors();
        var accessor = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
        return !accessor.IsNil &&
               (reader.GetMethodDefinition(accessor).Attributes & MethodAttributes.Virtual) != 0;
    }

    // The interfaces of this assembly a type implements, and those they extend. A generic one is read
    // as it is declared, which is how the compiler names it in the file.
    static void CollectImplemented(
        MetadataReader reader,
        TypeDefinition type,
        string name,
        HashSet<string> visited,
        SortedSet<string> ids)
    {
        foreach (var handle in type.GetInterfaceImplementations())
        {
            if (Definition(reader, reader.GetInterfaceImplementation(handle).Interface) is not { } definition)
            {
                continue;
            }

            var fullName = FullName(reader, definition);
            if (!visited.Add(fullName))
            {
                continue;
            }

            if (DeclaredProperty(reader, definition, name) is not null)
            {
                ids.Add(PropertyId(fullName, name));
            }

            CollectImplemented(reader, definition, name, visited, ids);
        }
    }

    static TypeDefinition? Definition(MetadataReader reader, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeSpecification)
        {
            var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle) handle).Signature);
            if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
            {
                return null;
            }

            // The instantiated type's kind, which an interface's name does not need.
            signature.ReadSignatureTypeCode();
            handle = signature.ReadTypeHandle();
        }

        if (handle.Kind != HandleKind.TypeDefinition)
        {
            return null;
        }

        return reader.GetTypeDefinition((TypeDefinitionHandle) handle);
    }

    static string TypeId(string fullName) => $"T:{DocName(fullName)}";

    static string PropertyId(string fullName, string name) => $"P:{DocName(fullName)}.{name}";

    // The compiler writes a nested type's name with a dot, where metadata has a plus.
    static string DocName(string fullName) => fullName.Replace('+', '.');
}
