namespace Scry;

/// <summary>
/// A member's declared type as the schema pane shows it: the display text, and the model or enum it
/// links to when the schema describes one.
/// </summary>
public sealed record TypeReference(string Display, string? LinkTarget);

/// <summary>Where a member came from, when a type inherits.</summary>
public sealed record IndexedMember(ScryMemberInfo Member, string DeclaringModel);

/// <summary>A schema search hit.</summary>
public sealed record SchemaMatch(string Model, string? Member);

/// <summary>
/// <see cref="ScryIntrospection"/> arranged for browsing: lookups by name, the inheritance walked in
/// both directions, and the type-display spellings resolved to the models they name.
/// </summary>
/// <remarks>
/// The explorer already compiles this contract into C# through <see cref="ModelSynthesizer"/>; this is
/// the same contract read for display instead. What the model's comments say is here and not in that
/// source: it is text a server sent, so it is shown as text and is never compiled.
/// </remarks>
public sealed class SchemaIndex
{
    const string listPrefix = "global::System.Collections.Generic.IReadOnlyList<";

    // The class ModelSynthesizer declares a source on.
    const string queryRoot = "ScryQuery";

    Dictionary<string, ScryTypeInfo> types;
    Dictionary<string, ScryEnumInfo> enums;
    Dictionary<string, ScrySourceInfo> sourcesByModel;

    public ScryIntrospection Introspection { get; }

    public IReadOnlyList<ScrySourceInfo> Sources =>
        Introspection.Sources;

    public IReadOnlyList<ScryEnumInfo> Enums =>
        Introspection.Enums;

    /// <summary>The commands the server accepts, ordered by name as it publishes them.</summary>
    public IReadOnlyList<ScryCommandInfo> Commands =>
        Introspection.Commands;

    /// <summary>The command of that name, or null.</summary>
    public ScryCommandInfo? Command(string name) =>
        Introspection.Commands.FirstOrDefault(_ => _.Name == name);

    /// <summary>
    /// The <c>[Capability]</c> of that name, or null where the name is a command's or nothing's: what a
    /// capability member answers for, where it answers for no command.
    /// </summary>
    public ScryCapabilityInfo? Capability(string? name) =>
        Introspection.Capabilities?.FirstOrDefault(_ => _.Name == name);

    /// <summary>
    /// The commands acting on rows of a model — targeting its source, or the source of a model it
    /// derives from, whose capability it inherits.
    /// </summary>
    public IReadOnlyList<ScryCommandInfo> CommandsTargeting(string model)
    {
        var sources = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = Type(model); current is not null && seen.Add(current.Model); current = current.Base is { } baseModel ? Type(baseModel) : null)
        {
            if (SourceFor(current.Model) is { } source)
            {
                sources.Add(source.Name);
            }
        }

