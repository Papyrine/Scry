sealed partial class Schema
{
    /// <summary>
    /// Every masked member, named as its owner and member, with the policy settled for it: what the
    /// startup check confirms can be built before a query asks it.
    /// </summary>
    internal IEnumerable<(string Member, Type Policy)> MaskPolicies =>
        types.Values.SelectMany(_ => _.Members.Values
            .Where(member => member.Mask is not null)
            .Select(member => ($"{_.ClrType.Name}.{member.Name}", member.Mask!.Value.Policy)));

    /// <summary>
    /// Settles the policy behind every <c>[Masked]</c> member: the host's, from
    /// <see cref="ScryOptions.AddMaskPolicy{TEntity, TPolicy}"/>, registered against the member's type or
    /// the nearest base that has one, else the attribute's. Refuses a masked member left with none, one
    /// that cannot read as null, and a registration naming a member the model does not mark.
    /// </summary>
    static void BuildMasks(Schema schema, ScryOptions options)
    {
        foreach (var ((entity, name), policy) in options.MaskPolicies)
        {
            if (!schema.types.TryGetValue(entity, out var meta))
            {
                throw new($"ScryOptions.AddMaskPolicy<{entity.Name}, {policy.Name}> names a member of '{entity.Name}', which is not opted in, so no query reads it.");
            }

            if (!meta.Members.TryGetValue(name, out var member))
            {
                throw new($"ScryOptions.AddMaskPolicy<{entity.Name}, {policy.Name}> names '{entity.Name}.{name}', which is not a member a query reads.");
            }

            if (!member.Masked)
            {
                throw new($"ScryOptions.AddMaskPolicy<{entity.Name}, {policy.Name}> names '{entity.Name}.{name}', which the model does not mark [Masked]. Mark it in the model: a client is generated from the model alone, and the marking is what generates it with room for the null the member reads as where it is hidden.");
            }
        }

        foreach (var meta in schema.types.Values)
        {
            var keys = DeriveKeys(meta);
            foreach (var member in meta.Members.Values)
            {
                if (!member.Masked)
                {
                    continue;
                }

                EnsureMaskable(schema, meta, member, keys);
                var policy = MaskPolicyOf(meta.ClrType, member, options) ??
                             throw new($"'{meta.ClrType.Name}.{member.Name}' is [Masked] with no mask policy, so nothing says who may read it. Name one in the attribute, [Masked<...>], or attach one with ScryOptions.AddMaskPolicy, implementing IMaskPolicy<{meta.ClrType.Name}>.");
                var entity = MaskPolicy.EntityFor(policy, meta.ClrType) ??
                             throw new($"Mask policy '{policy.Name}' on '{meta.ClrType.Name}.{member.Name}' {Implements(policy)}, which '{meta.ClrType.Name}' does not derive from. A mask policy is written against the type declaring the member, or one of its bases: implement IMaskPolicy<{meta.ClrType.Name}>.");
                member.Mask = new(policy, entity);
            }
        }
    }

    static string Implements(Type policy)
    {
        if (MaskPolicy.Entities(policy).ToList() is {Count: > 0} entities)
        {
            return $"implements IMaskPolicy<T> for {string.Join(" and ", entities.Select(_ => _.Name))}";
        }

        return "does not implement IMaskPolicy<T>";
    }

    // The host's registration for the member's type or its nearest base, ahead of the attribute's, as an
    // attachment policy is chosen. The marking is read first either way, so a member marked twice is
    // refused whoever supplies the policy.
    static Type? MaskPolicyOf(Type type, Member member, ScryOptions options)
    {
        var marked = MarkedPolicy(type, member);
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (options.MaskPolicies.TryGetValue((candidate, member.Name), out var registered))
            {
                return registered;
            }
        }

        return marked;
    }

    // The policy named by the nearest declaration that marks the member, along the chain reflection's
    // inherit walk reads. Walked here rather than asked of reflection, because [Masked] and
    // [Masked<TPolicy>] are two attribute types to it: where a base carries one and an override the
    // other, it would hand back both rather than the override's.
    static Type? MarkedPolicy(Type type, Member member)
    {
        foreach (var declaration in Declarations(member.ClrProperty))
        {
            var marks = declaration.AttributesOf<IMasked>(inherit: false).ToList();
            if (marks.Count == 0)
            {
                continue;
            }

            if (marks.Count > 1)
            {
                throw new($"'{type.Name}.{member.Name}' carries [Masked] twice. Mark it once: [Masked<TPolicy>] names its mask policy, and a bare [Masked] leaves the policy to ScryOptions.AddMaskPolicy.");
            }

            return marks[0].Policy;
        }

        return null;
    }

    // What a masked member reads as where it is hidden — null, no row, no elements — has to be something
    // the member can be, and something nothing else depends on.
    static void EnsureMaskable(Schema schema, TypeMeta meta, Member member, List<Member> keys)
    {
        var name = $"{meta.ClrType.Name}.{member.Name}";
        if (member.Kind == MemberKind.Attachment)
        {
            throw new($"'{name}' is both [Masked] and an [Attachment]. No query reads an attachment's value, so there is nothing to mask: its attachment policy decides who may fetch it.");
        }

        if (keys.Contains(member))
        {
            throw new($"'{name}' is [Masked], but it is '{meta.ClrType.Name}''s key, which cannot read as null: a row is told apart by it, and paging, attachments, commands and the disclosure record all read it. Mask the members it identifies instead.");
        }

        if (member.Kind == MemberKind.Navigation &&
            schema.complexTypes.Contains(member.Target))
        {
            throw new($"'{name}' is [Masked], but it is a [QueryableComplex] member, which is a value the row holds rather than a row of its own. Mask the members of '{member.Target.Name}' that need it.");
        }
    }

    /// <summary>
    /// The types whose rows can read a masked member: the types declaring one, and every type reaching
    /// one of those through a navigation or a collection, or narrowing to one with <c>OfType</c>.
    /// </summary>
    HashSet<Type> ReachingMasks()
    {
        var reaching = types.Values
            .Where(_ => _.Members.Values.Any(_ => _.Masked))
            .Select(_ => _.ClrType)
            .ToHashSet();
        bool grew;
        do
        {
            grew = false;
            foreach (var meta in types.Values)
            {
                if (reaching.Contains(meta.ClrType))
                {
                    continue;
                }

                if (meta.Members.Values.Any(_ => _.Kind is MemberKind.Navigation or MemberKind.Collection && reaching.Contains(_.Target)) ||
                    reaching.Any(_ => _.IsSubclassOf(meta.ClrType)))
                {
                    reaching.Add(meta.ClrType);
                    grew = true;
                }
            }
        } while (grew);

        return reaching;
    }
}
