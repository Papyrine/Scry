using System.Globalization;

/// <summary>
/// The server's description of itself, as text made to be read in a diff: a line per source, per
/// member and per enum, and nothing aligned, so that adding one member changes one line.
/// </summary>
/// <remarks>
/// The schema stamp is left out. It is a hash of what is written here, so it would change with every
/// line and say nothing the lines do not.
/// </remarks>
static class ContractText
{
    public static string Render(ScryIntrospection description)
    {
        var builder = new StringBuilder();
        var invariant = CultureInfo.InvariantCulture;

        builder.AppendLine("limits");
        builder.AppendLine(invariant, $"  wire version: {description.Version}");
        builder.AppendLine(invariant, $"  endpoint: {description.QueryEndpoint}");
        builder.AppendLine(invariant, $"  largest page: {description.MaxPageSize}");
        builder.AppendLine(invariant, $"  longest query in a URL: {description.QueryUrlLimit}");
        builder.AppendLine(invariant, $"  sql preview: {(description.SqlPreview ? "on" : "off")}");

        builder.AppendLine();
        builder.AppendLine("sources");
        foreach (var source in description.Sources)
        {
            builder.Append(invariant, $"  {source.Name}: {source.Kind.ToLowerInvariant()} of {source.Model}");
            Obsolete(builder, source.Obsolete);
            builder.AppendLine();
        }

        foreach (var type in description.Types)
        {
            builder.AppendLine();
            builder.Append(invariant, $"type {type.Model}");
            if (type.Base is { } parent)
            {
                builder.Append(invariant, $" : {parent}");
            }

            if (type.Keys is {Count: > 0} keys)
            {
                builder.Append(invariant, $", key {string.Join(" + ", keys)}");
            }

            if (type.IsSensitive)
            {
                builder.Append(", sensitive");
            }

            Obsolete(builder, type.Obsolete);
            builder.AppendLine();
            Members(builder, type.Members);
        }

        foreach (var enumeration in description.Enums)
        {
            builder.AppendLine();
            builder.Append(invariant, $"enum {enumeration.Name} : {enumeration.Underlying}");
            if (enumeration.IsFlags)
            {
                builder.Append(", flags");
            }

            builder.AppendLine();
            for (var i = 0; i < enumeration.Values.Count; i++)
            {
                builder.Append(invariant, $"  {enumeration.Values[i]}");
                if (enumeration.Constants is { } constants)
                {
                    builder.Append(invariant, $" = {constants[i]}");
                }

                builder.AppendLine();
            }
        }

        foreach (var command in description.Commands)
        {
            builder.AppendLine();
            builder.Append(invariant, $"command {command.Name}");
            if (command.Target is { } target)
            {
                builder.Append(invariant, $" on {target}");
            }

            if (command.Keys is {Count: > 0} keys)
            {
                builder.Append(invariant, $", by {string.Join(" + ", keys)}");
            }

            Obsolete(builder, command.Obsolete);
            builder.AppendLine();
            Members(builder, command.Properties);
            if (command.Result is { } result)
            {
                builder.AppendLine(invariant, $"  answers {result.Name}");
                Members(builder, result.Properties, "    ");
            }
        }

        if (description.Capabilities is {Count: > 0} capabilities)
        {
            builder.AppendLine();
            builder.AppendLine("capabilities");
            foreach (var capability in capabilities)
            {
                builder.Append(invariant, $"  {capability.Name}");
                if (capability.Target is { } target)
                {
                    builder.Append(invariant, $" on {target}");
                }

                Obsolete(builder, capability.Obsolete);
                builder.AppendLine();
            }
        }

        return builder.ToString();
    }

    static void Members(StringBuilder builder, IReadOnlyList<ScryMemberInfo> members, string indent = "  ")
    {
        foreach (var member in members)
        {
            builder.Append(indent);
            builder.Append(member.Name);
            builder.Append(": ");
            builder.Append(Display(member.TypeDisplay));
            if (member.IsNavigation && !member.IsCollection)
            {
                builder.Append(", navigation");
            }

            if (member.IsAttachment)
            {
                builder.Append(", attachment");
                if (member.ContentType is { } contentType)
                {
                    builder.Append(" of ");
                    builder.Append(contentType);
                }
            }

            if (member.IsSensitive)
            {
                builder.Append(", sensitive");
            }

            if (member.IsCapability)
            {
                builder.Append(", capability");
                if (member.Command is { } command)
                {
                    builder.Append(" of ");
                    builder.Append(command);
                }
            }

            Obsolete(builder, member.Obsolete);
            builder.AppendLine();
        }
    }

    static void Obsolete(StringBuilder builder, string? reason)
    {
        if (reason is null)
        {
            return;
        }

        builder.Append(", obsolete");
        if (reason.Length > 0)
        {
            builder.Append(" (");
            builder.Append(reason);
            builder.Append(')');
        }
    }

    // A display is written for the compiler: fully qualified, so that generated code means the same
    // thing wherever it lands. A reader wants the short form.
    static string Display(string display) =>
        display
            .Replace("global::System.Collections.Generic.IReadOnlyList<", "list of <", StringComparison.Ordinal)
            .Replace("global::System.", "", StringComparison.Ordinal);
}
