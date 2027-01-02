// The projection a query ends in, and the nested objects it may construct along the way.
sealed partial class QueryTranslator
{
    Projection TranslateProjection(LambdaExpression selector)
    {
        var parameter = selector.Parameters[0];
        var grouped = parameter.Type.IsGenericType &&
                      parameter.Type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

        return selector.Body switch
        {
            NewExpression construction => FromNew(construction, parameter, grouped),
            MemberInitExpression init => FromMemberInit(init, parameter, grouped),
            _ => throw new NotSupportedException("A projection must construct an object (anonymous type, record, or object initializer).")
        };
    }

    Projection FromNew(NewExpression construction, ParameterExpression parameter, bool grouped) =>
        Built(Constructed(construction, parameter, grouped));

    // The members a constructor call contributes, named by the anonymous type's members or the
    // constructor's parameters. A call taking nothing contributes nothing, and is not asked for names
    // it may not have — a struct's default construction records no constructor at all.
    List<ProjectionMember> Constructed(NewExpression construction, ParameterExpression parameter, bool grouped)
    {
        var arguments = construction.Arguments;
        var members = new List<ProjectionMember>(arguments.Count);
        if (arguments.Count == 0)
        {
            return members;
        }

        var names = ProjectionNames(construction);
        for (var i = 0; i < arguments.Count; i++)
        {
            if (TryAttachment(arguments[i], parameter, grouped, [names[i]], prefix: []))
            {
                continue;
            }

            members.Add(new(names[i], ProjectionValue(arguments[i], parameter, grouped, [names[i]])));
        }

        return members;
    }

    // An initializer's members are its constructor's arguments and then its assignments: new
    // Row(_.Id) { Name = _.Name } names both. Reading the assignments alone once dropped the
    // arguments, and the row came back with its Id at default and no error.
    Projection FromMemberInit(MemberInitExpression init, ParameterExpression parameter, bool grouped)
    {
        var members = Constructed(init.NewExpression, parameter, grouped);
        foreach (var binding in init.Bindings)
        {
            if (binding is not MemberAssignment assignment)
            {
                throw new NotSupportedException("Only simple member assignments are supported in a projection.");
            }

            var name = assignment.Member.Name;
            if (members.Any(_ => _.Name == name))
            {
                throw ProjectedTwice(name);
            }

            if (TryAttachment(assignment.Expression, parameter, grouped, [name], prefix: []))
            {
                continue;
            }

            members.Add(new(name, ProjectionValue(assignment.Expression, parameter, grouped, [name])));
        }

        return Built(members);
    }

    static NotSupportedException ProjectedTwice(string name) =>
        new($"'{name}' is projected twice, as a constructor argument and as an initializer assignment. Set it once.");

    // An attachment leaves the wire projection entirely, so a projection of nothing else would reach
    // the server empty. Reported here rather than as the server's own "empty projection", which would
    // read as a wire fault rather than the missing keys it really is.
    static Projection Built(List<ProjectionMember> members)
    {
        if (members.Count != 0)
        {
            return new(members);
        }

        throw new NotSupportedException(
            "A projection of nothing but attachments has no members left to send. Project the row's key beside the attachment — that is what the fetch is keyed by.");
    }

    ProjectionValue ProjectionValue(Expression expression, ParameterExpression parameter, bool grouped, IReadOnlyList<string>? target = null)
    {
        target ??= [];
        // Over a group the row being read is the grouping itself, which TranslateExpr already knows how
        // to read: its Key is the group key and a call taking it is an aggregate. That leaves the two
        // free to compose — _.Sum(_ => _.Amount) / _.Count(), or _.Key.ToUpper().
        if (grouped)
        {
            return new NodeValue(TranslateExpr(expression, parameter));
        }

        // A member that enumerates a collection navigation — Titles = _.Divisions.Select(d => d.Title)
        // .ToList() — returns its elements rather than folding them, as a nested list in the row.
        if (TryCollection(expression, parameter) is { } collection)
        {
            return collection;
        }

        if (IsNested(expression, parameter))
        {
            return TranslateNested(expression, parameter, target);
        }

        return new NodeValue(TranslateExpr(expression, parameter));
    }

    // A member whose value is itself a constructed object is a nested projection into a navigation
    // (e.g. Department = new DepartmentInfo(_.Department.Name)), producing a nested result object.
    // One that reads nothing from the row is not a projection at all — it is a constructed constant
    // such as new DateTime(2026, 1, 1), and is evaluated as one.
    static bool IsNested(Expression expression, ParameterExpression parameter) =>
        expression is NewExpression or MemberInitExpression &&
        ReferencesParameter(expression, parameter);