        return [.. Introspection.Commands.Where(_ => _.Target is { } target && sources.Contains(target))];
    }

    public SchemaIndex(ScryIntrospection introspection)
    {
        Introspection = introspection;
        types = introspection.Types.ToDictionary(_ => _.Model, StringComparer.Ordinal);
        enums = introspection.Enums.ToDictionary(_ => _.Name, StringComparer.Ordinal);

        // Two sources can name the same model only if a host declared them so; the first wins, which
        // is the one a reader would find by browsing the source list top to bottom.
        sourcesByModel = [];
        foreach (var source in introspection.Sources)
        {
            sourcesByModel.TryAdd(source.Model, source);
        }

        HasSummaries =
            introspection.Types.Any(_ => _.Summary is not null || _.Members.Any(member => Summary(member) is not null)) ||
            introspection.Enums.Any(_ => _.Summary is not null || _.Summaries is not null);
    }

    public ScryTypeInfo? Type(string model) =>
        types.GetValueOrDefault(model);

    public ScryEnumInfo? Enum(string name) =>
        enums.GetValueOrDefault(name);

    /// <summary>
    /// Whether the server described any of the model's comments, which is its host's choice, and which
    /// says whether there is anything to look one up for.
    /// </summary>
    public bool HasSummaries { get; }

    /// <summary>What the model says of a query model or an enum, or null where it says nothing.</summary>
    public string? Summary(string name) =>
        Type(name)?.Summary ?? Enum(name)?.Summary;

    /// <summary>
    /// What the model says of a member of a query model or of the query root, or of a value of an enum.
    /// Null where it says nothing, and where the type declares no such member itself.
    /// </summary>
    public string? Summary(string type, string member)
    {
        // A source is a member of the root, and what there is to say of it is said of its rows.
        if (type == queryRoot)
        {
            return Introspection.Sources.FirstOrDefault(_ => _.Name == member) is { } source
                ? Summary(source.Model)
                : null;
        }

        if (Type(type)?.Members.FirstOrDefault(_ => _.Name == member) is { } declared)
        {
            return Summary(declared);
        }

        return Enum(type) is { } enumeration ? Summary(enumeration, member) : null;
    }

    /// <summary>
    /// What the model says of a member. A capability is declared by nothing in the model, so what is said
    /// of one is the command or capability it answers for.
    /// </summary>
    public string? Summary(ScryMemberInfo member)
    {
        if (!member.IsCapability)
        {
            return member.Summary;
        }

        if (member.Command is { } name &&
            (Command(name)?.Summary ?? Capability(name)?.Summary) is { } summary)
        {
            return $"{name}: {summary}";
        }

        return null;
    }

    /// <summary>What the model says of one of an enum's values, or null where it says nothing.</summary>
    public static string? Summary(ScryEnumInfo enumeration, string value)
    {
        if (enumeration.Summaries is not { } summaries)
        {
            return null;
        }

        var index = Array.IndexOf([.. enumeration.Values], value);
        if (index < 0 ||
            index >= summaries.Count ||
            summaries[index].Length == 0)
        {
            return null;
        }

        return summaries[index];
    }

    /// <summary>The source this model is queryable as, or null when it is only reachable as a navigation.</summary>
    public ScrySourceInfo? SourceFor(string model) =>
        sourcesByModel.GetValueOrDefault(model);

    /// <summary>
    /// Every member of a model, inherited ones first, each tagged with the model that declared it.
    /// Mirrors the walk the generated code is synthesized from, so what the pane lists is what a
    /// client would get.
    /// </summary>
    public IReadOnlyList<IndexedMember> AllMembers(string model)
    {
        var members = new List<IndexedMember>();
        Collect(model, members, []);
        return members;
    }

    /// <summary>The models that inherit from this one, so a base type links down as well as up.</summary>
    public IReadOnlyList<string> Derived(string model) =>
        [.. Introspection.Types.Where(_ => _.Base == model).Select(_ => _.Model).Order(StringComparer.Ordinal)];

    /// <summary>
    /// A type-display spelling resolved for display: the <c>global::</c> prefixes trimmed, a collection
    /// unwrapped to what it holds, and a link where the remainder names a model or an enum.
    /// </summary>
    public TypeReference Resolve(string typeDisplay)
    {
        var display = typeDisplay;
        var suffix = "";

        if (display.StartsWith(listPrefix, StringComparison.Ordinal) &&
            display.EndsWith('>'))
        {
            display = display[listPrefix.Length..^1];
            suffix = "[]";
        }

        var nullable = display.EndsWith('?');
        if (nullable)
        {
            display = display[..^1];
        }

        var target = types.ContainsKey(display) || enums.ContainsKey(display) ? display : null;
        var trimmed = display.StartsWith("global::", StringComparison.Ordinal) ? display["global::".Length..] : display;
        return new(trimmed + (nullable ? "?" : "") + suffix, target);
    }

    /// <summary>
    /// Sources, models, and members whose name contains <paramref name="term"/>, matches inside
    /// <paramref name="within"/> first so a search made while reading a type answers about that type
    /// before the rest of the schema.
    /// </summary>
    public IReadOnlyList<SchemaMatch> Search(string? term, string? within = null, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return [];
        }

        var matches = new List<SchemaMatch>();
        foreach (var type in Introspection.Types)
        {
            if (type.Model.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(new(type.Model, null));
            }

            matches.AddRange(
                type.Members
                    .Where(_ => _.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .Select(_ => new SchemaMatch(type.Model, _.Name)));
        }

        return
        [
            .. matches
                .OrderByDescending(_ => within is not null && _.Model == within)
                .ThenBy(_ => _.Model, StringComparer.Ordinal)
                .ThenBy(_ => _.Member, StringComparer.Ordinal)
                .Take(limit)
        ];
    }

    /// <summary>
    /// A starter query for a source: every scalar member it can project, and a nested object for each
    /// navigation carrying that model's scalars in turn.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A navigation is projected *into* rather than named as a leaf, which is the only way a query can
    /// carry one — and the shape a reader is most likely to want next, since a row's own foreign key
    /// says less than the row it points at.
    /// </para>
    /// <para>
    /// Two kinds never appear because a projection cannot carry them. A collection is aggregable but,
    /// in the server's words, "neither traversable nor projectable"; an attachment has no value in a
    /// result at all; and both are published with <c>IsNavigation</c> false, so each has to be
    /// recognised on its own terms. Missing that is a query the editor compiles and the server then
    /// rejects.
    /// </para>
    /// <para>
    /// Two more are left out by choice. A sensitive member projects happily, answering
    /// <c>no-store</c> — but a suggested query should not put a password on screen by default. And a
    /// <c>byte[]</c> is bulk bytes whichever way it travels, which is a poor thing to open with.
    /// </para>
    /// <para>
    /// One level deep, so a self-navigation terminates and a model reached two ways is not spelled out
    /// twice.
    /// </para>
    /// </remarks>
    public string StarterQuery(ScrySourceInfo source)
    {
        // Scalars first, then the navigations. A nested object is several lines tall, and burying the
        // row's own columns between two of them makes the shorter half the harder to read.
        var scalars = new List<string>();
        var nested = new List<string>();
        foreach (var indexed in AllMembers(source.Model))
        {
            var member = indexed.Member;
            if (!Suggestable(member))
            {
                continue;
            }

            if (!member.IsNavigation)
            {
                scalars.Add($"_.{member.Name}");
            }
            else if (Nested(member) is { } projection)
            {
                nested.Add(projection);
            }
        }

        var members = scalars.Concat(nested).ToList();
        if (members.Count == 0)
        {
            return $"Query.{source.Name}";
        }

        // Composed compactly and printed, so what this offers and what the format button produces are
        // the same shape by construction.
        return QueryPrinter.Format($"Query.{source.Name}.Select(_ => new {{ {string.Join(", ", members)} }})");
    }

    // The navigation as an object of its own, or null when the model it points at has no scalar worth
    // carrying — an empty `new { }` is not a projection the server would accept.
    string? Nested(ScryMemberInfo member)
    {
        var reference = Resolve(member.TypeDisplay);
        if (reference.LinkTarget is not { } model ||
            Type(model) is null)
        {
            return null;
        }

        // The navigation is declared nullable, so reading through it warns without this. The generated
        // client spells it the same way.
        var access = $"_.{member.Name}{(member.TypeDisplay.EndsWith('?') ? "!" : "")}";

        var scalars = AllMembers(model)
            .Select(_ => _.Member)
            .Where(_ => Suggestable(_) && !_.IsNavigation)
            .Select(_ => $"{access}.{_.Name}")
            .ToList();

        if (scalars.Count == 0)
        {
            return null;
        }

        return $"{member.Name} = new {{ {string.Join(", ", scalars)} }}";
    }

    /// <summary>Whether a starter query should offer this member. See <see cref="StarterQuery"/>.</summary>
    /// <remarks>
    /// <para>
    /// Byte arrays go by their declared type rather than by a flag, because the contract publishes
    /// none: <c>[BinaryTransfer]</c> deliberately does not change the queryable surface — that is the
    /// whole of what the attribute claims, and why an attachment moves the schema stamp and a diverted
    /// <c>byte[]</c> does not. So a suggested query cannot tell a diverted one from an inline one, and
    /// has no reason to: both are bulk bytes, and the inline one is the worse of the two to open with.
    /// </para>
    /// <para>
    /// A capability is left out too: it projects like any bool, but it is the command's policy run per
    /// row, which is a cost a suggested query should not open with either.
    /// </para>
    /// <para>
    /// Shared with the query builder, which fills a newly nested object by the same rule.
    /// </para>
    /// </remarks>
    internal static bool Suggestable(ScryMemberInfo member) =>
        member is
        {
            IsCollection: false,
            IsAttachment: false,
            IsSensitive: false,
            IsCapability: false
        } &&
        member.TypeDisplay.TrimEnd('?') != "byte[]";

    void Collect(string model, List<IndexedMember> members, HashSet<string> seen)
    {
        if (!seen.Add(model) ||
            Type(model) is not { } type)
        {
            return;
        }

        if (type.Base is not null)
        {
            Collect(type.Base, members, seen);
        }

        members.AddRange(type.Members.Select(_ => new IndexedMember(_, model)));
    }
}
