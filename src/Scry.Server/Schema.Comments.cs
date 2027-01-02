// The model's own comments, on a description already made. They are put on afterwards so that the stamp,
// which is made from the same surface, cannot hear of them, and so that a host that asks for none
// describes its model as it did before there were any.
sealed partial class Schema
{
    /// <summary>
    /// Reads the documentation file the compiler wrote beside the model's assembly, or answers null
    /// where there is none that can be read.
    /// </summary>
    public DocSummaries? ReadComments(Assembly model)
    {
        // Nowhere, for one published into a single file, whose files are beside the program.
        var assembly = model.Location;
        if (assembly.Length == 0)
        {
            assembly = Path.Combine(AppContext.BaseDirectory, $"{model.GetName().Name}.dll");
        }

        return ReadComments(Path.ChangeExtension(assembly, ".xml"), model);
    }

    internal DocSummaries? ReadComments(string documentation, Assembly model) =>
        DocSummaries.Read(documentation, () => Subjects(model));

    /// <summary>The description with the model's summary on everything in it that has one.</summary>
    /// <remarks>
    /// Must stay in lockstep with <c>ModelDescriber</c>, which writes the same description from the
    /// generator's reading of the same file.
    /// </remarks>
    public static ScryIntrospection WithComments(ScryIntrospection description, DocSummaries summaries) =>
        description with
        {
            Types =
            [
                .. description.Types.Select(type => type with
                {
                    Summary = summaries.Of(DocKind.Model, type.Model),
                    Members = Described(type.Members, summaries, DocKind.Model, type.Model)
                })
            ],
            Enums =
            [
                .. description.Enums.Select(enumeration => enumeration with
                {
                    Summary = summaries.Of(DocKind.Enum, enumeration.Name),
                    Summaries = summaries.Of(DocKind.Enum, enumeration.Name, enumeration.Values)
                })
            ],
            Commands =
            [
                .. description.Commands.Select(command => command with
                {
                    Summary = summaries.Of(DocKind.Command, command.Name),
                    Properties = Described(command.Properties, summaries, DocKind.Command, command.Name),
                    Result = command.Result is { } result
                        ? result with
                        {
                            Summary = summaries.Of(DocKind.Result, result.Name),
                            Properties = Described(result.Properties, summaries, DocKind.Result, result.Name)
                        }
                        : null
                })
            ],
            Capabilities = description.Capabilities is { } described
                ?
                [
                    .. described.Select(capability => capability with
                    {
                        Summary = summaries.Of(DocKind.Capability, capability.Name)
                    })
                ]
                : null
        };

    // A capability member is declared by nothing in the model. What is said of it is the command's or the
    // capability's, which a reader of the description finds there.
    static IReadOnlyList<ScryMemberInfo> Described(IReadOnlyList<ScryMemberInfo> members, DocSummaries summaries, DocKind kind, string name) =>
    [
        .. members.Select(member =>
            member.IsCapability
                ? member
                : member with {Summary = summaries.Of(kind, name, member.Name)})
    ];

    // Everything described, and nothing else. Must stay in lockstep with MetadataModelReader.Subjects,
    // which finds the same declarations in metadata.
    IReadOnlyList<DocSubject> Subjects(Assembly model)
    {
        var subjects = new List<DocSubject>();
        var properties = new List<PropertyInfo>();
        foreach (var meta in types.Values)
        {
            subjects.Add(
                new(
                    DocKind.Model,
                    $"{meta.ClrType.Name}QueryModel",
                    TypeId(meta.ClrType),
                    meta.ClrType.Name,
                    Members(Declared(meta).Select(_ => _.Property).OfType<PropertyInfo>()),
                    meta.Base is { } clrBase ? TypeId(clrBase) : null));
        }

        var results = new HashSet<Type>();
        foreach (var command in commands.Values)
        {
            subjects.Add(
                new(
                    DocKind.Command,
                    command.Name,
                    TypeId(command.ClrType),
                    command.Name,
                    Members(command.Payload)));
            if (command.Result is { } result &&
                results.Add(result))
            {
                subjects.Add(
                    new(
                        DocKind.Result,
                        result.Name,
                        TypeId(result),
                        result.Name,
                        Members(command.ResultProperties)));
            }
        }

        foreach (var capability in Capabilities)
        {
            subjects.Add(new(DocKind.Capability, capability.Name, TypeId(capability.ClrType), capability.Name, []));
        }

        foreach (var enumeration in properties.Select(_ => DescribedEnum(_.PropertyType)).OfType<Type>().Distinct())
        {
            var name = DocName(enumeration);
            subjects.Add(
                new(
                    DocKind.Enum,
                    enumeration.Name,
                    TypeId(enumeration),
                    enumeration.Name,
                    [.. Enum.GetNames(enumeration).Select(_ => new DocMember(_, [$"F:{name}.{_}"]))]));
        }

        return subjects;

        IReadOnlyList<DocMember> Members(IEnumerable<PropertyInfo> visible)
        {
            var members = new List<DocMember>();
            foreach (var property in visible)
            {
                properties.Add(property);
                members.Add(new(property.Name, DeclarationIds(property, model)));
            }

            return members;
        }
    }

    // The enum a member's type has described, which is its own or its element's: see ScalarShape.
    static Type? DescribedEnum(Type type)
    {
        var value = IsScalar(type) ? type : ExposableCollectionElement(type) ?? type;
        var actual = Nullable.GetUnderlyingType(value) ?? value;
        if (actual.IsEnum &&
            BclEnumDisplay(actual) is null)
        {
            return actual;
        }

        return null;
    }

    // The property's own declaration, each it overrides, and then each it implements: where an editor
    // looks for the comment of a property that has none. Only the model assembly's, which are all the
    // generator can read and all the file has. Mirrors MetadataModelReader.DeclarationIds.
    static List<string> DeclarationIds(PropertyInfo property, Assembly model)
    {
        var ids = Declarations(property)
            .Where(_ => _.DeclaringType?.Assembly == model)
            .Select(_ => PropertyId(_.DeclaringType!, _.Name))
            .ToList();

        // What implements an interface is virtual, whether or not it is declared so.
        if ((property.GetMethod ?? property.SetMethod)?.IsVirtual == true)
        {
            ids.AddRange(
                property.DeclaringType!
                    .GetInterfaces()
                    .Where(_ => _.Assembly == model &&
                                Declares(_, property.Name))
                    .Select(_ => PropertyId(_, property.Name))
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal));
        }

        return ids;
    }

    static bool Declares(Type type, string property) =>
        type
            .GetProperties(
                BindingFlags.Public |
                BindingFlags.NonPublic |
                BindingFlags.Instance |
                BindingFlags.Static |
                BindingFlags.DeclaredOnly)
            .Any(_ => _.Name == property);

    static string TypeId(Type type) => $"T:{DocName(type)}";

    static string PropertyId(Type type, string name) => $"P:{DocName(type)}.{name}";

    // The compiler writes a nested type's name with a dot, where reflection has a plus, and a generic
    // one's as it is declared and never as it is used.
    static string DocName(Type type)
    {
        if (type.IsGenericType)
        {
            type = type.GetGenericTypeDefinition();
        }

        return type.FullName!.Replace('+', '.');
    }
}
