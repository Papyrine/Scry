namespace Scry;

/// <summary>
/// Turns a <see cref="ScryIntrospection"/> into the C# source the design-time generator would emit:
/// the re-emitted enums, one query-model class per type, and a <c>ScryQuery</c> facade exposing each
/// source as <see cref="IQueryable{T}"/>. Compiled in-browser so Roslyn can complete against it.
/// </summary>
/// <remarks>
/// Less the model's comments, which the generator writes and this does not: nobody reads this source,
/// and the editor asks <see cref="SchemaIndex"/> for them.
/// </remarks>
public static class ModelSynthesizer
{
    /// <param name="introspection">The allow-listed surface the server published.</param>
    /// <param name="executable">
    /// When true, emit a real client-backed <c>ScryQuery</c> (for compiling + running a query); when
    /// false, emit a shape-only facade sufficient for completion (no Scry.Client dependency).
    /// </param>
    public static string Synthesize(ScryIntrospection introspection, bool executable = false)
    {
        var builder = new StringBuilder();
        // Mirrors the generator's header: a deprecated model type is referenced by every navigation to
        // it and by its own entry point, and those uses are synthesized code the snippet author cannot
        // edit. Their own uses, in the snippet itself, still warn.
        builder.AppendLine(
            """
            #nullable enable
            #pragma warning disable CS0612, CS0618
            """);
        if (UsesNodaTime(introspection))
        {
            // Not the generator's: a client project writes its own usings, and a snippet has nowhere to
            // write one. Global, so the document the editor completes in has it too.
            builder.AppendLine("global using global::NodaTime;");
        }

        builder.AppendLine("namespace Scry.Generated;");
        builder.AppendLine();

        foreach (var enumeration in introspection.Enums)
        {
            // Mirrors ScryGenerator.EmitEnums: the values, the underlying type and [Flags] decide
            // what a member means, so a snippet's constants have to resolve as generated code's do.
            if (enumeration.IsFlags)
            {
                builder.AppendLine("[global::System.Flags]");
            }

            // Escaped as a member name is: an enum named with a reserved keyword is refused by the
            // generator and the server, and a description that still carries one is written as C#
            // can declare it rather than as a line that does not parse.
            var underlying = enumeration.Underlying == "int" ? "" : $" : {enumeration.Underlying}";
            builder.AppendLine($"public enum {CSharpIdentifier.Escape(enumeration.Name)}{underlying}");
            builder.AppendLine("{");
            for (var i = 0; i < enumeration.Values.Count; i++)
            {
                var value = enumeration.Constants is { } constants ? $" = {constants[i]}" : "";
                builder.AppendLine($"    {CSharpIdentifier.Escape(enumeration.Values[i])}{value},");
            }

            builder.AppendLine("}");
            builder.AppendLine();
        }

        foreach (var type in introspection.Types)
        {
            // Mirrors the generator: not sealed, and inheriting where the server's types do, so a
            // snippet can narrow with OfType exactly as generated client code can.
            var inherits = type.Base is null ? "" : $" : {type.Base}";
            var attribute = executable && introspection.Sources.Any(_ => _.Model == type.Model)
                ? $"[global::Scry.ScryModel({Arguments(type, introspection)})]{Environment.NewLine}"
                : "";

            builder.AppendLine(
                $$"""
                {{Obsolete(type.Obsolete)}}{{Sensitive(type.IsSensitive, executable)}}{{attribute}}public class {{type.Model}}{{inherits}}
                {
                """);
            foreach (var member in type.Members)
            {
                builder.Append(Obsolete(member.Obsolete, indent: "    "));
                builder.Append(Sensitive(member.IsSensitive, executable, indent: "    "));
                builder.AppendLine(Declaration(member));
            }

            builder.AppendLine("}");
            builder.AppendLine();
        }

        builder.AppendLine(
            """
            public sealed class ScryQuery
            {
            """);
        if (executable)
        {
            // Mirrors the generator: each source is backed by the real client so the captured query
            // can be translated via ToScryRequest, and carries the same schema stamp — here taken
            // from the introspection the explorer just fetched.
            builder.AppendLine(
                $$"""
                    public const string SchemaStamp = "{{introspection.SchemaStamp}}";

                    global::Scry.ScryClient client;

                    public ScryQuery(global::Scry.ScryClient client)
                    {
                        this.client = client;
                        client.SchemaStamp = SchemaStamp;
                    }
                """);
            foreach (var source in introspection.Sources)
            {
                // Mirrors the generator's entry point, scalar member list included, so a snippet without
                // a Select produces the same wire request a generated client would.
                var members = string.Join(
                    ", ",
                    ScalarMembers(introspection.Types.Single(_ => _.Model == source.Model), introspection)
                        .Select(Literal));
                builder.Append(Obsolete(source.Obsolete, indent: "    "));
                builder.AppendLine($"    public global::System.Linq.IQueryable<{source.Model}> {source.Name} => client.Source<{source.Model}>({Literal(source.Name)}, [{members}]);");
            }
        }
        else
        {
            // Completion only needs the shape — no Scry.Client dependency.
            foreach (var source in introspection.Sources)
            {
                builder.Append(Obsolete(source.Obsolete, indent: "    "));
                builder.AppendLine($"    public global::System.Linq.IQueryable<{source.Model}> {source.Name} => null!;");
            }
        }

        builder.AppendLine("}");

        return builder.ToString();
    }

