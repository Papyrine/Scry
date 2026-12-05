sealed partial class Schema
{
    Dictionary<string, CapabilityMeta> capabilities = new(StringComparer.Ordinal);

    public bool TryGetCapability(string name, [MaybeNullWhen(false)] out CapabilityMeta capability) =>
        capabilities.TryGetValue(name, out capability);

    /// <summary>Every capability, ordered by name.</summary>
    internal IEnumerable<CapabilityMeta> Capabilities =>
        capabilities.Values.OrderBy(_ => _.Name, StringComparer.Ordinal);

    /// <summary>
    /// Reads every <c>[Capability]</c> class in the model assembly: its name, target and policy. A
    /// targeted one's two members are added to the target and every type deriving from it, as a
    /// command's are. Then refuses a name the generated client would declare twice, across the commands
    /// and the capabilities both.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>MetadataModelReader.ReadCapabilities</c>, which refuses the same
    /// declarations; the policy is the server's alone, and is checked here only.
    /// </remarks>
    static void BuildCapabilities(Schema schema, ScryOptions options)
    {
        var found = options.ModelAssembly.GetTypes()
            .Select(_ => (Type: _, Attribute: _.GetCustomAttribute<CapabilityAttribute>(inherit: false)))
            .Where(_ => _.Attribute is not null)
            .Select(_ => (_.Type, Attribute: _.Attribute!, Name: Named(_.Attribute!.Name, _.Type.Name)))
            .OrderBy(_ => _.Name, StringComparer.Ordinal)
            .ToList();

        foreach (var registered in options.CapabilityPolicies.Keys)
        {
            if (found.All(_ => _.Type != registered))
            {
                throw new($"A capability policy is registered for '{registered.Name}', which carries no [Capability]. Opt the class in, or remove the registration.");
            }
        }

        foreach (var (type, attribute, name) in found)
        {
            if (!CSharpIdentifier.IsValid(name))
            {
                throw new($"The capability name '{name}' on '{type.Name}' cannot be written as a C# member name. It is what the generated facade's 'Can' and 'WhyNot' properties are named after, so it has to be one C# can express. Set [Capability(Name = \"...\")] to a plain identifier that is not a reserved keyword.");
            }

            if (schema.commands.TryGetValue(name, out var command))
            {
                throw new($"The capability '{type.Name}' and the command '{command.ClrType.Name}' are both named '{name}'. A capability and a command share one set of names — each adds 'Can{name}' and 'WhyNot{name}' to the facade — so set a distinct Name on one of them.");
            }

            if (schema.capabilities.TryGetValue(name, out var claimed))
            {
                throw new($"Two capabilities are named '{name}': '{claimed.ClrType.Name}' and '{type.Name}'. Set a distinct [Capability(Name = \"...\")] on one of them.");
            }

            ScrySource? target = null;
            if (attribute.Target is { } targetType)
            {
                if (!schema.sourcesByType.TryGetValue(targetType, out var source) ||
                    source.Kind != SourceKind.Entity)
                {
                    throw new($"'{type.Name}' is a capability decided for '{targetType.Name}', which is not a [Queryable] entity. A targeted capability is decided row by row, as a targeted command is, so its target has to be an opted-in entity.");
                }

                target = source;
            }

            var policy = options.CapabilityPolicies.GetValueOrDefault(type) ??
                         attribute.Policy ??
                         throw new($"'{type.Name}' is a capability with no policy, so nothing decides it. Set [Capability(Policy = typeof(...))] to an ICapabilityPolicy<{type.Name}>, or attach one with ScryOptions.AddCapabilityPolicy.");
            var rows = CapabilityPolicy.RowsEntity(policy, type);
            if (rows is not null &&
                (target is null || !rows.IsAssignableFrom(target.ClrType)))
            {
                var why = target is null
                    ? "it is untargeted, so there are no rows for it to decide"
                    : $"'{target.ClrType.Name}' does not derive from '{rows.Name}'";
                throw new($"Capability policy '{policy.Name}' decides rows of '{rows.Name}' for '{type.Name}', but {why}. Write the row interface against the capability's target, or one of its bases.");
            }

            if (target is not null)
            {
                AddCapability(schema, target.ClrType, [Member.Capability(name), Member.Refusal(name)], type, "capability");
            }

            schema.capabilities[name] = new(name, type, policy)
            {
                Target = target,
                PolicyRows = rows,
                Obsolete = ObsoleteOf(type)
            };
        }

        EnsureGeneratedNamesDistinct(schema);
    }

    /// <summary>Projects the capabilities into the introspection contract, or null where there are none.</summary>
    List<ScryCapabilityInfo>? DescribeCapabilities()
    {
        if (capabilities.Count == 0)
        {
            return null;
        }

        return
        [
            .. Capabilities.Select(_ => new ScryCapabilityInfo(_.Name)
            {
                Target = _.Target?.Name,
                Obsolete = _.Obsolete
            })
        ];
    }
}
