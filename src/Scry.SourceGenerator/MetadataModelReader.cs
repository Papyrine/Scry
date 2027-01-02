/// <summary>
/// Reads the allow-listed query surface from a server model assembly using
/// <see cref="MetadataReader"/> — metadata only, never loading or executing the assembly.
/// </summary>
static partial class MetadataModelReader
{
    const string queryableAttribute = "Scry.QueryableAttribute";
    const string queryableViewAttribute = "Scry.QueryableViewAttribute";
    const string queryablePocoAttribute = "Scry.QueryablePocoAttribute";
    const string queryableComplexAttribute = "Scry.QueryableComplexAttribute";
    const string queryIgnoreAttribute = "Scry.QueryIgnoreAttribute";
    const string queryableCollectionAttribute = "Scry.QueryableCollectionAttribute";
    const string keylessAttribute = "Microsoft.EntityFrameworkCore.KeylessAttribute";
    const string obsoleteAttribute = "System.ObsoleteAttribute";
    const string attachmentAttribute = "Scry.AttachmentAttribute";
    const string binaryTransferAttribute = "Scry.BinaryTransferAttribute";
    const string keyAttribute = "System.ComponentModel.DataAnnotations.KeyAttribute";
    const string sensitiveAttribute = "Scry.SensitiveAttribute";
    const string maskedAttribute = "Scry.MaskedAttribute";
    const string maskedWithPolicyAttribute = "Scry.MaskedAttribute`1";
    const string flagsAttribute = "System.FlagsAttribute";
    const string commandAttribute = "Scry.CommandAttribute";
    const string capabilityAttribute = "Scry.CapabilityAttribute";
    const string nullableAttribute = "System.Runtime.CompilerServices.NullableAttribute";
    const string nullableContextAttribute = "System.Runtime.CompilerServices.NullableContextAttribute";
    const string commandIgnoreAttribute = "Scry.CommandIgnoreAttribute";
    const string commandFileAttribute = "Scry.CommandFileAttribute";
    const string fileType = "Scry.ScryFile";