    /// <summary>
    /// Whether a member is typed as one of NodaTime's types, which the synthesized source can then not be
    /// compiled without.
    /// </summary>
    public static bool UsesNodaTime(ScryIntrospection introspection) =>
        introspection.Types.Any(type =>
            type.Members.Any(_ =>
                _.TypeDisplay.Contains("global::NodaTime.", StringComparison.Ordinal)));

    // Mirrors ScryGenerator.Declaration: a masked string or byte[] reads as null wherever it is hidden,
    // so it is declared nullable, which its display leaves out.
    static string Declaration(ScryMemberInfo member)
    {
        var name = CSharpIdentifier.Escape(member.Name);
        if (member is {IsMasked: true, TypeDisplay: "string" or "byte[]"})
        {
            return $"    public {member.TypeDisplay}? {name} {{ get; init; }}";
        }

        var initializer = member.NeedsNullDefault ? " = null!;" : "";
        return $"    public {member.TypeDisplay} {name} {{ get; init; }}{initializer}";
    }

    // The scalar members a snippet projects when it writes no Select: declared plus inherited,
    // base-first, matching the generator's own walk so the two produce the same wire request.
    static List<string> ScalarMembers(ScryTypeInfo type, ScryIntrospection introspection)
    {
        var members = new List<string>();
        if (type.Base is { } baseModel &&
            introspection.Types.FirstOrDefault(_ => _.Model == baseModel) is { } baseType)
        {
            members.AddRange(ScalarMembers(baseType, introspection));
        }

        // Attachments are excluded with navigations and collections, matching the generator: no query
        // reads one, so it is not a member a projection can default to.
        var scalars = type.Members
            .Where(_ => _ is {IsNavigation: false, IsCollection: false, IsAttachment: false})
            .Select(_ => _.Name);

        // In the order the model declares them, as the generator walks them, where the server says
        // what that is: the description itself lists them by name.
        if (type.Declared is { } declared)
        {
            scalars = scalars.OrderBy(_ => Position(declared, _));
        }

        members.AddRange(scalars);
        return members;
    }

    // Where a member stands in the declared order; one the order does not name goes last.
    static int Position(IReadOnlyList<string> declared, string member)
    {
        var index = Array.IndexOf([.. declared], member);
        if (index < 0)
        {
            return int.MaxValue;
        }

        return index;
    }

    // Mirrors ScryGenerator.Arguments: the source and its scalar members, plus the key and attachment
    // names for a type carrying one. A type without an attachment emits exactly what it always did.
    static string Arguments(ScryTypeInfo type, ScryIntrospection introspection)
    {
        var source = introspection.Sources.First(_ => _.Model == type.Model).Name;
        var written = string.Join(", ", new[] {source}.Concat(ScalarMembers(type, introspection)).Select(Literal));

        var attachments = Attachments(type, introspection);
        if (attachments.Count == 0)
        {
            return written;
        }

        var attached = string.Join(", ", attachments.Select(Literal));
        if (type.Keys is null)
        {
            return $"{written}, Attachments = new[] {{{attached}}}";
        }

        var keys = string.Join(", ", type.Keys.Select(Literal));
        return $"{written}, Keys = new[] {{{keys}}}, Attachments = new[] {{{attached}}}";
    }

    // Declared plus inherited, like ScalarMembers — an attachment declared on a base is the derived
    // row's too.
    static List<string> Attachments(ScryTypeInfo type, ScryIntrospection introspection)
    {
        var members = new List<string>();
        if (type.Base is { } baseModel &&
            introspection.Types.FirstOrDefault(_ => _.Model == baseModel) is { } baseType)
        {
            members.AddRange(Attachments(baseType, introspection));
        }

        members.AddRange(
            type.Members
                .Where(_ => _.IsAttachment)
                .Select(_ => _.Name));
        return members;
    }

    /// <summary>
    /// Mirrors the generator's <c>[ScrySensitive]</c> emission, so a snippet written in the explorer
    /// makes the same transport choice compiled client code would: the explorer sends what
    /// <c>ToScryRequest</c> produced, and that choice is read off these attributes.
    /// </summary>
    /// <remarks>
    /// Only where the models are executable. The completion-only facade names no Scry.Client type at
    /// all — it exists to give the editor a shape, and it never sends anything.
    /// </remarks>
    static string Sensitive(bool sensitive, bool executable, string indent = "")
    {
        if (sensitive && executable)
        {
            return $"{indent}[global::Scry.ScrySensitive]{Environment.NewLine}";
        }

        return "";
    }

    /// <summary>
    /// Mirrors the generator's <c>[Obsolete]</c> emission, so a snippet written in the explorer warns
    /// on a deprecated source or member exactly where compiled client code would. Null means the model
    /// did not deprecate it; empty means it did, with nothing to add.
    /// </summary>
    static string Obsolete(string? message, string indent = "")
    {
        if (message is null)
        {
            return "";
        }

        var arguments = message.Length == 0 ? "" : $"({Literal(message)})";
        return $"{indent}[global::System.ObsoleteAttribute{arguments}]{Environment.NewLine}";
    }

    // Introspection is fetched over HTTP and compiled in-browser, so every string it contributes is
    // formatted into a literal rather than interpolated between bare quotes.
    static string Literal(string value) =>
        SymbolDisplay.FormatLiteral(value, quote: true);
}