    /// <summary>
    /// Translates an object constructed inside a row, or inside another such object, into the navigation
    /// it reads and what it reads of it. Its path is read from <paramref name="parameter"/>, whatever it
    /// is nested in: an object holding it rebases it along with everything else it holds.
    /// </summary>
    /// <param name="expression">The object's construction.</param>
    /// <param name="parameter">The row it is read from.</param>
    /// <param name="target">Where it sits in the projected object.</param>
    /// <param name="collection">
    /// The path of the projected collection whose element <paramref name="parameter"/> is, or null where
    /// it is the query's own row.
    /// </param>
    NestedValue TranslateNested(
        Expression expression,
        ParameterExpression parameter,
        IReadOnlyList<string> target,
        IReadOnlyList<string>? collection = null)
    {
        var members = new List<ProjectionMember>();
        foreach (var (name, value) in NestedMembers(expression))
        {
            // An attachment nested inside a projected object reads the same full path it would at the
            // top level, so only where its handle lands differs.
            if (collection is null &&
                TryAttachment(value, parameter, grouped: false, [..target, name], prefix: []))
            {
                continue;
            }

            members.Add(new(name, NestedMember(name, value, parameter, [..target, name], collection)));
        }

        if (members.Count == 0)
        {
            throw new NotSupportedException("A nested projection must have at least one member.");
        }

        // The navigation a nested object descends into is inferred from the member paths it reads —
        // which may sit anywhere inside an expression, not only at its root, so they are collected from
        // the whole tree and then stripped back off it. An object inside it counts by the navigation it
        // reads, as a member does by its path, and so is always a navigation further on.
        var paths = new List<IReadOnlyList<string>>();
        foreach (var member in members)
        {
            switch (member.Value)
            {
                case NodeValue value:
                    CollectPaths(value.Node, paths);
                    break;
                case NestedValue nested:
                    paths.Add(nested.Path);
                    break;
            }
        }

        var prefix = CommonNavigationPrefix(paths);
        if (prefix.Count == 0)
        {
            throw new NotSupportedException(
                "A nested projection must read from a single navigation property (every member sharing, e.g., _.Department), and an object inside it from a navigation of that one (e.g., _.Department.Company).");
        }

        return new(prefix, new([.. members.Select(_ => Rebased(_, prefix.Count))]));
    }

    // What an object inside a row holds: a value, or an object again. Never a list, which a row holds
    // at its top level alone — the server refuses one anywhere else, and a list is refused here by name
    // rather than as the client-side ToList that would otherwise be found in it.
    ProjectionValue NestedMember(
        string name,
        Expression value,
        ParameterExpression parameter,
        IReadOnlyList<string> target,
        IReadOnlyList<string>? collection)
    {
        if (IsNested(value, parameter))
        {
            return TranslateNested(value, parameter, target, collection);
        }

        if (TryCollection(value, parameter) is not null)
        {
            if (collection is null)
            {
                throw new NotSupportedException(
                    $"'{name}' returns a collection inside a nested object. A collection can only be projected at the top level of a projection.");
            }

            throw new NotSupportedException(
                $"'{name}' returns a collection inside an element of '{string.Join('.', collection)}'. An element of a projected collection is a value or an object of values, and cannot hold another collection.");
        }

        var node = TranslateExpr(value, parameter);
        if (collection is not null)
        {
            Correlated(node, collection);
        }

        return new NodeValue(node);
    }

    // A member of a nested object, read from the navigation the object descends into.
    static ProjectionMember Rebased(ProjectionMember member, int prefix) =>
        member with
        {
            Value = member.Value switch
            {
                NodeValue value => new NodeValue(StripPrefix(value.Node, prefix)),
                NestedValue nested => nested with
                {
                    Path = [.. nested.Path.Skip(prefix)]
                },
                var other => other
            }
        };

    static IEnumerable<(string Name, Expression Value)> NestedMembers(Expression expression)
    {
        switch (expression)
        {
            case NewExpression construction:
                var names = ProjectionNames(construction);
                for (var i = 0; i < construction.Arguments.Count; i++)
                {
                    yield return (names[i], construction.Arguments[i]);
                }

                break;

            case MemberInitExpression init:
                // The constructor's arguments first, then the assignments — the same two halves the
                // top-level initializer projection reads.
                var assigned = new HashSet<string>(StringComparer.Ordinal);
                if (init.NewExpression.Arguments.Count > 0)
                {
                    var argumentNames = ProjectionNames(init.NewExpression);
                    for (var i = 0; i < init.NewExpression.Arguments.Count; i++)
                    {
                        assigned.Add(argumentNames[i]);
                        yield return (argumentNames[i], init.NewExpression.Arguments[i]);
                    }
                }

                foreach (var binding in init.Bindings)
                {
                    if (binding is not MemberAssignment assignment)
                    {
                        throw new NotSupportedException("Only simple member assignments are supported in a projection.");
                    }

                    if (!assigned.Add(assignment.Member.Name))
                    {
                        throw ProjectedTwice(assignment.Member.Name);
                    }

                    yield return (assignment.Member.Name, assignment.Expression);
                }

                break;

            default:
                throw new NotSupportedException("A nested projection must construct an object.");
        }
    }

    static string[] ProjectionNames(NewExpression construction)
    {
        if (construction.Members is { } members)
        {
            return members.Select(_ => _.Name).ToArray();
        }

        if (construction.Constructor is { } constructor)
        {
            return constructor.GetParameters()
                .Select(_ => Capitalize(_.Name!))
                .ToArray();
        }

        throw new NotSupportedException("Cannot determine projection member names.");
    }

    static string Capitalize(string name)
    {
        if (name.Length == 0)
        {
            return name;
        }

        return char.ToUpperInvariant(name[0]) + name[1..];
    }
}