    public static ModelExtract Read(string? dllPath)
    {
        if (string.IsNullOrWhiteSpace(dllPath))
        {
            return ModelExtract.Empty;
        }

        try
        {
            // The generator runs inside the compiler process, whose working directory is not the
            // project's. The shipped targets resolve the path against the project before it becomes
            // compiler-visible; one that arrives relative anyway was wired by hand, and would otherwise
            // read as a file that does not exist and generate nothing, silently. Inside the try: on
            // .NET Framework, which Visual Studio hosts the generator on, a path carrying an invalid
            // character throws here, and thrown out of the pipeline it is a CS8785 naming no cause.
            if (!Path.IsPathRooted(dllPath))
            {
                return new(
                    $"ScryModelDll '{dllPath}' is a relative path. The generator runs inside the compiler process, whose working directory is not the project's, so the path must be absolute: resolve it with $([MSBuild]::NormalizePath('$(MSBuildProjectDirectory)', '$(ScryModelDll)')) before it becomes compiler-visible, as the Scry.Client targets do.",
                    [],
                    [],
                    []);
            }

            if (!File.Exists(dllPath))
            {
                return ModelExtract.Empty;
            }

            // Read off the file rather than out of a byte array: only the metadata block is needed,
            // and an array would be copied once more to become the immutable one the reader takes.
            // ReSharper disable once RedundantSuppressNullableWarningExpression
            using var pe = new PEReader(File.OpenRead(dllPath!));
            var reader = pe.GetMetadataReader();

            var decoder = new SignatureDecoder();
            var discovered = new List<Discovered>();
            var conflicts = ImmutableArray.CreateBuilder<string>();
            var generics = ImmutableArray.CreateBuilder<string>();
            var commandTypes = new List<TypeDefinition>();
            var capabilityTypes = new List<TypeDefinition>();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                if (!TryClassify(reader, type, decoder, out var kind, out var sourceName, out var conflict, out var generic))
                {
                    if (conflict is not null)
                    {
                        conflicts.Add($"'{reader.GetString(type.Name)}' carries {conflict}");
                    }
                    else if (generic is not null)
                    {
                        generics.Add($"'{WithoutArity(reader.GetString(type.Name))}' carries {generic}");
                    }
                    else if (HasAttribute(reader, type.GetCustomAttributes(), commandAttribute))
                    {
                        commandTypes.Add(type);
                    }
                    else if (HasAttribute(reader, type.GetCustomAttributes(), capabilityAttribute))
                    {
                        capabilityTypes.Add(type);
                    }

                    continue;
                }

                {
                    var simpleName = reader.GetString(type.Name);
                    var fullName = FullName(reader, type);
                    discovered.Add(
                        new(
                            type,
                            fullName,
                            $"{simpleName}QueryModel",
                            kind,
                            sourceName,
                            ObsoleteOf(reader, type.GetCustomAttributes(), decoder),
                            simpleName,
                            HasAttribute(reader, type.GetCustomAttributes(), sensitiveAttribute)));
                }
            }

            var modelByFullName = discovered.ToDictionary(_ => _.FullName, _ => _.ModelName, StringComparer.Ordinal);
            var discoveredByFullName = discovered.ToDictionary(_ => _.FullName, StringComparer.Ordinal);
            var enums = new Dictionary<string, EnumInfo>(StringComparer.Ordinal);

            var sources = ImmutableArray.CreateBuilder<SourceInfo>();
            foreach (var entry in discovered)
            {
                var properties = ReadProperties(reader, entry.Type, decoder, modelByFullName, enums, discoveredByFullName);
                sources.Add(
                    new(
                        entry.SourceName,
                        entry.ModelName,
                        entry.Kind,
                        new(properties),
                        NearestOptedInBase(reader, entry.Type, decoder, discoveredByFullName),
                        entry.Obsolete,
                        entry.ClrName,
                        IsSensitive: entry.IsSensitive));
            }

            var catalog = ReadCommands(reader, commandTypes, decoder, sources, discoveredByFullName, enums);
            var capabilities = ReadCapabilities(reader, capabilityTypes, decoder, sources, discoveredByFullName, catalog.Commands);
            var extract = new ModelExtract(
                null,
                new(DeriveKeys(WithoutInheritedMembers(sources))),
                new(enums.Values.ToImmutableArray()),
                new(conflicts.ToImmutable()),
                new(catalog.Commands),
                new(catalog.Results),
                new([.. catalog.Problems, .. capabilities.Problems]),
                new(generics.ToImmutable()),
                new(capabilities.Capabilities));
            return WithComments(extract, dllPath!, reader, decoder, discovered, commandTypes, capabilityTypes);
        }
        catch (Exception exception)
        {
            return new($"Failed to read model assembly '{dllPath}': {exception.Message}", new([]), new([]), new([]));
        }
    }

    /// <summary>
    /// Reads every <c>[Command]</c> class: its name, payload, target and result. A targeted command's
    /// key is bound to payload properties, and the capability member it earns is added to its target.
    /// Every way one is misdeclared is recorded as a problem rather than guessed past — the server
    /// refuses the same model at startup, and the two readers have to agree about what a command is.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>Schema</c>'s command catalog, which reads the same attribute over
    /// reflection. Run before <see cref="WithoutInheritedMembers"/>, so a capability is declared by its
    /// target and inherited by the target's derived models.
    /// </remarks>
    static (ImmutableArray<CommandInfo> Commands, ImmutableArray<ResultInfo> Results, ImmutableArray<CommandProblem> Problems) ReadCommands(
        MetadataReader reader,
        List<TypeDefinition> commandTypes,
        SignatureDecoder decoder,
        ImmutableArray<SourceInfo>.Builder sources,
        Dictionary<string, Discovered> discovered,
        Dictionary<string, EnumInfo> enums)
    {
        var problems = ImmutableArray.CreateBuilder<CommandProblem>();
        if (commandTypes.Count == 0)
        {
            return ([], [], problems.ToImmutable());
        }

        var definitions = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var handle in reader.TypeDefinitions)
        {
            var definition = reader.GetTypeDefinition(handle);
            definitions[FullName(reader, definition)] = definition;
        }

        var commands = new List<CommandInfo>();
        var results = new Dictionary<string, (string FullName, ResultInfo Info)>(StringComparer.Ordinal);

        // Ordered by name, so the capabilities a target gains land in the same order on every build.
        var ordered = commandTypes
            .Select(_ => (Type: _, Arguments: CommandArguments(reader, _, decoder)))
            .OrderBy(_ => _.Arguments.Name ?? reader.GetString(_.Type.Name), StringComparer.Ordinal)
            .ToList();
        foreach (var (type, arguments) in ordered)
        {
            var clrName = reader.GetString(type.Name);
            var name = arguments.Name ?? clrName;

            if (!IsConcrete(reader, type, decoder))
            {
                problems.Add(
                    new(
                        "SCRY017",
                        $"'{clrName}' carries [Command] but is not a concrete class with a public parameterless constructor. A command is bound into a new instance of its class on the server, so it has to be a class that can be created: not abstract, not generic, not a struct."));
                continue;
            }

            if (!CSharpIdentifier.IsValid(name))
            {
                problems.Add(
                    new(
                        "SCRY012",
                        $"The command name '{name}' on '{clrName}' cannot be written as a C# member name, so the facade method sending it cannot be generated. Set [Command(Name = \"...\")] to a plain identifier that is not a reserved keyword."));
                continue;
            }

            var before = problems.Count;
            var properties = ReadCommandProperties(reader, type, decoder, enums, clrName, problems);

            string? target = null;
            var keys = ImmutableArray<string>.Empty;
            SourceInfo? targetSource = null;
            if (arguments.Target is { } targetName)
            {
                if (!discovered.TryGetValue(targetName, out var entry) ||
                    entry.Kind != SourceKind.Entity)
                {
                    problems.Add(
                        new(
                            "SCRY009",
                            $"'{clrName}' targets '{SimpleName(targetName)}', which is not a [Queryable] entity. A targeted command acts on one row, read by its key through the entity's policies, so its target has to be an opted-in entity: a view, a POCO or a complex type has no key to read the row by."));
                    continue;
                }

                var byModel = ByModel(sources);
                var source = byModel[entry.ModelName];
                keys = BindKeys(clrName, source, Inherited(source, byModel), properties, problems);
                target = entry.SourceName;
                targetSource = source;
            }

            string? resultName = null;
            if (arguments.Result is { } resultType)
            {
                resultName = ReadResult(reader, resultType, clrName, definitions, decoder, enums, results, problems);
            }

            if (problems.Count > before)
            {
                continue;
            }

            if (targetSource is { } capabilityTarget &&
                !AddCapability(sources, capabilityTarget, name, clrName, problems))
            {
                continue;
            }

            commands.Add(
                new(
                    name,
                    clrName,
                    target,
                    new(keys),
                    new(properties),
                    resultName,
                    ObsoleteOf(reader, type.GetCustomAttributes(), decoder)));
        }

        return (
            [.. commands.OrderBy(_ => _.Name, StringComparer.Ordinal)],
            [.. results.Values.Select(_ => _.Info).OrderBy(_ => _.Name, StringComparer.Ordinal)],
            problems.ToImmutable());
    }

    /// <summary>
    /// Reads every <c>[Capability]</c> class: its name and target. A targeted one's two members are added
    /// to its target, as a command's are. Every way one is misdeclared is recorded as a problem — the
    /// server refuses the same model at startup.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>Schema.BuildCapabilities</c>. Run after the commands, whose names a
    /// capability may not take, and before <see cref="WithoutInheritedMembers"/>, as they are.
    /// </remarks>
    static (ImmutableArray<CapabilityInfo> Capabilities, ImmutableArray<CommandProblem> Problems) ReadCapabilities(
        MetadataReader reader,
        List<TypeDefinition> capabilityTypes,
        SignatureDecoder decoder,
        ImmutableArray<SourceInfo>.Builder sources,
        Dictionary<string, Discovered> discovered,
        ImmutableArray<CommandInfo> commands)
    {
        var problems = ImmutableArray.CreateBuilder<CommandProblem>();
        var capabilities = new List<CapabilityInfo>();
        var ordered = capabilityTypes
            .Select(_ => (Type: _, Arguments: CapabilityArguments(reader, _, decoder)))
            .OrderBy(_ => _.Arguments.Name ?? reader.GetString(_.Type.Name), StringComparer.Ordinal)
            .ToList();
        foreach (var (type, arguments) in ordered)
        {
            var clrName = reader.GetString(type.Name);
            var name = arguments.Name ?? clrName;
            if (!CSharpIdentifier.IsValid(name))
            {
                problems.Add(
                    new(
                        "SCRY021",
                        $"The capability name '{name}' on '{clrName}' cannot be written as a C# member name, so the facade's 'Can' and 'WhyNot' properties cannot be generated. Set [Capability(Name = \"...\")] to a plain identifier that is not a reserved keyword."));
                continue;
            }

            var command = commands.FirstOrDefault(_ => _.Name == name);
            if (command.Name is not null)
            {
                problems.Add(
                    new(
                        "SCRY011",
                        $"The capability '{clrName}' and the command '{command.ClrName}' are both named '{name}'. A capability and a command share one set of names — each adds 'Can{name}' and 'WhyNot{name}' to the facade — so set a distinct Name on one of them."));
                continue;
            }

            var claimed = capabilities.FirstOrDefault(_ => _.Name == name);
            if (claimed.Name is not null)
            {
                problems.Add(
                    new(
                        "SCRY011",
                        $"Two capabilities are named '{name}': '{claimed.ClrName}' and '{clrName}'. Set a distinct [Capability(Name = \"...\")] on one of them."));
                continue;
            }

            string? target = null;
            if (arguments.Target is { } targetName)
            {
                if (!discovered.TryGetValue(targetName, out var entry) ||
                    entry.Kind != SourceKind.Entity)
                {
                    problems.Add(
                        new(
                            "SCRY020",
                            $"'{clrName}' is a capability decided for '{SimpleName(targetName)}', which is not a [Queryable] entity. A targeted capability is decided row by row, as a targeted command is, so its target has to be an opted-in entity."));
                    continue;
                }

                var source = ByModel(sources)[entry.ModelName];
                if (!AddCapability(sources, source, name, clrName, problems, "capability"))
                {
                    continue;
                }

                target = entry.SourceName;
            }

            capabilities.Add(new(name, clrName, target, ObsoleteOf(reader, type.GetCustomAttributes(), decoder)));
        }

        return ([.. capabilities.OrderBy(_ => _.Name, StringComparer.Ordinal)], problems.ToImmutable());
    }

    /// <summary>
    /// The <c>[Capability]</c> attribute's arguments: the name override and the target's full name. Any the
    /// attribute does not carry — or a blob that cannot be read — is null.
    /// </summary>
    static (string? Name, string? Target) CapabilityArguments(MetadataReader reader, TypeDefinition type, SignatureDecoder decoder)
    {
        foreach (var handle in type.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != capabilityAttribute)
            {
                continue;
            }

            try
            {
                var value = attribute.DecodeValue(decoder);
                string? target = null;
                if (value.FixedArguments is [{Value: SerializedTypeDecoded {FullName: { } targetName}}])
                {
                    target = targetName;
                }

                string? name = null;
                foreach (var argument in value.NamedArguments)
                {
                    if (argument is {Name: "Name", Value: string configured} &&
                        !string.IsNullOrWhiteSpace(configured))
                    {
                        name = configured;
                    }
                }

                return (name, target);
            }
            catch (BadImageFormatException)
            {
            }
        }

        return (null, null);
    }

    static Dictionary<string, SourceInfo> ByModel(ImmutableArray<SourceInfo>.Builder sources)
    {
        var byModel = new Dictionary<string, SourceInfo>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            byModel[source.ModelName] = source;
        }

        return byModel;
    }

    /// <summary>
    /// The <c>[Command]</c> attribute's arguments: the name override, the target's full name, and the
    /// result's. Any the attribute does not carry — or a blob that cannot be read — is null.
    /// </summary>
    static (string? Name, string? Target, string? Result) CommandArguments(MetadataReader reader, TypeDefinition type, SignatureDecoder decoder)
    {
        foreach (var handle in type.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != commandAttribute)
            {
                continue;
            }

            try
            {
                var value = attribute.DecodeValue(decoder);
                string? target = null;
                if (value.FixedArguments is [{Value: SerializedTypeDecoded {FullName: { } targetName}}])
                {
                    target = targetName;
                }

                string? name = null;
                string? result = null;
                foreach (var argument in value.NamedArguments)
                {
                    if (argument is {Name: "Name", Value: string configured} &&
                        !string.IsNullOrWhiteSpace(configured))
                    {
                        name = configured;
                    }
                    else if (argument is {Name: "Result", Value: SerializedTypeDecoded {FullName: { } resultName}})
                    {
                        result = resultName;
                    }
                }

                return (name, target, result);
            }
            catch (BadImageFormatException)
            {
            }
        }

        return (null, null, null);
    }

    // A class the server can create: not an interface, not abstract (a static class is both abstract and
    // sealed), not generic, not a value type, and carrying a public constructor that takes nothing.
    static bool IsConcrete(MetadataReader reader, TypeDefinition type, SignatureDecoder decoder)
    {
        if ((type.Attributes & (TypeAttributes.Interface | TypeAttributes.Abstract)) != 0 ||
            type.GetGenericParameters().Count > 0 ||
            TypeName(reader, type.BaseType) is "System.ValueType" or "System.Enum")
        {
            return false;
        }

        foreach (var handle in type.GetMethods())
        {
            var method = reader.GetMethodDefinition(handle);
            if (reader.GetString(method.Name) == ".ctor" &&
                (method.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
                (method.Attributes & MethodAttributes.Static) == 0 &&
                method.DecodeSignature(decoder, []).ParameterTypes.Length == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A command's payload: its public readable and writable instance properties, and those of every
    /// base in this assembly, less any marked <c>[CommandIgnore]</c>. Base-most first, a name declared
    /// more than once being one property described by its nearest declaration, as reflection reads it.
    /// </summary>
    static ImmutableArray<PropertyInfo> ReadCommandProperties(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        Dictionary<string, EnumInfo> enums,
        string clrName,
        ImmutableArray<CommandProblem>.Builder problems)
    {
        var properties = ImmutableArray.CreateBuilder<PropertyInfo>();
        // Read as the server binds a payload: a property it can both read and set. One it cannot leaves
        // its name to a base's declaration, as reflection's set of public properties does.
        var chain = PropertiesAlongTheChain(
            reader,
            type,
            decoder,
            _ => HasPublicInstanceGetter(reader, _) && HasPublicInstanceSetter(reader, _));
        foreach (var (property, attributes, arguments, declaring) in chain)
        {
            if (HasAttribute(reader, attributes, commandIgnoreAttribute))
            {
                continue;
            }

            var signature = property.DecodeSignature(decoder, arguments);
            if (signature.ParameterTypes.Length > 0)
            {
                continue;
            }

            var name = reader.GetString(property.Name);
            if (HasAttribute(reader, attributes, queryIgnoreAttribute))
            {
                problems.Add(
                    new(
                        "SCRY013",
                        $"'{clrName}.{name}' carries [QueryIgnore], which hides a member from queries and means nothing on a command. Use [CommandIgnore] to keep a property out of the payload."));
                continue;
            }

            var isFile = signature.ReturnType is NamedDecoded {IsDefinition: false, FullName: fileType};
            var limits = FileOf(reader, attributes, decoder);
            if (CommandFileRules.Problem(isFile, limits?.MaxBytes, limits?.ContentTypes ?? default) is { } problem)
            {
                problems.Add(new("SCRY022", $"'{clrName}.{name}' {problem}"));
                continue;
            }

            if (isFile)
            {
                properties.Add(
                    new(name, "global::Scry.ScryUpload", NeedsNullDefault: true)
                    {
                        Obsolete = ObsoleteOf(reader, attributes, decoder),
                        NullableReference = IsAnnotatedNullable(reader, declaring, attributes, decoder),
                        File = limits
                    });
                continue;
            }

            if (ClassifyValue(reader, signature.ReturnType, enums) is not { } classified)
            {
                problems.Add(
                    new(
                        "SCRY014",
                        $"'{clrName}.{name}' is not a type a command can carry. A payload property is a scalar, an enum declared in the model, a byte[], a nullable of those, a list of them, or one ScryFile; anything the server fills itself belongs behind [CommandIgnore]."));
                continue;
            }

            properties.Add(
                classified with
                {
                    Name = name,
                    Obsolete = ObsoleteOf(reader, attributes, decoder),
                    NullableReference = classified.NeedsNullDefault && IsAnnotatedNullable(reader, declaring, attributes, decoder)
                });
        }

        return properties.ToImmutable();
    }

    // What a property's [CommandFile] says, or null where it carries none. An attribute that cannot be
    // read is one taking no bytes, which is then refused as such and never guessed at.
    static FileLimits? FileOf(
        MetadataReader reader,
        IEnumerable<CustomAttributeHandle> attributes,
        SignatureDecoder decoder)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != commandFileAttribute)
            {
                continue;
            }

            try
            {
                if (attribute.DecodeValue(decoder).FixedArguments is [{Value: long maxBytes}, var given])
                {
                    var contentTypes = given.Value is ImmutableArray<CustomAttributeTypedArgument<DecodedType>> values
                        ? values.Select(_ => _.Value as string ?? "").ToImmutableArray()
                        : [];
                    return new(maxBytes, new(contentTypes));
                }
            }
            catch (BadImageFormatException)
            {
            }

            return new(0, new([]));
        }

        return null;
    }

    // Every property of the type and of its bases in this assembly, base-most first, as a class lays its
    // inherited members out — the server reads inherited members by reflection. A name declared more than
    // once along the chain is one property, described by its nearest declaration that the caller reads
    // at all. Each comes with the attributes of every declaration it overrides (AlongOverrides), and with
    // the type arguments its declaring level is read with, which a generic base's signatures need.
    //
    // Only a declaration the caller reads claims its name. Reflection on the server returns public
    // instance properties alone, so a protected or static 'new' never reaches it, and the base's public
    // declaration of the name is what it describes; one that claimed the name here only to be dropped
    // would hide that declaration from the client and from nothing else.
    //
    // Given the opted-in types, members are collected only up to the first base that opted in: that base
    // is the generated model's own base, whose members the model inherits rather than declares again.
    // Its declarations are still read for what an override below it inherits.
    static List<ChainProperty> PropertiesAlongTheChain(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        Func<PropertyDefinition, bool> reads,
        Dictionary<string, Discovered>? optedIn = null)
    {
        var chain = Chain(reader, type, decoder).ToList();
        var collecting = chain
            .TakeWhile((level, index) => index == 0 || optedIn is null || !optedIn.ContainsKey(FullName(reader, level.Type)))
            .Count();

        var levels = new List<List<ChainProperty>>();
        var described = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < collecting; index++)
        {
            var collected = new List<ChainProperty>();
            foreach (var handle in chain[index].Type.GetProperties())
            {
                var property = reader.GetPropertyDefinition(handle);
                if (!reads(property))
                {
                    continue;
                }

                var name = reader.GetString(property.Name);

                // A nearer declaration of the name already describes it, whether it overrides this one
                // or hides it.
                if (!described.Add(name))
                {
                    continue;
                }

                collected.Add(new(property, AlongOverrides(reader, chain, index, property, name), chain[index].Arguments, chain[index].Type));
            }

            levels.Add(collected);
        }

        levels.Reverse();
        return levels.SelectMany(_ => _).ToList();
    }

    // What reflection returns for a type's public instance properties: one with any public accessor
    // that is not static. The server reads a query model's members off exactly that set, so the same
    // declaration claims a name on both sides, whatever each then drops it for.
    static bool IsPublicInstance(MetadataReader reader, PropertyDefinition property)
    {
        var accessors = property.GetAccessors();
        return IsPublicInstance(reader, accessors.Getter) ||
               IsPublicInstance(reader, accessors.Setter);
    }

    static bool IsPublicInstance(MetadataReader reader, MethodDefinitionHandle accessor)
    {
        if (accessor.IsNil)
        {
            return false;
        }

        var attributes = reader.GetMethodDefinition(accessor).Attributes;
        return (attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
               (attributes & MethodAttributes.Static) == 0;
    }

    // The attributes of a declaration and of every declaration it overrides further up the chain, nearest
    // first: reflection's inherit walk reads an overridden property's attributes along exactly that, and
    // the server reads them by it. It ends at a declaration that overrides nothing, so a member hiding
    // another with 'new' carries none of what it hides.
    static List<CustomAttributeHandle> AlongOverrides(
        MetadataReader reader,
        List<Level> chain,
        int index,
        PropertyDefinition property,
        string name)
    {
        var attributes = property.GetCustomAttributes().ToList();
        var current = property;
        for (var above = index + 1; above < chain.Count && Overrides(reader, current); above++)
        {
            if (DeclaredProperty(reader, chain[above].Type, name) is not { } overridden)
            {
                continue;
            }

            attributes.AddRange(overridden.GetCustomAttributes());
            current = overridden;
        }

        return attributes;
    }

    // Whether a property overrides one a base declares: its accessor virtual, and taking over a slot the
    // base made rather than starting one of its own. Mirrors Schema.Overridden, as reflection reads it.
    static bool Overrides(MetadataReader reader, PropertyDefinition property)
    {
        var accessors = property.GetAccessors();
        var accessor = accessors.Getter.IsNil ? accessors.Setter : accessors.Getter;
        if (accessor.IsNil)
        {
            return false;
        }

        var attributes = reader.GetMethodDefinition(accessor).Attributes;
        return (attributes & MethodAttributes.Virtual) != 0 &&
               (attributes & MethodAttributes.VtableLayoutMask) != MethodAttributes.NewSlot;
    }

    static PropertyDefinition? DeclaredProperty(MetadataReader reader, TypeDefinition type, string name)
    {
        foreach (var handle in type.GetProperties())
        {
            var property = reader.GetPropertyDefinition(handle);
            if (reader.GetString(property.Name) == name)
            {
                return property;
            }
        }

        return null;
    }

    /// <summary>
    /// The type and its bases in this assembly, nearest first, each with the type arguments it is read
    /// with: none for the type itself, and for a generic base the ones the level below supplied, so
    /// <c>Order : Entity&lt;int&gt;</c> reads <c>Entity</c>'s <c>TKey</c> as <c>int</c>.
    /// </summary>
    /// <remarks>
    /// Ends at a base outside this assembly, generic or not, which cannot be read here. The server
    /// refuses a member inherited from one, so the walk ending is what keeps the two aligned.
    /// </remarks>
    static IEnumerable<Level> Chain(MetadataReader reader, TypeDefinition type, SignatureDecoder decoder)
    {
        var level = new Level(type, []);
        while (true)
        {
            yield return level;

            var baseType = level.Type.BaseType;
            if (baseType.IsNil)
            {
                yield break;
            }

            if (baseType.Kind == HandleKind.TypeDefinition)
            {
                level = new(reader.GetTypeDefinition((TypeDefinitionHandle) baseType), []);
                continue;
            }

            // A generic base is a specification, decoded in the context of the level below: a base that
            // passes its own parameter on (AuditableEntity<TKey> : Entity<TKey>) passes on the argument
            // it was given. Only an instantiation of one of the model's own types is followed.
            if (baseType.Kind == HandleKind.TypeSpecification &&
                reader.GetTypeSpecification((TypeSpecificationHandle) baseType).DecodeSignature(decoder, level.Arguments) is InstanceDecoded instance)
            {
                level = new(reader.GetTypeDefinition(instance.Definition), instance.Arguments);
                continue;
            }

            yield break;
        }
    }

    /// <summary>
    /// How a command or result property is spelled in generated code, or null for a type neither can
    /// carry: a scalar, an enum from this assembly, a byte[], a nullable of those, or a list of them.
    /// Spelled exactly as the same value would be on a query model, which is what keeps the server's
    /// description of it identical.
    /// </summary>
    static PropertyInfo? ClassifyValue(MetadataReader reader, DecodedType type, Dictionary<string, EnumInfo> enums)
    {
        if (Classify(reader, type, noModels, enums, collectionOptIn: false) is {IsNavigation: false, IsCollection: false} scalar)
        {
            return scalar;
        }

        if (type is CollectionDecoded collection &&
            Classify(reader, collection.Element, noModels, enums, collectionOptIn: false) is {IsNavigation: false, IsCollection: false} element)
        {
            return new("", $"global::System.Collections.Generic.IReadOnlyList<{element.TypeDisplay}>", NeedsNullDefault: true);
        }

        return null;
    }

    static Dictionary<string, string> noModels = new(StringComparer.Ordinal);

    /// <summary>
    /// The payload properties carrying the target's key, in the target's key order: for each key member,
    /// the one property named like it or prefixed with the target's type name, typed as it is.
    /// </summary>
    static ImmutableArray<string> BindKeys(
        string clrName,
        SourceInfo target,
        List<PropertyInfo> targetMembers,
        ImmutableArray<PropertyInfo> properties,
        ImmutableArray<CommandProblem>.Builder problems)
    {
        var keys = Keys(target, targetMembers);
        if (keys.Length == 0)
        {
            problems.Add(
                new(
                    "SCRY010",
                    $"'{clrName}' targets '{target.ClrName}', which has no derivable key. A targeted command names its row by key: mark the key member(s) with [Key], or name a member 'Id' or '{target.ClrName}Id'."));
            return [];
        }

        var bound = ImmutableArray.CreateBuilder<string>();
        foreach (var key in keys)
        {
            var member = targetMembers.First(_ => _.Name == key);
            var prefixed = $"{target.ClrName}{key}";
            var candidates = properties
                .Where(_ => _.Name == key || _.Name == prefixed)
                .ToList();
            if (candidates.Count > 1)
            {
                problems.Add(
                    new(
                        "SCRY010",
                        $"'{clrName}' carries both '{key}' and '{prefixed}', so which one is the key of '{target.ClrName}' is ambiguous. Keep one, or mark the other [CommandIgnore]."));
                continue;
            }

            if (candidates is not [var candidate] ||
                candidate.TypeDisplay != member.TypeDisplay)
            {
                problems.Add(
                    new(
                        "SCRY010",
                        $"'{clrName}' targets '{target.ClrName}', keyed by '{key}', but carries no '{member.TypeDisplay}' property named '{key}' or '{prefixed}'. A targeted command carries its row's key, named after the key member or prefixed with the entity's name, and typed as the key is."));
                continue;
            }

            bound.Add(candidate.Name);
        }

        return bound.ToImmutable();
    }

    /// <summary>
    /// Reads the class a command answers with, or records why it cannot be one, returning the name it is
    /// emitted as. A class several commands share is read once.
    /// </summary>
    static string? ReadResult(
        MetadataReader reader,
        string resultFullName,
        string clrName,
        Dictionary<string, TypeDefinition> definitions,
        SignatureDecoder decoder,
        Dictionary<string, EnumInfo> enums,
        Dictionary<string, (string FullName, ResultInfo Info)> results,
        ImmutableArray<CommandProblem>.Builder problems)
    {
        if (!definitions.TryGetValue(resultFullName, out var type))
        {
            problems.Add(
                new(
                    "SCRY015",
                    $"'{clrName}' answers with '{SimpleName(resultFullName)}', which is not declared in the model assembly. A client is generated from that assembly alone, so a result class has to be declared there too."));
            return null;
        }

        // Generic, whether the command named it open or with arguments: a result is emitted once, as a
        // class of its own name, and a generic class has no one shape that class could take. The server
        // refuses the same result.
        if (type.GetGenericParameters().Count > 0)
        {
            problems.Add(
                new(
                    "SCRY015",
                    $"'{clrName}' answers with '{WithoutArity(reader.GetString(type.Name))}', which is generic. A result is emitted as one class of its own name, which a generic class has no single shape for. Answer with a class that is not generic: one deriving from the generic one, with its arguments filled in, keeps its members."));
            return null;
        }

        var name = reader.GetString(type.Name);
        if (results.TryGetValue(name, out var existing))
        {
            if (existing.FullName == resultFullName)
            {
                return name;
            }

            problems.Add(
                new(
                    "SCRY011",
                    $"Two result classes are named '{name}'. Every result class is emitted into Scry.Generated by its simple name, so each needs a name of its own."));
            return null;
        }

        var properties = ImmutableArray.CreateBuilder<PropertyInfo>();
        var valid = true;
        // Read as the server describes a result: the properties it can read.
        foreach (var (property, attributes, arguments, declaring) in PropertiesAlongTheChain(reader, type, decoder, _ => HasPublicInstanceGetter(reader, _)))
        {
            var signature = property.DecodeSignature(decoder, arguments);
            if (signature.ParameterTypes.Length > 0)
            {
                continue;
            }

            var propertyName = reader.GetString(property.Name);
            if (ClassifyValue(reader, signature.ReturnType, enums) is not { } classified)
            {
                problems.Add(
                    new(
                        "SCRY015",
                        $"'{clrName}' answers with '{name}', whose property '{propertyName}' is not a type a result can carry. A result property is a scalar, an enum declared in the model, a byte[], a nullable of those, or a list of them."));
                valid = false;
                continue;
            }

            properties.Add(
                classified with
                {
                    Name = propertyName,
                    Obsolete = ObsoleteOf(reader, attributes, decoder),
                    NullableReference = classified.NeedsNullDefault && IsAnnotatedNullable(reader, declaring, attributes, decoder)
                });
        }

        if (!valid)
        {
            return null;
        }

        results[name] = (resultFullName, new(name, new(properties.ToImmutable())));
        return name;
    }

    /// <summary>
    /// Adds <c>Can{Command}</c> and <c>WhyNot{Command}</c> to the target's declared members, or records
    /// why they cannot be added: a member of either name on the target, a base of it, or a model deriving
    /// from it.
    /// </summary>
    static bool AddCapability(
        ImmutableArray<SourceInfo>.Builder sources,
        SourceInfo target,
        string command,
        string clrName,
        ImmutableArray<CommandProblem>.Builder problems,
        string kind = "command")
    {
        // A refusal reads as a string that is null where the command is allowed, and is spelled with the
        // '?' a reference type's display otherwise leaves out: the generated member is nullable, and the
        // server describes it the same way.
        PropertyInfo[] added =
        [
            new($"Can{command}", "bool", NeedsNullDefault: false, Capability: command),
            new($"WhyNot{command}", "string?", NeedsNullDefault: false, Capability: command)
        ];
        var byModel = ByModel(sources);
        var current = byModel[target.ModelName];
        foreach (var member in added)
        {
            var collides = Inherited(current, byModel).Any(_ => _.Name == member.Name) ||
                           sources.Any(_ => _.ModelName != target.ModelName &&
                                            DerivesFrom(_, target.ModelName, byModel) &&
                                            _.Properties.Any(property => property.Name == member.Name));
            if (collides)
            {
                problems.Add(
                    new(
                        "SCRY016",
                        $"'{clrName}' would add '{member.Name}' to '{target.ClrName}', which already has a member of that name. Rename the member, or give the {kind} a different Name."));
                return false;
            }
        }

        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i].ModelName != target.ModelName)
            {
                continue;
            }

            sources[i] = current with
            {
                Properties = [with(current.Properties.Array.AddRange(added))]
            };
            break;
        }

        return true;
    }

    static bool DerivesFrom(SourceInfo source, string model, Dictionary<string, SourceInfo> byModel)
    {
        var current = source;
        while (current.BaseModelName is { } baseName &&
               byModel.TryGetValue(baseName, out var baseSource))
        {
            if (baseName == model)
            {
                return true;
            }

            current = baseSource;
        }

        return false;
    }

    static string SimpleName(string fullName)
    {
        var dot = fullName.LastIndexOf('.');
        if (dot < 0)
        {
            return fullName;
        }

        return fullName[(dot + 1)..];
    }

    static bool HasPublicInstanceSetter(MetadataReader reader, PropertyDefinition property) =>
        IsPublicInstance(reader, property.GetAccessors().Setter);

    /// <summary>
    /// Fills in <see cref="SourceInfo.Keys"/> for every model carrying an attachment. An attachment is
    /// fetched by the row's key, so the key has to be nameable on the client — but fluent
    /// configuration is invisible here (the assembly is read, never run), so the key is derived by
    /// EF's own conventions and the server verifies the answer against the real model at startup.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>Schema.DeriveKeys</c>, which repeats this over reflection. A
    /// disagreement is not a compile error on either side: it is a client that names one key and a
    /// server that expects another.
    /// </remarks>
    static ImmutableArray<SourceInfo> DeriveKeys(ImmutableArray<SourceInfo>.Builder sources)
    {
        var byModel = new Dictionary<string, SourceInfo>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            byModel[source.ModelName] = source;
        }

        var result = ImmutableArray.CreateBuilder<SourceInfo>(sources.Count);
        foreach (var source in sources)
        {
            var members = Inherited(source, byModel);
            if (!members.Any(_ => _.IsAttachment))
            {
                result.Add(source);
                continue;
            }

            result.Add(source with
            {
                Keys = [with(Keys(source, members))]
            });
        }

        return result.ToImmutable();
    }

    // A member of the row's key is a scalar the client can name and read: an attachment is neither, and
    // a navigation or collection is not a value. Nor is a capability, which the server computes rather
    // than stores. [Key] wins where it is written, since it is the only one of the three that was
    // stated rather than inferred.
    static ImmutableArray<string> Keys(SourceInfo source, List<PropertyInfo> members)
    {
        var candidates = members
            .Where(_ => _ is {IsNavigation: false, IsCollection: false, IsAttachment: false, Capability: null})
            .ToList();

        // Distinct, because a command's target is read before inherited members are folded away: an
        // override of a base's [Key] is then two declarations of one key, where the server has one.
        var declared = candidates
            .Where(_ => _.IsKey)
            .Select(_ => _.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(_ => _, StringComparer.Ordinal)
            .ToImmutableArray();
        if (declared.Length > 0)
        {
            return declared;
        }

        foreach (var convention in new[] {"Id", $"{source.ClrName}Id"})
        {
            if (candidates.Any(_ => string.Equals(_.Name, convention, StringComparison.Ordinal)))
            {
                return [convention];
            }
        }

        // No key derivable. Reported as SCRY007 by the generator, which is where a diagnostic has a
        // model name to attribute it to.
        return [];
    }

    // The members a model exposes, its inherited ones included — the same base-first walk the emitted
    // default projection makes, since a key declared on a base is still the derived row's key.
    static List<PropertyInfo> Inherited(SourceInfo source, Dictionary<string, SourceInfo> byModel)
    {
        var members = new List<PropertyInfo>();
        if (source.BaseModelName is { } baseName &&
            byModel.TryGetValue(baseName, out var baseSource))
        {
            members.AddRange(Inherited(baseSource, byModel));
        }

        members.AddRange(source.Properties);
        return members;
    }

    // Walks up the base chain to the first type that was itself opted in, skipping any that were not —
    // so leaving a base out hides it without hiding its descendants. A generic base is walked through
    // like any other: it cannot opt in, but what it derives from can. Must stay in lockstep with
    // Schema's own base-linking, which does the same walk over reflection.
    static string? NearestOptedInBase(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        Dictionary<string, Discovered> discovered)
    {
        foreach (var level in Chain(reader, type, decoder).Skip(1))
        {
            if (discovered.TryGetValue(FullName(reader, level.Type), out var match))
            {
                return match.ModelName;
            }
        }

        return null;
    }

    static ImmutableArray<PropertyInfo> ReadProperties(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        Dictionary<string, string> modelByFullName,
        Dictionary<string, EnumInfo> enums,
        Dictionary<string, Discovered> discovered)
    {
        var properties = ImmutableArray.CreateBuilder<PropertyInfo>();
        // Read as the server reads a query model's members: off the public instance properties, which
        // a declaration with a public setter alone belongs to, then dropping any without a public getter.
        // Both sides have the same declaration claim a name, so both hide the same members.
        foreach (var (property, attributes, arguments, _) in PropertiesAlongTheChain(reader, type, decoder, _ => IsPublicInstance(reader, _), discovered))
        {
            if (!HasPublicInstanceGetter(reader, property) ||
                HasAttribute(reader, attributes, queryIgnoreAttribute))
            {
                continue;
            }

            var signature = property.DecodeSignature(decoder, arguments);

            // An indexer is a property with parameters, which no query names; reflection leaves it
            // out on the server too.
            if (signature.ParameterTypes.Length > 0)
            {
                continue;
            }

            var collectionOptIn = HasAttribute(reader, attributes, queryableCollectionAttribute);
            var attachment = HasAttribute(reader, attributes, attachmentAttribute);
            var classified = Classify(reader, signature.ReturnType, modelByFullName, enums, collectionOptIn);

            // An attachment whose type is not one Classify recognizes is still carried, with the empty
            // display standing for "not a byte[]". Dropping it silently would leave the misapplied
            // attribute to be discovered at server startup instead of at the build that wrote it.
            if (classified is null && !attachment)
            {
                continue;
            }

            // An attachment is emitted as its handle, which no mask hides: the server refuses the two
            // together.
            var masked = !attachment &&
                         (HasAttribute(reader, attributes, maskedAttribute) ||
                          HasAttribute(reader, attributes, maskedWithPolicyAttribute));
            var info = classified ?? new("", "", NeedsNullDefault: false);
            if (masked)
            {
                info = Masked(info);
            }

            properties.Add(
                info with
                {
                    Name = reader.GetString(property.Name),
                    Obsolete = ObsoleteOf(reader, attributes, decoder),
                    IsAttachment = attachment,
                    ContentType = attachment ? ContentTypeOf(reader, attributes, decoder) : null,
                    HasBinaryTransfer = HasAttribute(reader, attributes, binaryTransferAttribute),
                    IsKey = HasAttribute(reader, attributes, keyAttribute),
                    IsSensitive = HasAttribute(reader, attributes, sensitiveAttribute),
                    IsMasked = masked
                });
        }

        return properties.ToImmutable();
    }

    // A [Masked] member reads as null wherever its policy hides it, so it is generated as its nullable,
    // however the model declares it. A navigation always is, and a collection reads as empty instead.
    //
    // For a value type the nullable is another type, needed to hold the null, so it is the display and
    // is in the stamp. Mirrors Schema.DescribeShape. A string or byte[] holds a null already, and only
    // the annotation on the generated member is missing. That is kept out of the display, so marking
    // one leaves the stamp of every deployed client as it was; the description says it is masked
    // beside the display (ScryMemberInfo.IsMasked).
    static PropertyInfo Masked(PropertyInfo info)
    {
        if (info.IsNavigation ||
            info.IsCollection ||
            info.TypeDisplay[^1] == '?')
        {
            return info;
        }

        if (info.NeedsNullDefault)
        {
            return info with
            {
                NullableReference = true
            };
        }

        return info with
        {
            TypeDisplay = info.TypeDisplay + "?"
        };
    }

    // A member an opted-in base already declares is the base model's, inherited by the derived model
    // rather than declared again: an override is two declarations in metadata and one member in
    // reflection, and the server describes it on the base alone (Schema.Declared). Declaring it again
    // would also hide the inherited member, which the consumer's build warns about.
    //
    // That holds only while the two declare one type. A 'new' member of another type is a different
    // member under the same name, which the derived model could carry only by hiding the inherited one
    // — and then the server, reading the derived type, would answer with a value the client reads as
    // the base's. The model is refused instead, as the server refuses it at startup.
    static ImmutableArray<SourceInfo>.Builder WithoutInheritedMembers(ImmutableArray<SourceInfo>.Builder sources)
    {
        var byModel = new Dictionary<string, SourceInfo>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            byModel[source.ModelName] = source;
        }

        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (source.BaseModelName is not { } baseName ||
                !byModel.TryGetValue(baseName, out var baseSource))
            {
                continue;
            }

            var inherited = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
            foreach (var member in Inherited(baseSource, byModel))
            {
                inherited[member.Name] = member;
            }

            foreach (var property in source.Properties)
            {
                if (inherited.TryGetValue(property.Name, out var hidden) &&
                    ModelStamp.Display(property) != ModelStamp.Display(hidden))
                {
                    throw new InvalidOperationException(
                        $"'{source.ClrName}.{property.Name}' hides '{DeclaringModel(baseSource, property.Name, byModel).ClrName}.{property.Name}' with another type: '{ModelStamp.Display(property)}' where the hidden member is '{ModelStamp.Display(hidden)}'. A derived query model inherits its base's members, so a member it hides is read as the base's. Give it the type it hides, or rename it.");
                }
            }

            sources[i] = source with
            {
                Properties = [with(source.Properties.Where(_ => !inherited.ContainsKey(_.Name)).ToImmutableArray())]
            };
        }

        return sources;
    }

    // The nearest opted-in base declaring a member of the name: the one the derived model inherits it from.
    static SourceInfo DeclaringModel(SourceInfo baseSource, string name, Dictionary<string, SourceInfo> byModel)
    {
        var current = baseSource;
        while (current.Properties.All(_ => _.Name != name) &&
               current.BaseModelName is { } baseName &&
               byModel.TryGetValue(baseName, out var above))
        {
            current = above;
        }

        return current;
    }

    static PropertyInfo? Classify(
        MetadataReader reader,
        DecodedType type,
        Dictionary<string, string> modelByFullName,
        Dictionary<string, EnumInfo> enums,
        bool collectionOptIn)
    {
        var nullable = false;
        if (type is NullableDecoded outer)
        {
            nullable = true;
            type = outer.Inner;
        }

        switch (type)
        {
            case PrimitiveDecoded primitive
                when PrimitiveKeyword(primitive.Code) is { } keyword:
                if (keyword == "string")
                {
                    return new("", "string", NeedsNullDefault: true);
                }

                return new("", nullable ? $"{keyword}?" : keyword, NeedsNullDefault: false);

            case NamedDecoded named
                when ScalarKeyword(named.FullName) is { } scalar:
                if (scalar == "string")
                {
                    return new("", "string", NeedsNullDefault: true);
                }

                return new("", nullable ? $"{scalar}?" : scalar, NeedsNullDefault: false);

            // The only array shape Scry exposes. Like string it is a reference type, so a
            // non-nullable byte[] needs ' = null!;'. Mirrors Schema.ScalarDisplay's "System.Byte[]".
            case BytesDecoded:
                return new("", "byte[]", NeedsNullDefault: true);

            case NamedDecoded {IsDefinition: true} definition
                when IsEnum(reader, (TypeDefinitionHandle) definition.Handle):
                var enumName = CollectEnum(reader, (TypeDefinitionHandle) definition.Handle, enums);
                return new("", nullable ? $"{enumName}?" : enumName, NeedsNullDefault: false);

            // An enum of the base class library, which every client already has: spelled as the BCL
            // type and never collected, so ScryEnums.g.cs does not declare it again. Only a reference
            // qualifies — a model declaring its own type of the same name is a definition, and is the
            // model's enum above. Mirrors Schema.BclEnumDisplay.
            case NamedDecoded {IsDefinition: false} reference
                when BclEnums.Display(reference.FullName) is { } bclEnum:
                return new("", nullable ? $"{bclEnum}?" : bclEnum, NeedsNullDefault: false);

            // A NodaTime type, which a client takes from NodaTime's own package. Only a reference into
            // that assembly qualifies. Mirrors Schema.IsScalar and Schema.ScalarDisplay.
            case NamedDecoded {IsDefinition: false} reference
                when NodaDisplay(reader, reference) is { } noda:
                return new("", nullable ? $"{noda}?" : noda, NeedsNullDefault: false);

            case NamedDecoded navigation
                when modelByFullName.TryGetValue(navigation.FullName, out var modelName):
                // Reference navigation to another queryable type: nullable, no initializer.
                return new("", $"{modelName}?", NeedsNullDefault: false, IsNavigation: true);

            // A collection navigation, exposed only when the member opted in and its element is itself
            // a queryable type. Emitted as a read-only list: it is aggregated, never assigned.
            // Mirrors Schema.DescribeMember, which the schema stamp requires to be identical.
            case CollectionDecoded {Element: NamedDecoded element}
                when collectionOptIn && modelByFullName.TryGetValue(element.FullName, out var elementModel):
                return new(
                    "",
                    $"global::System.Collections.Generic.IReadOnlyList<{elementModel}>",
                    NeedsNullDefault: true,
                    IsCollection: true);

            // A collection of values — an EF primitive collection. The element is classified as if it
            // were a member's own type, which is what keeps its spelling (and any enum it reaches)
            // identical to the scalar case, as Schema.ScalarShape does on the reflection side.
            case CollectionDecoded collection
                when collectionOptIn &&
                     Classify(reader, collection.Element, modelByFullName, enums, collectionOptIn: false) is
                         {IsNavigation: false, IsCollection: false} scalarElement:
                return new(
                    "",
                    $"global::System.Collections.Generic.IReadOnlyList<{scalarElement.TypeDisplay}>",
                    NeedsNullDefault: true,
                    IsCollection: true);

            default:
                return null;
        }
    }

    static string CollectEnum(MetadataReader reader, TypeDefinitionHandle handle, Dictionary<string, EnumInfo> enums)
    {
        var definition = reader.GetTypeDefinition(handle);
        var name = reader.GetString(definition.Name);
        var fullName = NestedName(reader, definition);
        if (enums.TryGetValue(name, out var existing))
        {
            // The generated enums share one namespace, so two of the model's with one simple name
            // would be emitted as one, and one of them would carry the other's values. The server
            // refuses the same model at startup.
            if (existing.FullName != fullName)
            {
                throw new InvalidOperationException($"The enums '{existing.FullName}' and '{fullName}' are both reachable from the queryable surface and share the name '{name}'. Rename one.");
            }

            return name;
        }

        // Each member's value is read with its name: re-emitted without it, every member past the
        // first explicit one would hold a different value from the model's. The underlying type is the
        // declaration's own, read off the instance field every enum carries, as Enum.GetUnderlyingType
        // reads it on the server: taken from the members' constants instead, an enum with none would
        // read as an int whatever it was declared over. Must stay in lockstep with Schema.DescribeEnum,
        // which describes the same enum by reflection.
        var members = ImmutableArray.CreateBuilder<string>();
        var values = ImmutableArray.CreateBuilder<string>();
        string? underlying = null;
        foreach (var fieldHandle in definition.GetFields())
        {
            var field = reader.GetFieldDefinition(fieldHandle);
            if ((field.Attributes & FieldAttributes.Static) == 0)
            {
                underlying = UnderlyingKeyword(field, fullName);
                continue;
            }

            if ((field.Attributes & FieldAttributes.Literal) == 0)
            {
                continue;
            }

            members.Add(reader.GetString(field.Name));
            values.Add(ReadConstant(reader, reader.GetConstant(field.GetDefaultValue())));
        }

        if (underlying is null)
        {
            throw new InvalidOperationException($"The enum '{fullName}' declares no instance field, so the type it is declared over cannot be read.");
        }

        var flags = HasAttribute(reader, definition.GetCustomAttributes(), flagsAttribute);
        enums[name] = new(name, underlying, flags, new(members.ToImmutable()), new(values.ToImmutable()), fullName);
        return name;
    }

    // The keyword of an enum's underlying type, read off the signature of its one instance field. Only
    // the integral types C# can declare an enum over: the runtime allows a few more, which no model
    // written in a .NET language carries and the server's display would not spell.
    static string UnderlyingKeyword(FieldDefinition field, string fullName)
    {
        if (field.DecodeSignature(fieldDecoder, []) is PrimitiveDecoded
            {
                Code: PrimitiveTypeCode.SByte or
                PrimitiveTypeCode.Byte or
                PrimitiveTypeCode.Int16 or
                PrimitiveTypeCode.UInt16 or
                PrimitiveTypeCode.Int32 or
                PrimitiveTypeCode.UInt32 or
                PrimitiveTypeCode.Int64 or
                PrimitiveTypeCode.UInt64
            } primitive &&
            PrimitiveKeyword(primitive.Code) is { } keyword)
        {
            return keyword;
        }

        throw new NotSupportedException($"The enum '{fullName}' is declared over a type that is not an integral type, which is not supported.");
    }

    static SignatureDecoder fieldDecoder = new();

    // An enum member's constant, as the decimal the declaration spells.
    static string ReadConstant(MetadataReader reader, Constant constant)
    {
        var blob = reader.GetBlobReader(constant.Value);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        return constant.TypeCode switch
        {
            ConstantTypeCode.SByte => blob.ReadSByte().ToString(culture),
            ConstantTypeCode.Byte => blob.ReadByte().ToString(culture),
            ConstantTypeCode.Int16 => blob.ReadInt16().ToString(culture),
            ConstantTypeCode.UInt16 => blob.ReadUInt16().ToString(culture),
            ConstantTypeCode.Int32 => blob.ReadInt32().ToString(culture),
            ConstantTypeCode.UInt32 => blob.ReadUInt32().ToString(culture),
            ConstantTypeCode.Int64 => blob.ReadInt64().ToString(culture),
            ConstantTypeCode.UInt64 => blob.ReadUInt64().ToString(culture),
            _ => throw new NotSupportedException($"An enum member of constant type '{constant.TypeCode}' is not supported.")
        };
    }

    static bool TryClassify(
        MetadataReader reader,
        TypeDefinition type,
        SignatureDecoder decoder,
        out SourceKind kind,
        out string sourceName,
        out string? conflict,
        out string? generic)
    {
        kind = default;
        sourceName = reader.GetString(type.Name);
        conflict = null;
        generic = null;

        SourceKind? found = null;
        var keyless = false;
        string? configuredName = null;
        List<string>? optIns = null;

        foreach (var attributeHandle in type.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(attributeHandle);
            switch (AttributeTypeName(reader, attribute))
            {
                case queryableAttribute:
                    found = SourceKind.Entity;
                    configuredName = NameArgument(attribute, decoder);
                    (optIns ??= []).Add("[Queryable]");
                    break;
                case queryableViewAttribute:
                    found = SourceKind.View;
                    configuredName = NameArgument(attribute, decoder);
                    (optIns ??= []).Add("[QueryableView]");
                    break;
                case queryablePocoAttribute:
                    found = SourceKind.Poco;
                    configuredName = NameArgument(attribute, decoder);
                    (optIns ??= []).Add("[QueryablePoco]");
                    break;
                case queryableComplexAttribute:
                    // A complex type has no Name (it is not a source); its model name is the type name.
                    found = SourceKind.Complex;
                    (optIns ??= []).Add("[QueryableComplex]");
                    break;
                case keylessAttribute:
                    keyless = true;
                    break;
                case commandAttribute:
                    // Counted so a type that is both a source and a command is refused as a conflict.
                    // A command alone is not a source, and is read apart from them.
                    (optIns ??= []).Add("[Command]");
                    break;
                case capabilityAttribute:
                    // Counted for the same reason, and so a type that is both a command and a capability
                    // is refused too, though neither is a source.
                    (optIns ??= []).Add("[Capability]");
                    break;
            }
        }

        if (optIns is {Count: > 1} &&
            found is null)
        {
            conflict = string.Join(" and ", optIns);
            return false;
        }

        if (found is not { } sourceKind)
        {
            return false;
        }

        // A type opts in as exactly one thing. Read as nothing rather than as whichever attribute
        // came last: the server reads them in an order of its own, and the two would disagree about
        // what the type is, with a stale stamp as the only symptom. Reported by the generator instead.
        if (optIns!.Count > 1)
        {
            conflict = string.Join(" and ", optIns);
            return false;
        }

        // An open generic type has no members a client could name until its parameters are filled in,
        // and no query model it could be emitted as. Read as nothing and reported, as the server refuses
        // it; the types deriving from it opt in instead, and read its members with their arguments.
        if (type.GetGenericParameters().Count > 0)
        {
            generic = optIns[0];
            return false;
        }

        if (configuredName is not null)
        {
            sourceName = configuredName;
        }

        // EF reads [Keyless] through inheritance, so a type deriving from a keyless one is keyless too,
        // and the server reads it as EF does. A base outside this assembly cannot be read here; the server
        // refuses a [Keyless] that only such a base carries.
        if (sourceKind == SourceKind.Entity &&
            !keyless)
        {
            keyless = Chain(reader, type, decoder)
                .Skip(1)
                .Any(_ => HasAttribute(reader, _.Type.GetCustomAttributes(), keylessAttribute));
        }

        kind = sourceKind == SourceKind.Entity && keyless ? SourceKind.View : sourceKind;
        return true;
    }

    /// <summary>
    /// Reads the <c>Name</c> named argument off a queryable attribute, or null when it is absent or
    /// blank. A malformed attribute blob is treated as "no name" rather than failing the build.
    /// </summary>
    static string? NameArgument(CustomAttribute attribute, SignatureDecoder decoder)
    {
        try
        {
            foreach (var argument in attribute.DecodeValue(decoder).NamedArguments)
            {
                if (argument is
                    {
                        Name: "Name",
                        Value: string value
                    } &&
                    !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }
        catch (BadImageFormatException)
        {
        }

        return null;
    }

    /// <summary>
    /// The deprecation carried by <c>[Obsolete]</c>: null when absent, otherwise the message, or empty
    /// when the attribute gave none. Only the message is read — the <c>error</c> flag is deliberately
    /// dropped, because an obsolete member is still one the server will happily execute a query
    /// against, and turning a server-side annotation into an unfixable client build break would say
    /// otherwise. <c>[QueryIgnore]</c> is the hard stop.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with Schema.ObsoleteOf, which reads the same attribute over reflection.
    /// A malformed attribute blob is treated as a bare deprecation rather than failing the build,
    /// matching how <see cref="NameArgument"/> handles one.
    /// </remarks>
    /// <summary>
    /// Whether a reference-typed property is declared nullable — <c>string?</c>, <c>byte[]?</c>,
    /// <c>List&lt;string&gt;?</c> — which the compiler records as a <c>[Nullable]</c> flag of 2 on the
    /// property, or as the <c>[NullableContext]</c> of the type declaring it (and of the types that one
    /// is nested in) where every member shares the one annotation. Oblivious and unannotated code reads
    /// as not nullable, which is what every generated member was declared as before.
    /// </summary>
    static bool IsAnnotatedNullable(
        MetadataReader reader,
        TypeDefinition declaring,
        IEnumerable<CustomAttributeHandle> attributes,
        SignatureDecoder decoder)
    {
        if (NullableFlag(reader, attributes, nullableAttribute, decoder) is { } own)
        {
            return own == annotated;
        }

        var type = declaring;
        while (true)
        {
            if (NullableFlag(reader, type.GetCustomAttributes(), nullableContextAttribute, decoder) is { } context)
            {
                return context == annotated;
            }

            var outer = type.GetDeclaringType();
            if (outer.IsNil)
            {
                return false;
            }

            type = reader.GetTypeDefinition(outer);
        }
    }

    const byte annotated = 2;

    // The flag a nullability attribute carries: one byte, or — for a type with type arguments or an
    // element — one per type component, the outermost first, which is the one a member's own
    // nullability is read from.
    static byte? NullableFlag(
        MetadataReader reader,
        IEnumerable<CustomAttributeHandle> attributes,
        string attributeName,
        SignatureDecoder decoder)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != attributeName)
            {
                continue;
            }

            try
            {
                return attribute.DecodeValue(decoder).FixedArguments switch
                {
                    [{Value: byte flag}] => flag,
                    [{Value: ImmutableArray<CustomAttributeTypedArgument<DecodedType>> {Length: > 0} flags}] when flags[0].Value is byte first => first,
                    _ => null
                };
            }
            catch (BadImageFormatException)
            {
                return null;
            }
        }

        return null;
    }

    static string? ObsoleteOf(
        MetadataReader reader,
        IEnumerable<CustomAttributeHandle> attributes,
        SignatureDecoder decoder)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != obsoleteAttribute)
            {
                continue;
            }

            try
            {
                // The message is the first fixed argument on every overload that takes one; the
                // parameterless overload has none.
                if (attribute.DecodeValue(decoder).FixedArguments is [{Value: string message}, ..] &&
                    !string.IsNullOrWhiteSpace(message))
                {
                    return message;
                }
            }
            catch (BadImageFormatException)
            {
            }

            return "";
        }

        return null;
    }

    static bool IsEnum(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var definition = reader.GetTypeDefinition(handle);
        if (definition.BaseType.IsNil ||
            definition.BaseType.Kind != HandleKind.TypeReference)
        {
            return false;
        }

        var baseType = reader.GetTypeReference((TypeReferenceHandle)definition.BaseType);
        return reader.GetString(baseType.Namespace) == "System" &&
               reader.GetString(baseType.Name) == "Enum";
    }

    // The ContentType an [Attachment] declares, as written, as the server reads it off the attribute.
    // Null where it declares none, or where the blob cannot be read.
    static string? ContentTypeOf(
        MetadataReader reader,
        IEnumerable<CustomAttributeHandle> attributes,
        SignatureDecoder decoder)
    {
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeTypeName(reader, attribute) != attachmentAttribute)
            {
                continue;
            }

            try
            {
                foreach (var argument in attribute.DecodeValue(decoder).NamedArguments)
                {
                    if (argument is {Name: "ContentType", Value: string contentType})
                    {
                        return contentType;
                    }
                }
            }
            catch (BadImageFormatException)
            {
            }

            return null;
        }

        return null;
    }

    static bool HasPublicInstanceGetter(MetadataReader reader, PropertyDefinition property) =>
        IsPublicInstance(reader, property.GetAccessors().Getter);

    static bool HasAttribute(MetadataReader reader, IEnumerable<CustomAttributeHandle> attributes, string fullName)
    {
        foreach (var handle in attributes)
        {
            if (AttributeTypeName(reader, reader.GetCustomAttribute(handle)) == fullName)
            {
                return true;
            }
        }

        return false;
    }

    static string? AttributeTypeName(MetadataReader reader, CustomAttribute attribute) =>
        attribute.Constructor.Kind switch
        {
            HandleKind.MethodDefinition =>
                TypeName(reader, reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()),
            HandleKind.MemberReference =>
                ConstructorTypeName(reader, reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent),
            _ => null
        };

    // A generic attribute's constructor belongs to its instantiation, [Masked<PayPolicy>] to
    // MaskedAttribute`1<PayPolicy>, so it is named by the generic type it instantiates, arity included.
    static string? ConstructorTypeName(MetadataReader reader, EntityHandle parent)
    {
        if (parent.Kind != HandleKind.TypeSpecification)
        {
            return TypeName(reader, parent);
        }

        var signature = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return null;
        }

        // The instantiated type's kind, class or value type, which naming it does not need.
        signature.ReadSignatureTypeCode();
        return TypeName(reader, signature.ReadTypeHandle());
    }

    static string? TypeName(MetadataReader reader, EntityHandle handle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                var definition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                return Combine(reader.GetString(definition.Namespace), reader.GetString(definition.Name));
            case HandleKind.TypeReference:
                var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                return Combine(reader.GetString(reference.Namespace), reader.GetString(reference.Name));
            default:
                return null;
        }
    }

    static string NestedName(MetadataReader reader, TypeDefinition type) =>
        FullName(reader, type);

    // A type's name with every type it is nested in, which a nested type's namespace does not carry:
    // by its bare name, two nested types of one name would be one key, and a nested one would be
    // taken for a top-level type of its name. The decoder names a type it meets the same way.
    internal static string FullName(MetadataReader reader, TypeDefinition type)
    {
        var declaring = type.GetDeclaringType();
        if (declaring.IsNil)
        {
            return Combine(reader.GetString(type.Namespace), reader.GetString(type.Name));
        }

        return $"{FullName(reader, reader.GetTypeDefinition(declaring))}+{reader.GetString(type.Name)}";
    }

    // A generic type's metadata name carries its arity ("Entity`1"); its name as written does not.
    static string WithoutArity(string name)
    {
        var tick = name.IndexOf('`');
        if (tick < 0)
        {
            return name;
        }

        return name[..tick];
    }

    static string Combine(string ns, string name)
    {
        if (ns.Length == 0)
        {
            return name;
        }

        return $"{ns}.{name}";
    }

    static string? PrimitiveKeyword(PrimitiveTypeCode code) =>
        code switch
        {
            PrimitiveTypeCode.Boolean => "bool",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.String => "string",
            _ => null
        };

    static string? NodaDisplay(MetadataReader reader, NamedDecoded type)
    {
        if (type.Handle.Kind != HandleKind.TypeReference)
        {
            return null;
        }

        var reference = reader.GetTypeReference((TypeReferenceHandle) type.Handle);
        if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference)
        {
            return null;
        }

        var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle) reference.ResolutionScope);
        return NodaTypes.Display(reader.GetString(reference.Namespace), reader.GetString(reference.Name), reader.GetString(assembly.Name));
    }

    static string? ScalarKeyword(string fullName) =>
        fullName switch
        {
            "System.String" => "string",
            "System.Decimal" => "decimal",
            "System.DateTime" => "global::System.DateTime",
            "System.DateOnly" => "global::System.DateOnly",
            "System.TimeOnly" => "global::System.TimeOnly",
            "System.DateTimeOffset" => "global::System.DateTimeOffset",
            "System.TimeSpan" => "global::System.TimeSpan",
            "System.Guid" => "global::System.Guid",
            _ => null
        };

    readonly record struct Discovered(
        TypeDefinition Type,
        string FullName,
        string ModelName,
        SourceKind Kind,
        string SourceName,
        string? Obsolete,
        string ClrName,
        bool IsSensitive);

    /// <summary>A type along a base chain, and the type arguments its signatures are read with.</summary>
    readonly record struct Level(TypeDefinition Type, ImmutableArray<DecodedType> Arguments);

    /// <summary>
    /// A property met along a base chain: its nearest declaration, the attributes of every declaration of
    /// its name, and the type arguments of the level that declared it.
    /// </summary>
    readonly record struct ChainProperty(
        PropertyDefinition Property,
        List<CustomAttributeHandle> Attributes,
        ImmutableArray<DecodedType> Arguments,
        TypeDefinition Declaring);
}
