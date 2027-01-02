sealed partial class Schema
{
    /// <summary>
    /// Refuses a model that would send a NodaTime value from a host that has not said it may. Such a
    /// member was left out of every client before Scry knew its type, and a host told as much may hold
    /// one it never meant to publish. An upgrade that began to answer with it would do so silently, so
    /// the host is asked once, here.
    /// </summary>
    static void EnsureNodaTimeAllowed(Schema schema, ScryOptions options)
    {
        if (options.NodaTime)
        {
            return;
        }

        var members = schema.types.Values
            .SelectMany(
                _ => _.Members.Values,
                (meta, member) => (Name: $"{meta.ClrType.Name}.{member.Name}", member.Target))
            .Where(_ => NodaTypes.Contains(_.Target))
            .ToList();
        if (members.Count > 0)
        {
            throw new($"{Named(members)} a NodaTime type, which Scry would now send to clients. Call UseNodaTime() on ScryOptions to expose NodaTime members, or mark with [QueryIgnore] each one no client may read.");
        }

        var carried = schema.commands.Values
            .SelectMany(
                _ => _.Payload.Concat(_.ResultProperties),
                (meta, property) => (Name: $"{property.DeclaringType!.Name}.{property.Name}", Target: ExposableCollectionElement(property.PropertyType) ?? property.PropertyType))
            .Where(_ => NodaTypes.Contains(_.Target))
            .ToList();
        if (carried.Count > 0)
        {
            throw new($"{Named(carried)} a NodaTime type, which a command carries only where the host says so. Call UseNodaTime() on ScryOptions, or keep the property out of the payload with [CommandIgnore].");
        }
    }

    // Each of them, so that a host is told once and not again at every start, up to a length a message
    // can be read at.
    static string Named(List<(string Name, Type Target)> members)
    {
        const int shown = 10;
        var names = members
            .Select(_ => $"'{_.Name}'")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
        if (names.Count == 1)
        {
            return $"{names[0]} is";
        }

        var listed = string.Join(", ", names.Take(shown));
        if (names.Count > shown)
        {
            return $"{listed} and {names.Count - shown} more are each";
        }

        return $"{listed} are each";
    }
}
