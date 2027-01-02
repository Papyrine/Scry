/// <summary>
/// Rebinds a validated query AST onto real CLR <see cref="Expression"/> trees over the server's
/// entity types. This is the only place CLR types are introduced — always from the schema, never
/// from the wire.
/// </summary>
/// <remarks>
/// <c>sources</c> resolves a named source, already policy-filtered, for a node that reads one — a
/// membership test against another source. Null where no such node can occur, which makes the
/// omission a rejection rather than an unfiltered read. <c>navigations</c> is the same idea for a
/// member path that steps into a policied source, and is omitted on the same terms.
/// <c>capabilities</c> decides a capability member for the call; where it is omitted a capability reads
/// as false, which is the answer that grants nothing. <c>disclosure</c> is told what each member was
/// read for and which rows a projection reaches, where the disclosure audit is on; where it is off
/// there is none, and nothing is told. <c>masks</c> decides where each masked member is shown for the
/// call; where it is omitted a masked member is shown nowhere, the answer that discloses nothing.
/// </remarks>
[SuppressMessage("Performance", "CA1822:Mark members as static")]
sealed class ExpressionBuilder(
    Schema schema,
    ScryOptions options,
    Func<string, IQueryable>? sources = null,
    NavigationPolicy? navigations = null,
    CapabilityContext? capabilities = null,
    DisclosurePlanner? disclosure = null,
    MaskContext? masks = null)
{
    // Says what members are read for from here until Leave is handed what this returns. Build
    // re-enters itself — an aggregate builds a predicate, a projection leaf builds an aggregate — so
    // what a member is being read for is whatever the innermost of these said.
    ScryDisclosureFieldUse Enter(ScryDisclosureFieldUse use)
    {
        if (disclosure is null)
        {
            return use;
        }

        var outer = disclosure.Use;
        disclosure.Use = use;
        return outer;
    }

    void Leave(ScryDisclosureFieldUse outer) =>
        disclosure?.Use = outer;

    // What a fold inside the current position reads its values for: folded into something returned,
    // they left as an aggregate; folded into a filter, they were read as everything in a filter is.
    ScryDisclosureFieldUse Folded()
    {
        if (disclosure is null ||
            disclosure.Use == ScryDisclosureFieldUse.Returned)
        {
            return ScryDisclosureFieldUse.Aggregated;
        }

        return disclosure.Use;
    }

    /// <summary>Builds a predicate lambda <c>TElement =&gt; bool</c>.</summary>
    public LambdaExpression BuildPredicate(Node predicate, Type type)
    {
        var parameter = Expression.Parameter(type, "e");
        var outer = Enter(ScryDisclosureFieldUse.Read);
        var body = BuildCondition(predicate, parameter);
        Leave(outer);
        return Expression.Lambda(EnsureCondition(body), parameter);
    }

    /// <summary>
    /// Builds what is read as a condition: a predicate, a conditional's test, an operand of AndAlso,
    /// OrElse or Not.
    /// </summary>
    /// <remarks>
    /// A boolean read through a policied navigation arrives widened to <c>bool?</c>: a row the policy
    /// hides reads as SQL NULL, and a projection's shaper has to be able to carry that. A condition
    /// shapes nothing, so it reads the boolean through the widening — exactly what it reads off an
    /// optional navigation the row does not have. A value that is itself a <c>bool?</c> — an optional
    /// member, a conditional over one — is read as true where it is true. The one C# that sends such a
    /// member as a bare condition is <c>.Value</c>, which the client drops as it drops every unwrapping
    /// of an optional, and which EF translates to the column itself; comparing the value against true
    /// says the same thing on both sides, as the column against 1 in SQL and, in memory, as false
    /// where the value is absent rather than a fault on the unwrap.
    /// </remarks>
    Expression BuildCondition(Node node, Expression row)
    {
        var built = Build(node, row, typeof(bool));
        if (built is UnaryExpression {NodeType: ExpressionType.Convert, Operand: var read} &&
            built.Type == typeof(bool?) &&
            read.Type == typeof(bool))
        {
            return read;
        }

        // A bare null constant is no condition, and stays refused as one.
        if (built.Type == typeof(bool?) &&
            built is not ConstantExpression)
        {
            return Expression.Equal(built, Expression.Constant(true, typeof(bool?)));
        }

        return built;
    }

    // A predicate that is not a condition — a bare text member as a Where — would fail only when the
    // executor binds Queryable.Where over it, as a fault rather than a rejection.
    static Expression EnsureCondition(Expression body)
    {
        if (body.Type != typeof(bool))
        {
            throw new ScryValidationException($"A predicate must be a condition; this one is a '{body.Type.Name}'.");
        }

        return body;
    }

    /// <summary>
    /// Builds the selector a flatten applies: <c>TElement =&gt; IEnumerable&lt;TChild&gt;</c>, reading the
    /// named collection navigation off the row.
    /// </summary>
    public (LambdaExpression Selector, Type Element) BuildCollectionSelector(IReadOnlyList<string> path, Type type)
    {
        var parameter = Expression.Parameter(type, "e");
        var outer = Enter(ScryDisclosureFieldUse.Traversed);
        var collection = BuildMemberAccess(parameter, path);
        Leave(outer);
        var element = Schema.CollectionElement(collection.Type) ??
                      throw new ScryValidationException($"'{string.Join('.', path)}' is not a collection.");

        // The rows are the collection's from here on, and a member read off one is still a member of
        // the row that held the collection where the elements are no source of their own.
        disclosure?.Flattened(element, disclosure.LastElement);

        // The lambda is typed to return IEnumerable<T> so the Queryable.SelectMany overload binds
        // regardless of how the navigation is declared. The delegate type carries that, rather than a
        // Convert around the body — a conversion node stops EF expanding the navigation at all.
        var selector = Expression.Lambda(
            QueryComposition.Close(typeof(Func<,>), type, QueryComposition.Close(typeof(IEnumerable<>), element)),
            collection,
            parameter);
        return (selector, element);
    }

    /// <summary>Builds a key selector lambda <c>TElement =&gt; TKey</c>.</summary>
    /// <param name="key">The key.</param>
    /// <param name="type">The row it is read off.</param>
    /// <param name="asked">
    /// Whether the key is one the query named. A page's tiebreak is the server's own addition, and
    /// is no part of what the disclosure audit records the query as having read.
    /// </param>
    public LambdaExpression BuildKeySelector(Node key, Type type, bool asked = true)
    {
        var parameter = Expression.Parameter(type, "e");
        var outer = Enter(ScryDisclosureFieldUse.Read);
        var unasked = Unasked(!asked);
        var body = Build(key, parameter, null);
        Asked(unasked);
        Leave(outer);
        return Expression.Lambda(body, parameter);
    }

    // Stops the disclosure audit being told about what is read from here until Asked is handed what
    // this returns: the server's own additions to a query, which the query did not ask for.
    bool Unasked(bool unasked = true)
    {
        if (disclosure is null)
        {
            return false;
        }

        var outer = disclosure.Suspended;
        disclosure.Suspended = outer || unasked;
        return outer;
    }

    void Asked(bool outer) =>
        disclosure?.Suspended = outer;

    // The keys the current query grouped by, in order, once more than one — what a member read inside
    // a grouped projection or a HAVING predicate is resolved against. Null while a single key is in
    // scope, where every such read means the whole key and no matching is needed.
    IReadOnlyList<Node>? compositeKeys;

    /// <summary>
    /// Builds the key selector for a <c>GroupBy</c>. Several keys are projected into a
    /// <see cref="DistinctRow"/> carrying its member mappings, which is what lets the provider
    /// decompose the key into columns and group on them; a bare shaped row has no equality to group by.
    /// </summary>
    public LambdaExpression BuildGroupKeySelector(IReadOnlyList<Node> keys, Type type)
    {
        if (keys.Count == 1)
        {
            compositeKeys = null;
            disclosure?.BeginKey();
            var single = BuildKeySelector(keys[0], type);
            disclosure?.Grouped([disclosure.EndKey()]);
            return single;
        }

        var parameter = Expression.Parameter(type, "e");
        var outer = Enter(ScryDisclosureFieldUse.Read);
        var values = new List<Expression>(keys.Count);
        var read = new List<DisclosurePlanner.KeyRead>(keys.Count);
        foreach (var key in keys)
        {
            // What each key read is remembered apart, so that a grouped projection returning one of
            // them returns the members that one was made from and not its neighbours'.
            disclosure?.BeginKey();
            values.Add(Build(key, parameter, null));
            if (disclosure is not null)
            {
                read.Add(disclosure.EndKey());
            }
        }

        disclosure?.Grouped(read);
        Leave(outer);
        var row = DistinctRow.ByArity[values.Count - 1].MakeGenericType([..values.Select(_ => _.Type)]);
        var (constructor, members) = DistinctRow.Describe(row);

        compositeKeys = keys;
        return Expression.Lambda(Expression.New(constructor, values, members), parameter);
    }

    /// <summary>
    /// Builds a selector <c>TElement =&gt; object[]</c> projecting the requested scalar leaves, plus a
    /// shape describing how to fold the array back into (possibly nested) JSON.
    /// </summary>
    /// <param name="projection">What the query selects.</param>
    /// <param name="type">The row it selects from.</param>
    /// <param name="identified">
    /// Whether a projected row is a row of the source, so that the disclosure audit may read its key
    /// beside it. False for a projection about to be deduplicated: a key column would change which
    /// rows the database calls distinct.
    /// </param>
    public ProjectionPlan BuildProjection(Projection projection, Type type, bool identified = true)
    {
        var parameter = Expression.Parameter(type, "e");
        var leaves = new List<Expression>();
        var shape = new List<IReadOnlyList<string>>();
        var binary = new List<bool>();
        var leftOut = new List<bool>();
        var elements = new List<IReadOnlyList<string>?>();
        if (identified)
        {
            disclosure?.Begin(parameter);
        }

        Flatten(projection, parameter, [], leaves, shape, binary, leftOut: leftOut, elements: elements);
        var entities = Reached(leaves, identified);
        var selector = Expression.Lambda(ToObjectArray(leaves), parameter);
        return new(selector, shape, Normalize(binary), entities, Normalize(leftOut), Normalize(elements));
    }

    // Plans without a collection of rows — the common case — carry null, the one check the writers
    // branch on.
    static List<IReadOnlyList<string>?>? Normalize(List<IReadOnlyList<string>?> elements)
    {
        if (elements.Any(_ => _ is not null))
        {
            return elements;
        }

        return null;
    }

    // How many reads of what the disclosure audit leaves out the planner has seen: a leaf whose
    // building moved it holds what was left out.
    int LeftOutSeen => disclosure?.LeftOutSeen ?? 0;

    // A leaf of the default projection, noted as left out where reading it was.
    void AddLeaf(ParameterExpression parameter, TypeMeta meta, Member member, List<Expression> leaves, List<bool> leftOut)
    {
        var before = LeftOutSeen;
        leaves.Add(Leaf(parameter, meta, member));
        leftOut.Add(LeftOutSeen > before);
    }

    // The keys of the rows a projection reached, appended after every leaf that is written.
    IReadOnlyList<DisclosureSlot>? Reached(List<Expression> leaves, bool identified = true)
    {
        if (!identified)
        {
            return null;
        }

        return disclosure?.End(leaves);
    }

    /// <summary>
    /// Builds a page selector <c>TElement =&gt; object[]</c> whose leading slots are the requested (or
    /// default) projection leaves and whose trailing <c>KeyCount</c> slots are the ordering-key values.
    /// One materialization then yields both the shaped rows and the key values of the first and the last
    /// of them (for the cursors either way). <c>Shape</c> describes only the leading projection slots.
    /// </summary>
    public (LambdaExpression Selector, IReadOnlyList<IReadOnlyList<string>> Shape, IReadOnlyList<bool>? BinarySlots, int KeyCount, IReadOnlyList<DisclosureSlot>? Entities, IReadOnlyList<bool>? LeftOut, IReadOnlyList<IReadOnlyList<string>?>? Elements) BuildPageProjection(
        Projection? projection,
        IReadOnlyList<SeekKey> keys,
        Type type)
    {
        var parameter = Expression.Parameter(type, "e");
        var leaves = new List<Expression>();
        var shape = new List<IReadOnlyList<string>>();
        var binary = new List<bool>();
        var leftOut = new List<bool>();
        var elements = new List<IReadOnlyList<string>?>();
        disclosure?.Begin(parameter);

        if (projection is null)
        {
            if (!schema.TryGetType(type, out var meta))
            {
                throw new ScryValidationException($"Type '{schema.WireName(type)}' is not queryable.");
            }

            foreach (var member in meta.Members.Values.Where(_ => _.Kind is MemberKind.Scalar or MemberKind.Capability))
            {
                AddLeaf(parameter, meta, member, leaves, leftOut);
                shape.Add([member.Name]);
                binary.Add(member.BinaryTransfer);
                elements.Add(null);
            }
        }
        else
        {
            Flatten(projection, parameter, [], leaves, shape, binary, leftOut: leftOut, elements: elements);
        }

        // Trailing slots: the ordering-key values, used only to build the page's cursors. Read
        // for the server's own use, so no part of what the query is recorded as having read — the
        // ordering that named them was.
        var unasked = Unasked();
        foreach (var key in keys)
        {
            leaves.Add(Build(key.Key, parameter, null));
        }

        Asked(unasked);

        // After the cursor's slots, which are found by counting on from the shape's.
        var entities = Reached(leaves);
        var selector = Expression.Lambda(ToObjectArray(leaves), parameter);
        return (selector, shape, Normalize(binary), keys.Count, entities, Normalize(leftOut), Normalize(elements));
    }

    /// <summary>
    /// Builds the keyset seek predicate <c>TElement =&gt; bool</c> that resumes past a cursor:
    /// <c>OR_i ( AND_{j&lt;i} (k_j == c_j)  AND  (k_i &gt; c_i for ascending, k_i &lt; c_i for descending) )</c>,
    /// with each of the last comparisons the other way round for the rows before it. The keys are the
    /// (already validated) ordering members plus the appended primary key; the values are the decoded
    /// cursor constants, rebound against each key's real type.
    /// </summary>
    public LambdaExpression BuildSeekPredicate(
        IReadOnlyList<SeekKey> keys,
        IReadOnlyList<ConstNode> values,
        Type type,
        bool back)
    {
        var parameter = Expression.Parameter(type, "e");

        // The keys are the ordering's, already recorded where the ordering was built, and the
        // server's own tiebreak, which was never asked for.
        var unasked = Unasked();
        Expression? disjunction = null;
        for (var i = 0; i < keys.Count; i++)
        {
            // Nothing lies past this key's value, so only a later key can tell a row apart from the
            // cursor's. The tiebreaker is never null, and so always leaves a term.
            if (Past(keys[i], values[i], parameter, back) is not { } strict)
            {
                continue;
            }

            Expression? conjunction = null;
            for (var j = 0; j < i; j++)
            {
                var equal = Same(keys[j], values[j], parameter);
                conjunction = conjunction is null ? equal : Expression.AndAlso(conjunction, equal);
            }

            var term = conjunction is null ? strict : Expression.AndAlso(conjunction, strict);
            disjunction = disjunction is null ? term : Expression.OrElse(disjunction, term);
        }

        Asked(unasked);
        return Expression.Lambda(disjunction!, parameter);
    }

    // A key level with the cursor's. A null there is a null constant, which the provider writes as the
    // test for null it has to be.
    BinaryExpression Same(SeekKey key, ConstNode value, ParameterExpression parameter)
    {
        var left = Build(key.Key, parameter, null);
        var right = BuildCursorConstant(value, left.Type);
        Coerce(ref left, ref right);
        return Expression.Equal(left, right);
    }

    // A key past the cursor's, the way the page is read: the key's own direction, or the other where
    // the page is the one before. Null is compared with nothing in SQL, so where the key can be null
    // the rows holding one are asked for by name, and only when they lie that way.
    //
    // Null where nothing lies past the value, which is a null at the end being read towards.
    Expression? Past(SeekKey key, ConstNode value, ParameterExpression parameter, bool back)
    {
        var left = Build(key.Key, parameter, null);
        var greater = key.Descending == back;
        if (key.Nulls is not { } nulls)
        {
            return Compare(left, value, parameter, greater);
        }

        var none = Expression.Constant(null, left.Type);
        var towardsNull = greater == (nulls == ScryNullOrder.Last);
        if (value.Value is null)
        {
            return towardsNull ? null : Expression.NotEqual(left, none);
        }

        var comparison = Compare(left, value, parameter, greater);
        if (towardsNull)
        {
            return Expression.OrElse(Expression.Equal(left, none), comparison);
        }

        // A comparison made by a method has an answer for null in .NET, or throws, where the database
        // has none. Said outright, so the predicate takes the same rows wherever it is evaluated.
        if (left.Type == typeof(string) ||
            ComparesByMethod(left.Type))
        {
            return Expression.AndAlso(Expression.NotEqual(left, none), comparison);
        }

        return comparison;
    }

    // A strict inequality between an ordering key and a cursor value. Strings compare via
    // string.Compare so EF translates them to a SQL relational comparison under the column collation
    // (matching the ORDER BY).
    BinaryExpression Compare(Expression left, ConstNode value, ParameterExpression parameter, bool greater)
    {
        var right = BuildCursorConstant(value, left.Type);

        // Ordinally over an in-memory source, which is how its ordering compares text.
        if (left.Type == typeof(string))
        {
            var compare = InMemory(parameter) ? stringCompareOrdinal : stringCompare;
            return Strictly(Expression.Call(compare, left, right), Expression.Constant(0), greater);
        }

        // A type with no relational operator of its own — a Guid, a bool — is compared through its
        // CompareTo, which the provider translates to the same relational comparison the ORDER BY
        // uses. Expression.GreaterThan would refuse the type outright.
        if (ComparesByMethod(left.Type))
        {
            var type = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
            var compareTo = Method(type, nameof(IComparable.CompareTo), type);
            if (compareTo is null ||
                right.Type != type)
            {
                throw new ScryValidationException($"'{type.Name}' cannot be a paging key.");
            }

            var held = left.Type == type ? left : Expression.Property(left, nameof(Nullable<>.Value));
            return Strictly(Expression.Call(held, compareTo, right), Expression.Constant(0), greater);
        }

        Coerce(ref left, ref right);

        // Enums do not carry relational operators through Expression; compare their underlying value.
        if ((Nullable.GetUnderlyingType(left.Type) ?? left.Type) is {IsEnum: true} enumeration)
        {
            var number = Enum.GetUnderlyingType(enumeration);
            if (left.Type != enumeration)
            {
                number = QueryComposition.Close(typeof(Nullable<>), number);
            }

            left = Expression.Convert(left, number);
            right = Expression.Convert(right, number);
        }

        return Strictly(left, right, greater);
    }

    static BinaryExpression Strictly(Expression left, Expression right, bool greater)
    {
        if (greater)
        {
            return Expression.GreaterThan(left, right);
        }

        return Expression.LessThan(left, right);
    }

    static bool ComparesByMethod(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying != typeof(string) &&
               !underlying.IsEnum &&
               !HasRelationalOperators(underlying);
    }

    /// <summary>
    /// Builds a cursor's value against the key it seeks past. A wire constant's build, except for an
    /// enum: a cursor spells one by its number — the column can hold a value the enum does not
    /// declare, whose name is its number anyway — and that number is read back here, where
    /// <see cref="ParseValue"/> refuses one.
    /// </summary>
    /// <remarks>
    /// The wire rule stands for a client's constants, and is not weakened by this: an undefined number
    /// there would match nothing, or match a flags member by bits nobody named. A cursor is minted by
    /// this server and sealed under its key, so the number is one the server itself read off a row,
    /// which a client can neither write nor alter. A name is still read, for a cursor minted before
    /// enum keys were spelled this way.
    /// </remarks>
    Expression BuildCursorConstant(ConstNode value, Type key)
    {
        var underlying = Nullable.GetUnderlyingType(key) ?? key;
        if (value.Value is not { } text ||
            value.Tag == ClrTypeTag.Null ||
            !underlying.IsEnum)
        {
            return BuildConstant(value, key, row: null);
        }

        object parsed;
        try
        {
            parsed = Enum.Parse(underlying, schema.ResolveEnumValue(underlying, text));
        }
        // A name the model no longer declares: a cursor minted under another model by a server
        // sharing this one's key. Refused as the same text in a predicate would be.
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            throw new ScryValidationException($"'{text}' is not a value of enum '{underlying.Name}'.");
        }

        return Parameterization.Parameterize(parsed, underlying);
    }

    /// <summary>
    /// Whether a cursor can seek past a key of this type — that is, whether <see cref="Compare"/>
    /// can express "greater than" for it. Asked before a cursor is issued, so a page never hands out
    /// a cursor the page it asks for could not honour.
    /// </summary>
    public static bool CanSeek(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string) ||
            underlying.IsEnum ||
            HasRelationalOperators(underlying))
        {
            return true;
        }

        return Method(underlying, nameof(IComparable.CompareTo), underlying) is not null;
    }

    // The types Expression.GreaterThan accepts: the numeric primitives and char, which have the
    // operator built in, and the structs that define it themselves (DateTime, decimal, TimeSpan, …).
    static bool HasRelationalOperators(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsPrimitive && underlying != typeof(bool))
        {
            return true;
        }

        return Method(underlying, "op_GreaterThan", underlying, underlying) is not null;
    }

    /// <summary>
    /// A public method of <paramref name="owner"/> named so, taking the argument types given — none,
    /// one, or two — or null where there is none. Resolved once per shape: the owner is a type the
    /// wire decides, so these cannot be static fields like the file's other lookups, and a reflection
    /// scan per node per request is what a cache here saves.
    /// </summary>
    static MethodInfo? Method(Type owner, string name, Type? first = null, Type? second = null) =>
        methods.GetOrAdd((owner, name, first, second), Lookup);

    static ConcurrentDictionary<(Type Owner, string Name, Type? First, Type? Second), MethodInfo?> methods = new();

    static MethodInfo? Lookup((Type Owner, string Name, Type? First, Type? Second) key)
    {
        Type[] parameters = key.First is null
            ? []
            : key.Second is null
                ? [key.First]
                : [key.First, key.Second];
        return key.Owner.GetMethod(key.Name, parameters);
    }

    // The one-argument overload of a method whose argument type is the owner's to decide — AddDays
    // takes an int on DateOnly and a double on DateTime.
    static MethodInfo? Unary(Type owner, string name) =>
        unaryMethods.GetOrAdd(
            (owner, name),
            key => key.Owner.GetMethods().FirstOrDefault(_ => _.Name == key.Name && _.GetParameters().Length == 1));

    static ConcurrentDictionary<(Type Owner, string Name), MethodInfo?> unaryMethods = new();

    // A public property of the owner named so, or null where there is none. Resolved once per
    // pairing, as a method is: the owner is a type the wire decides, and a pairing that has no
    // property is remembered too, so refusing one costs what answering one does.
    internal static PropertyInfo? Property(Type owner, string name) =>
        properties.GetOrAdd((owner, name), key => key.Owner.GetProperty(key.Name));

    static ConcurrentDictionary<(Type Owner, string Name), PropertyInfo?> properties = new();

    /// <summary>
    /// Builds a default projection of every allow-listed scalar member of the source. Only reached for
    /// a request that named no members: a generated client always sends an explicit projection, so its
    /// response keys are its own names rather than the server's.
    /// </summary>
    public ProjectionPlan BuildDefaultProjection(Type type, bool identified = true)
    {
        if (!schema.TryGetType(type, out var meta))
        {
            throw new ScryValidationException($"Type '{schema.WireName(type)}' is not queryable.");
        }

        var parameter = Expression.Parameter(type, "e");
        var leaves = new List<Expression>();
        var shape = new List<IReadOnlyList<string>>();
        var binary = new List<bool>();
        if (identified)
        {
            disclosure?.Begin(parameter);
        }

        var leftOut = new List<bool>();
        foreach (var member in meta.Members.Values.Where(_ => _.Kind is MemberKind.Scalar or MemberKind.Capability))
        {
            AddLeaf(parameter, meta, member, leaves, leftOut);
            shape.Add([member.Name]);
            binary.Add(member.BinaryTransfer);
        }

        var entities = Reached(leaves, identified);
        var selector = Expression.Lambda(ToObjectArray(leaves), parameter);
        return new(selector, shape, Normalize(binary), entities, Normalize(leftOut));
    }

    // A scalar of the row read off it, or a capability decided for it.
    Expression Leaf(ParameterExpression row, TypeMeta meta, Member member)
    {
        disclosure?.Leaf(row, meta, member);
        if (member.Kind == MemberKind.Capability)
        {
            // Returned: a refusal that shows a value of the row hands it back with the row.
            var outer = Enter(ScryDisclosureFieldUse.Returned);
            var capability = Capability(member, row);
            Leave(outer);
            return capability;
        }

        var value = Expression.Property(row, member.ClrProperty);
        if (member.Masked)
        {
            return ShownOnly(value, Visible(member, row));
        }

        return value;
    }

    // Where a masked member is shown, for the row an expression reads. Without a context to ask its
    // policy — a context that cannot — it is shown nowhere, which discloses nothing.
    Expression Visible(Member member, Expression owner)
    {
        if (masks is null)
        {
            return CapabilityContext.Fixed(false);
        }

        return masks.Visible(member, owner);
    }

    // A value read only where it is shown, and as null everywhere else: a value type widened to carry
    // the null, as one read through a policy is.
    static Expression ShownOnly(Expression value, Expression shown) =>
        Masking.ShownOnly(Widened(value), shown);

    // A collection's elements only where it is shown, and none everywhere else. The condition is the
    // row's, not the element's, so a count of it is zero and a test of it false where it is hidden.
    static Expression ShownOnly(Expression collection, Type element, Expression shown) =>
        Expression.Call(
            QueryComposition.Close(enumerableWhere, element),
            collection,
            Expression.Lambda(shown, Expression.Parameter(element, "_")));

    static Expression? Both(Expression? first, Expression? second)
    {
        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        return Expression.AndAlso(first, second);
    }

    // A capability's value for the row an expression reads. Without a context to decide it — a context
    // that cannot ask a policy — it reads as false, which grants nothing, and its refusal as the default.
    Expression Capability(Member member, Expression owner)
    {
        if (capabilities is null)
        {
            if (member.IsRefusal)
            {
                return CapabilityContext.Fixed(options.DefaultRefusal);
            }

            return CapabilityContext.Fixed(false);
        }

        return capabilities.Evaluate(member, owner, ReasonValue);
    }

    /// <summary>
    /// A value of the row a refusal's reason shows, read as a query of that member would read it:
    /// allow-listed, under its mask, and told to the disclosure audit as read for whatever the refusal
    /// is read for. A member no query of the row may read is the policy's mistake, not the caller's, so
    /// it fails the call as the server's own.
    /// </summary>
    public Expression ReasonValue(Expression owner, PropertyInfo property)
    {
        if (ReasonMember(owner.Type, property) is not { } member)
        {
            // Not an InvalidOperationException, which Build reads as the client's expression failing.
            throw new(Unshowable(owner.Type, property));
        }

        return BuildMemberAccess(owner, [member.Name]);
    }

    /// <summary>The member of a row of <paramref name="owner"/> a reason shows, or null where no query of the row may read it.</summary>
    public Member? ReasonMember(Type owner, PropertyInfo property)
    {
        if (schema.TryGetType(owner, out var meta) &&
            meta.TryGetMember(property.Name, out var member) &&
            member.Kind == MemberKind.Scalar)
        {
            return member;
        }

        return null;
    }

    /// <summary>Why a reason may not show <paramref name="property"/> of a row of <paramref name="owner"/>.</summary>
    public string Unshowable(Type owner, PropertyInfo property) =>
        $"A refusal reason shows '{property.Name}' of '{schema.WireName(owner)}', which no query of it may read. A reason shows only members of its row that a query of the row could return.";

    /// <summary>
    /// Builds a join's result selector <c>(TOuter, TInner) =&gt; object[]</c>, plus the shape describing
    /// its slots. The join projects straight to the shaped row, so the joined pair never becomes an
    /// element type of its own — which is what keeps every later operator single-rooted.
    /// </summary>
    /// <remarks>
    /// Under a left join the inner row can be absent, so a non-nullable value read from that side is
    /// widened to its nullable form; without that the shaper would fault materializing a SQL NULL.
    /// </remarks>
    public (LambdaExpression Selector, IReadOnlyList<IReadOnlyList<string>> Shape, IReadOnlyList<bool>? BinarySlots, IReadOnlyList<DisclosureSlot>? Entities, IReadOnlyList<bool>? LeftOut) BuildJoinProjection(
        IReadOnlyList<JoinMember> members,
        Type outerType,
        Type innerType,
        JoinKind kind)
    {
        var outer = Expression.Parameter(outerType, "o");

        // A group join pairs each outer row with the matching inner rows, so its result selector takes
        // the group rather than a row — and the only thing the projection may do with it is aggregate.
        var grouped = kind == JoinKind.Group;
        var inner = Expression.Parameter(
            grouped ? QueryComposition.Close(typeof(IEnumerable<>), innerType) : innerType,
            "i");
        var leaves = new List<Expression>(members.Count);
        var shape = new List<IReadOnlyList<string>>(members.Count);
        var binary = new List<bool>(members.Count);
        var leftOut = new List<bool>(members.Count);

        // A joined row is read from a row of each side, and is recorded as both. The side an outer
        // join can leave unmatched is a row that may not be there; a group's rows are folded away.
        disclosure?.Begin(outer, optional: kind == JoinKind.Right);
        if (!grouped)
        {
            disclosure?.Begin(inner, "inner", optional: kind == JoinKind.Left);
        }

        var reading = Enter(ScryDisclosureFieldUse.Returned);
        foreach (var member in members)
        {
            var before = LeftOutSeen;
            if (member.Aggregate is { } aggregate)
            {
                leaves.Add(BuildAggregate(aggregate, inner, innerType));
                shape.Add([member.Name]);
                binary.Add(false);
                leftOut.Add(LeftOutSeen > before);
                continue;
            }

            Expression root = member.Side == JoinSide.Outer ? outer : inner;
            var leaf = BuildMemberAccess(root, member.Path);
            leftOut.Add(LeftOutSeen > before);
            binary.Add(IsBinaryPath(member.Path, member.Side == JoinSide.Outer ? outerType : innerType));

            // A side the join can leave unmatched yields SQL NULL, so a non-nullable value read from
            // it is widened; without that the shaper faults materializing the null.
            var optional = member.Side == JoinSide.Inner
                ? kind == JoinKind.Left
                : kind == JoinKind.Right;

            if (optional &&
                leaf.Type.IsValueType &&
                Nullable.GetUnderlyingType(leaf.Type) is null)
            {
                leaf = Expression.Convert(leaf, QueryComposition.Close(typeof(Nullable<>), leaf.Type));
            }

            leaves.Add(leaf);
            shape.Add([member.Name]);
        }

        Leave(reading);
        var entities = Reached(leaves);
        return (Expression.Lambda(ToObjectArray(leaves), outer, inner), shape, Normalize(binary), entities, Normalize(leftOut));
    }

    /// <summary>
    /// Builds a join key selector. Both sides must produce the same key type for the provider to join
    /// on, so a nullable difference between them is reconciled here rather than faulting.
    /// </summary>
    public (LambdaExpression Outer, LambdaExpression Inner) BuildJoinKeys(
        Node outerKey,
        Type outerType,
        Node innerKey,
        Type innerType)
    {
        // Read to decide which rows meet, and for nothing else.
        var outer = Enter(ScryDisclosureFieldUse.Read);
        var keys = JoinKeys(outerKey, outerType, innerKey, innerType);
        Leave(outer);
        return keys;
    }

    (LambdaExpression Outer, LambdaExpression Inner) JoinKeys(
        Node outerKey,
        Type outerType,
        Node innerKey,
        Type innerType)
    {
        var outerParameter = Expression.Parameter(outerType, "o");
        var innerParameter = Expression.Parameter(innerType, "i");

        // A composite key builds one DistinctRow per side — the typed row a composite GroupBy key
        // already uses — whose member-wise equality is what the provider decomposes into per-part
        // comparisons. Each pair of parts is reconciled exactly as a single key would be.
        if (outerKey is CompositeKeyNode outerParts &&
            innerKey is CompositeKeyNode innerParts)
        {
            var outerValues = new List<Expression>(outerParts.Parts.Count);
            var innerValues = new List<Expression>(innerParts.Parts.Count);
            for (var index = 0; index < outerParts.Parts.Count; index++)
            {
                var outerValue = Build(outerParts.Parts[index], outerParameter, null);
                var innerValue = Build(innerParts.Parts[index], innerParameter, null);
                Coerce(ref outerValue, ref innerValue);
                if (outerValue.Type != innerValue.Type)
                {
                    throw new ScryValidationException(
                        $"Join keys must have the same type, but part {index + 1} was '{outerValue.Type.Name}' and '{innerValue.Type.Name}'.");
                }

                outerValues.Add(outerValue);
                innerValues.Add(innerValue);
            }

            var row = DistinctRow.ByArity[outerValues.Count - 1].MakeGenericType([..outerValues.Select(_ => _.Type)]);
            var (constructor, members) = DistinctRow.Describe(row);

            return (
                Expression.Lambda(Expression.New(constructor, outerValues, members), outerParameter),
                Expression.Lambda(Expression.New(constructor, innerValues, members), innerParameter));
        }

        var outerBody = Build(outerKey, outerParameter, null);
        var innerBody = Build(innerKey, innerParameter, null);

        Coerce(ref outerBody, ref innerBody);
        if (outerBody.Type != innerBody.Type)
        {
            throw new ScryValidationException(
                $"Join keys must have the same type, but were '{outerBody.Type.Name}' and '{innerBody.Type.Name}'.");
        }

        return (
            Expression.Lambda(outerBody, outerParameter),
            Expression.Lambda(innerBody, innerParameter));
    }

    /// <summary>
    /// Builds a selector projecting into a <see cref="DistinctRow"/> — one typed property per leaf —
    /// plus the shape those leaves fold back into. This is what lets a deduplicated projection be
    /// ordered, paged or counted: the shaped <c>object[]</c> row has no equality or ordering of its own.
    /// Returns null when the projection has more leaves than there are row arities.
    /// </summary>
    /// <remarks>
    /// The member mappings passed to <see cref="Expression.New(ConstructorInfo,IEnumerable{Expression},IEnumerable{MemberInfo})"/>
    /// are the point of the whole thing. Without them a provider sees an opaque constructor call and
    /// cannot decompose the projection into columns, so it can neither push it into a subquery to count
    /// it nor order by one of its members — which is exactly how a plain record behaves, and why one
    /// is not enough on its own.
    /// </remarks>
    public (LambdaExpression Selector, IReadOnlyList<IReadOnlyList<string>> Shape, IReadOnlyList<bool>? BinarySlots, IReadOnlyList<bool>? LeftOut)? BuildDistinctRow(
        Projection projection,
        Type type)
    {
        var parameter = Expression.Parameter(type, "e");
        var leaves = new List<Expression>();
        var shape = new List<IReadOnlyList<string>>();
        var binary = new List<bool>();
        var leftOut = new List<bool>();
        Flatten(projection, parameter, [], leaves, shape, binary, leftOut: leftOut);

        if (leaves.Count == 0 ||
            leaves.Count > DistinctRow.ByArity.Length)
        {
            return null;
        }

        var row = DistinctRow.ByArity[leaves.Count - 1].MakeGenericType([..leaves.Select(_ => _.Type)]);
        var (constructor, members) = DistinctRow.Describe(row);

        return (Expression.Lambda(Expression.New(constructor, leaves, members), parameter), shape, Normalize(binary), Normalize(leftOut));
    }

    /// <summary>
    /// Reads a <see cref="DistinctRow"/>'s values back out, in projection order. This runs per row,
    /// so the property reads are compiled once per closed row type — kept for a bounded number of
    /// them, since a request chooses the closing — rather than reflected per value.
    /// </summary>
    public static object?[] ReadDistinctRow(object row) =>
        distinctReaders.GetOrAdd(row.GetType(), DistinctReader)(row);

    static BoundedTypeCache<Func<object, object?[]>> distinctReaders = new(1024);

    static Func<object, object?[]> DistinctReader(Type type)
    {
        var row = Expression.Parameter(typeof(object), "row");
        var typed = Expression.Convert(row, type);

        var values = DistinctRow.Describe(type).Values
            .Select(Expression (_) => Expression.Convert(Expression.Property(typed, _), typeof(object)))
            .ToArray();

        return Expression.Lambda<Func<object, object?[]>>(Expression.NewArrayInit(typeof(object), values), row)
            .Compile();
    }

    /// <summary>Builds a key selector over a <see cref="DistinctRow"/> for the leaf at <paramref name="index"/>.</summary>
    public static LambdaExpression BuildDistinctRowKey(Type row, int index)
    {
        var parameter = Expression.Parameter(row, "r");
        return Expression.Lambda(Expression.Property(parameter, DistinctRow.Describe(row).Values[index]), parameter);
    }

    /// <summary>
    /// Builds a selector for a projection of exactly one member, typed as that member rather than
    /// boxed into the <c>object[]</c> a shaped row uses. The validator guarantees the shape; this is
    /// what lets a deduplicated sequence be folded to a scalar.
    /// </summary>
    public LambdaExpression BuildSingleValueSelector(Projection projection, Type type)
    {
        var parameter = Expression.Parameter(type, "e");
        var leaves = new List<Expression>();
        Flatten(projection, parameter, [], leaves, []);
        if (leaves.Count != 1)
        {
            throw new ScryValidationException("Expected a projection of exactly one member.");
        }

        return Expression.Lambda(leaves[0], parameter);
    }

    /// <summary>
    /// Builds a grouped selector <c>IGrouping&lt;TKey,TElement&gt; =&gt; object[]</c> over a single key,
    /// supporting the group key and aggregate members. <c>folded</c> says the projection is counted
    /// or probed rather than returned: nothing of it is sent then, so the disclosure audit is not told
    /// it was read — the grouping and the filter over it were, where they were built.
    /// </summary>
    public ProjectionPlan BuildGroupProjection(Projection projection, Type element, Type key, bool folded = false)
    {
        var groupingType = QueryComposition.Close(typeof(IGrouping<,>), key, element);
        var parameter = Expression.Parameter(groupingType, "g");
        var leaves = new List<Expression>(projection.Members.Count);
        var shape = new List<IReadOnlyList<string>>(projection.Members.Count);
        var leftOut = new List<bool>(projection.Members.Count);

        var unasked = Unasked(folded);
        foreach (var member in projection.Members)
        {
            if (member.Value is not NodeValue value)
            {
                throw new ScryValidationException("Unsupported grouped projection member.");
            }

            // Reading the group is what Build already does when the row is a grouping.
            var before = LeftOutSeen;
            var outer = Enter(ScryDisclosureFieldUse.Returned);
            leaves.Add(Box(Build(value.Node, parameter, null)));
            Leave(outer);
            leftOut.Add(LeftOutSeen > before);
            shape.Add([member.Name]);
        }

        Asked(unasked);
        var selector = Expression.Lambda(Expression.NewArrayInit(typeof(object), leaves), parameter);
        return new(selector, shape, builtLeftOut: Normalize(leftOut));
    }

    void Flatten(
        Projection projection,
        Expression root,
        IReadOnlyList<string> jsonPrefix,
        List<Expression> leaves,
        List<IReadOnlyList<string>> shape,
        List<bool>? binary = null,
        bool policied = false,
        List<bool>? leftOut = null,
        List<IReadOnlyList<string>?>? elements = null,
        Expression? shown = null)
    {
        foreach (var member in projection.Members)
        {
            var jsonPath = jsonPrefix.Append(member.Name).ToArray();
            switch (member.Value)
            {
                // A leaf is any validated scalar expression, not only a member path — the same
                // vocabulary a predicate is built from, rooted at whatever part of the row this
                // projection level describes. Under a navigation read through a policy the row it
                // describes may be absent, so a value-typed leaf is widened to carry that null,
                // exactly as a flat path through the same navigation is. Under a masked navigation
                // the row is shown only where the mask allows, and every leaf read off it with it.
                case NodeValue value:
                    var before = LeftOutSeen;
                    var returning = Enter(ScryDisclosureFieldUse.Returned);
                    var leaf = Build(value.Node, root, null);
                    Leave(returning);
                    leftOut?.Add(LeftOutSeen > before);
                    if (policied)
                    {
                        leaf = Widened(leaf);
                    }

                    if (shown is not null)
                    {
                        leaf = ShownOnly(leaf, shown);
                    }

                    leaves.Add(leaf);
                    shape.Add(jsonPath);
                    binary?.Add(value.Node is MemberNode memberNode && IsBinaryPath(memberNode.Path, root.Type));
                    elements?.Add(null);
                    break;

                case NestedValue nested:
                    var stepping = Enter(ScryDisclosureFieldUse.Traversed);
                    var navTarget = BuildMemberAccess(root, nested.Path, out var throughPolicy, out var throughMask);
                    Leave(stepping);
                    Flatten(nested.Projection, navTarget, jsonPath, leaves, shape, binary, policied || throughPolicy, leftOut, elements, Both(shown, throughMask));
                    break;

                // A collection the row holds, returned as a list in the slot: the elements the
                // database answers the correlated subquery with, each a value or an object array
                // the writer names from the plan. Only a plan that carries those names can hold one.
                case CollectionValue collection:
                    if (elements is null)
                    {
                        throw new ScryValidationException("A projected collection is not supported in this position.");
                    }

                    var opening = LeftOutSeen;
                    leaves.Add(BuildCollection(collection, root, out var names, shown));
                    leftOut?.Add(LeftOutSeen > opening);
                    shape.Add(jsonPath);
                    binary?.Add(false);
                    elements.Add(names);
                    break;

                default:
                    throw new ScryValidationException("Unsupported projection member.");
            }
        }
    }

    /// <summary>
    /// Rebinds a projected collection onto the <see cref="Enumerable"/> calls EF translates into a
    /// correlated subquery whose rows come back as a list: the collection, narrowed by its predicate,
    /// with each element selected as one value or as one <c>object[]</c> of values, whose member
    /// names <paramref name="names"/> carries for the writer. Under a masked navigation, <paramref name="shown"/>
    /// is where it is shown, and the collection holds no elements anywhere else.
    /// </summary>
    Expression BuildCollection(CollectionValue collection, Expression row, out IReadOnlyList<string>? names, Expression? shown = null)
    {
        // The collection's own name is traversed, as a nested object's navigation is: what is returned
        // is read off its elements, below.
        var traversing = Enter(ScryDisclosureFieldUse.Traversed);
        var source = BuildMemberAccess(row, collection.Path);
        Leave(traversing);
        var of = disclosure?.LastElement ?? default;
        var element = Schema.CollectionElement(source.Type) ??
                      throw new ScryValidationException($"'{string.Join('.', collection.Path)}' is not a collection.");

        // Read off the row as the column itself, before anything narrows it: a masked collection is
        // narrowed already, by the path.
        var column = source is MemberExpression;
        if (shown is not null)
        {
            source = ShownOnly(source, element, shown);
            column = false;
        }

        if (collection.Predicate is { } filter)
        {
            source = Expression.Call(
                QueryComposition.Close(enumerableWhere, element),
                source,
                ElementLambda(filter, element, typeof(bool), ScryDisclosureFieldUse.Read, of));
        }

        // A collection of values returned whole is the column itself: EF projects a primitive
        // collection as it is, where a Select of each element back to itself over one faults in its
        // shaper. One narrowed by a mask is no longer the column, and is selected as a filtered one is.
        if (column &&
            collection.Predicate is null &&
            collection.Projection is null &&
            collection.Selector is ElementNode)
        {
            names = null;
            return source;
        }

        var parameter = Expression.Parameter(element, "x");
        if (of.Source is not null)
        {
            disclosure?.Element(parameter, of);
        }

        var returning = Enter(ScryDisclosureFieldUse.Returned);
        Expression body;
        if (collection.Projection is { } projection)
        {
            var parts = new List<Expression>(projection.Members.Count);
            var named = new List<string>(projection.Members.Count);
            foreach (var member in projection.Members)
            {
                if (member.Value is not NodeValue value)
                {
                    throw new ScryValidationException("An element of a projected collection is a flat object of values.");
                }

                parts.Add(Box(Build(value.Node, parameter, null)));
                named.Add(member.Name);
            }

            body = Expression.NewArrayInit(typeof(object), parts);
            names = named;
        }
        else
        {
            body = Build(collection.Selector ?? throw new ScryValidationException("A projected collection needs a selector."), parameter, null);
            names = null;
        }

        Leave(returning);

        var selected = Expression.Call(
            QueryComposition.Close(enumerableSelect, element, body.Type),
            source,
            Expression.Lambda(body, parameter));
        return Expression.Call(QueryComposition.Close(enumerableToList, body.Type), selected);
    }

    /// <summary>
    /// Whether a projection leaf's path terminates at a <c>[BinaryTransfer]</c> member. Only such
    /// leaves divert to a binary part: a computed value (a conditional, a coalesce) has no owning
    /// member to consult, so it stays base64 and slot classification is static per plan.
    /// </summary>
    bool IsBinaryPath(IReadOnlyList<string> path, Type root)
    {
        var type = root;
        Member? member = null;
        foreach (var segment in path)
        {
            var owner = Nullable.GetUnderlyingType(type) ?? type;
            if (!schema.TryGetType(owner, out var meta) ||
                !meta.TryGetMember(segment, out member))
            {
                return false;
            }

            type = member.Type;
        }

        return member is {BinaryTransfer: true};
    }

    // Plans without a binary slot — the common case — carry null, the one check the writers branch on.
    static List<bool>? Normalize(List<bool> binary)
    {
        if (binary.Contains(true))
        {
            return binary;
        }

        return null;
    }

    /// <summary>
    /// Builds the selector for a whole-sequence aggregate, typed so the aggregate is one the provider
    /// can actually run: <c>Min</c>/<c>Max</c> select a nullable so an empty sequence yields null
    /// instead of faulting, and <c>Sum</c>/<c>Average</c> widen the member to the nearest numeric type
    /// with a <see cref="Queryable"/> overload (the wire says which member to fold, never which CLR
    /// type to fold it as).
    /// </summary>
    public LambdaExpression BuildAggregateSelector(Node selector, Type type, AggregateFn function)
    {
        var parameter = Expression.Parameter(type, "e");
        var outer = Enter(ScryDisclosureFieldUse.Aggregated);
        var body = Build(selector, parameter, null);
        Leave(outer);

        if (function is AggregateFn.Min or AggregateFn.Max)
        {
            if (body.Type.IsValueType &&
                Nullable.GetUnderlyingType(body.Type) is null)
            {
                body = Expression.Convert(body, QueryComposition.Close(typeof(Nullable<>), body.Type));
            }
        }
        else
        {
            body = PromoteForFold(body, function.ToString());
        }

        return Expression.Lambda(body, parameter);
    }

    // Sum and Average fold as the numeric types the LINQ overloads exist for, and no others: a
    // narrower member widens to the smallest that holds every value, and one that is not numeric at
    // all — an enum, a char — is refused rather than left to fail the overload lookup. The same
    // widening whether the fold is a terminal, a grouped aggregate, or one over a collection.
    static Expression PromoteForFold(Expression body, string function)
    {
        var promoted = PromoteNumeric(body.Type) ??
                       throw new ScryValidationException($"'{function}' is not supported over '{body.Type.Name}'.");
        if (promoted == body.Type)
        {
            return body;
        }

        return Expression.Convert(body, promoted);
    }

    // The numeric types Queryable.Sum/Average have overloads for. Narrower members widen to the
    // smallest of them that holds every value; anything not numeric has no aggregate at all.
    static Type? PromoteNumeric(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var value = underlying ?? type;

        // An enum reports its underlying number's type code, and is not a number: it travels by name,
        // and a total of its values would answer nothing anyone asked.
        if (value.IsEnum)
        {
            return null;
        }

        var promoted = Type.GetTypeCode(value) switch
        {
            TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 => typeof(int),
            TypeCode.UInt32 or TypeCode.Int64 => typeof(long),
            TypeCode.UInt64 or TypeCode.Decimal => typeof(decimal),
            TypeCode.Single => typeof(float),
            TypeCode.Double => typeof(double),
            _ => null
        };

        if (promoted is null)
        {
            return null;
        }

        if (underlying is null)
        {
            return promoted;
        }

        return QueryComposition.Close(typeof(Nullable<>), promoted);
    }

    /// <summary>
    /// Builds one expression against the row it reads. When that row is an
    /// <see cref="IGrouping{TKey,TElement}"/> — a <c>HAVING</c> predicate or a grouped projection — the
    /// same two nodes mean something else: a member path is the key the query grouped by, and an
    /// aggregate folds the group's rows. Both are read off the row's own type, so nothing has to be
    /// threaded through the recursion.
    /// </summary>
    Expression Build(Node node, Expression row, Type? expected)
    {
        try
        {
            return node switch
            {
                GroupKeyNode key when IsGrouping(row.Type) => BuildGroupKeyAt(key.Index, row),
                MemberNode member when IsGrouping(row.Type) => BuildGroupKey(member, row),
                AggregateNode aggregate when IsGrouping(row.Type) =>
                    BuildAggregate(aggregate, (ParameterExpression)row, row.Type.GetGenericArguments()[1]),
                MemberNode member => BuildMemberAccess(row, member.Path),
                ElementNode => BuildElement(row),
                ConstNode constant => BuildConstant(constant, expected, row),
                BinaryNode binary => BuildBinary(binary, row),
                UnaryNode unary => BuildUnary(unary, row),
                CallNode call => BuildCall(call, row),
                ConditionalNode conditional => BuildConditional(conditional, row),
                SubqueryNode subquery => BuildSubquery(subquery, row),
                CollateNode collate => BuildCollate(collate, row),
                InSourceNode inSource => BuildInSource(inSource, row),

                // A group key or an aggregate outside a grouping, and a composite key anywhere but a
                // join key, which JoinOp builds itself. The validator refuses all three, so reaching
                // here is a defect rather than a request.
                GroupKeyNode or AggregateNode or CompositeKeyNode =>
                    throw new ScryValidationException($"Unsupported expression '{node.GetType().Name}'.")
            };
        }
        // The validator resolves every member and checks every shape, but not every pairing of types:
        // an AndAlso over text, a Not over a number, a condition whose test is a name, a coalesce of a
        // number with text. Those the expression tree refuses as it is built, with one of these two.
        // The query is the client's, so each is a rejection, never a fault — and caught here, at the
        // one place every node passes through, rather than at each operator that could raise it.
        catch (InvalidOperationException exception)
        {
            throw new ScryValidationException($"The expression cannot be built as written: {exception.Message}");
        }
        catch (ArgumentException exception)
        {
            throw new ScryValidationException($"The expression cannot be built as written: {exception.Message}");
        }
    }

    /// <summary>
    /// Reads the row itself, which is what an element node names inside a subquery over a collection of
    /// values. No CLR type is introduced — the expression is the parameter the caller already built.
    /// </summary>
    /// <remarks>
    /// The validator has already refused an element node anywhere the row is not a value; the check is
    /// repeated because this is the one node whose meaning depends entirely on what it is read against,
    /// and reaching an entity here would silently name the whole row.
    /// </remarks>
    static Expression BuildElement(Expression row)
    {
        if (!Schema.IsScalar(row.Type))
        {
            throw new ScryValidationException("An element can only be read inside a subquery over a collection of values.");
        }

        return row;
    }

    /// <summary>
    /// Rebinds a question about a collection navigation onto the <see cref="Enumerable"/> call EF
    /// translates into a correlated subquery. The inner predicate and selector are lambdas over the
    /// collection's element, so they are built against a parameter of that type rather than the row.
    /// </summary>
    MethodCallExpression BuildSubquery(SubqueryNode subquery, Expression row)
    {
        // The collection is folded to one value, so its own name is read the way that value is: as
        // an aggregate where the value is returned, and as a filter reads where it is not.
        var folded = Folded();
        var outer = Enter(folded);
        var collection = BuildMemberAccess(row, subquery.Path);
        Leave(outer);
        var of = disclosure?.LastElement ?? default;
        var element = Schema.CollectionElement(collection.Type) ??
                      throw new ScryValidationException($"'{string.Join('.', subquery.Path)}' is not a collection.");

        // All takes its predicate directly; for everything else a predicate narrows the collection
        // first, which is what lets Count and the aggregates carry one at all.
        var source = collection;
        if (subquery.Predicate is { } filter &&
            subquery.Function != SubqueryFn.All)
        {
            source = Expression.Call(
                QueryComposition.Close(enumerableWhere, element),
                source,
                ElementLambda(filter, element, typeof(bool), ScryDisclosureFieldUse.Read, of));
        }

        switch (subquery.Function)
        {
            case SubqueryFn.Any:
                return Expression.Call(QueryComposition.Close(enumerableAny, element), source);

            case SubqueryFn.All:
                return Expression.Call(
                    QueryComposition.Close(enumerableAll, element),
                    source,
                    ElementLambda(subquery.Predicate!, element, typeof(bool), ScryDisclosureFieldUse.Read, of));

            case SubqueryFn.Count:
                return Expression.Call(QueryComposition.Close(enumerableCount, element), source);
        }

        var parameter = Expression.Parameter(element, "x");
        disclosure?.Element(parameter, of);
        var selecting = Enter(folded);
        var body = Build(subquery.Selector!, parameter, null);
        Leave(selecting);

        // Min/Max over an empty collection is SQL NULL, so the selected value is made nullable rather
        // than faulting when a row has no elements.
        if (subquery.Function is SubqueryFn.Min or SubqueryFn.Max)
        {
            if (body.Type.IsValueType &&
                Nullable.GetUnderlyingType(body.Type) is null)
            {
                body = Expression.Convert(body, QueryComposition.Close(typeof(Nullable<>), body.Type));
            }
        }
        else
        {
            body = PromoteForFold(body, subquery.Function.ToString());
        }

        var selector = Expression.Lambda(body, parameter);
        return subquery.Function switch
        {
            SubqueryFn.Sum => Expression.Call(SumOrAverage("Sum", element, body.Type), source, selector),
            SubqueryFn.Average => Expression.Call(SumOrAverage("Average", element, body.Type), source, selector),
            SubqueryFn.Min => MinOrMax("Min", element, source, selector, InMemory(row)),
            SubqueryFn.Max => MinOrMax("Max", element, source, selector, InMemory(row)),
            _ => throw new ScryValidationException($"Unsupported subquery function '{subquery.Function}'.")
        };
    }

    /// <summary>
    /// Reads a string under a configured collation, which is what makes the comparisons wrapping it
    /// case-sensitive or not. The collation name comes from server options and is the one value here
    /// that reaches the SQL as text rather than as a parameter — which is exactly why a request names
    /// only the sensitivity it wants.
    /// </summary>
    MethodCallExpression BuildCollate(CollateNode collate, Expression row)
    {
        var target = Build(collate.Target, row, typeof(string));
        var collation = collate.Match switch
        {
            StringMatch.CaseSensitive => options.CaseSensitiveCollation,
            StringMatch.CaseInsensitive => options.CaseInsensitiveCollation,
            _ => null
        };

        if (collation is null)
        {
            throw new ScryValidationException($"This server has no {collate.Match} collation configured.");
        }

        if (collateMethod is null)
        {
            throw new ScryValidationException(
                "Collation requires a relational provider; this model is not backed by one.");
        }

        return Expression.Call(
            QueryComposition.Close(collateMethod, target.Type),
            Expression.Constant(EF.Functions),
            target,
            Expression.Constant(collation));
    }

    // Resolved by name rather than referenced: a collation is a relational concept, and Scry.Server
    // itself depends only on EF Core proper, so a non-relational model simply cannot offer it.
    static MethodInfo? collateMethod = Type
        .GetType("Microsoft.EntityFrameworkCore.RelationalDbFunctionsExtensions, Microsoft.EntityFrameworkCore.Relational")
        ?.GetMethod("Collate");

    /// <summary>
    /// Rebinds membership of a set drawn from another source onto <c>Contains</c> over that source's
    /// query, which EF translates to <c>IN (SELECT …)</c>. The source arrives already policy-filtered,
    /// so the set can only hold rows the caller could have queried directly.
    /// </summary>
    MethodCallExpression BuildInSource(InSourceNode inSource, Expression row)
    {
        if (sources is null)
        {
            throw new ScryValidationException("A membership test against another source is not available here.");
        }

        var inner = sources(inSource.Root);
        var element = inner.ElementType;

        // The other source's members decide the answer and are no part of it.
        if (inSource.Predicate is { } predicate)
        {
            inner = QueryComposition.Compose(
                inner,
                QueryComposition.Call(
                    "Where",
                    [element],
                    inner.Expression,
                    Expression.Quote(ElementLambda(predicate, element, typeof(bool), ScryDisclosureFieldUse.Read))));
        }

        var value = Build(inSource.Value, row, null);
        var selector = ElementLambda(inSource.Selector, element, null, ScryDisclosureFieldUse.Read);

        // The tested value and the candidates must agree on type for Contains to bind, and either
        // side may be the optional one. An optional member tested against required keys is the only
        // way C# lets that be written — the lifting cast on the selector is dropped by the client —
        // and a required member against optional candidates is its mirror image. Whichever side is
        // narrower is lifted to the other.
        if (selector.ReturnType != value.Type)
        {
            if (Nullable.GetUnderlyingType(selector.ReturnType) == value.Type)
            {
                value = Expression.Convert(value, selector.ReturnType);
            }
            else if (Nullable.GetUnderlyingType(value.Type) == selector.ReturnType)
            {
                selector = Expression.Lambda(Expression.Convert(selector.Body, value.Type), selector.Parameters[0]);
            }
            else
            {
                throw new ScryValidationException(
                    $"A membership test compares '{value.Type.Name}' against '{selector.ReturnType.Name}'.");
            }
        }

        var candidates = QueryComposition.Compose(
            inner,
            QueryComposition.Call(
                "Select",
                [element, selector.ReturnType],
                inner.Expression,
                Expression.Quote(selector)));

        return Expression.Call(
            QueryComposition.Close(queryableContains, value.Type),
            candidates.Expression,
            value);
    }

    static MethodInfo queryableContains = typeof(Queryable).GetMethods()
        .Single(_ =>
            _ is { Name: "Contains", IsGenericMethodDefinition: true } &&
            _.GetParameters().Length == 2);

    // A lambda over the elements of a collection or the rows of another source. `of` says where an
    // element stands when it is no source of its own, so a member read off it is named against the
    // row that holds the collection.
    LambdaExpression ElementLambda(
        Node node,
        Type element,
        Type? expected,
        ScryDisclosureFieldUse use,
        DisclosurePlanner.Origin of = default)
    {
        var parameter = Expression.Parameter(element, "x");
        if (of.Source is not null)
        {
            disclosure?.Element(parameter, of);
        }

        var outer = Enter(use);
        // A predicate over the elements is read as a condition, as the row's own is: a bool? member of
        // an element reads as true where it is true.
        var body = expected == typeof(bool)
            ? BuildCondition(node, parameter)
            : Build(node, parameter, expected);
        Leave(outer);
        return Expression.Lambda(body, parameter);
    }

    // A member read against a group means the key. With one key that is the whole key; with several it
    // names one of them, matched back to the position it was grouped at.
    MemberExpression BuildGroupKey(MemberNode member, Expression row)
    {
        if (compositeKeys is null)
        {
            return BuildGroupKeyAt(0, row);
        }

        for (var i = 0; i < compositeKeys.Count; i++)
        {
            if (compositeKeys[i] is MemberNode candidate &&
                candidate.Path.SequenceEqual(member.Path))
            {
                return BuildGroupKeyAt(i, row);
            }
        }

        throw new ScryValidationException(
            $"'{string.Join('.', member.Path)}' is not one of the query's group keys.");
    }

    // The same read by position rather than by path, which is how a computed key — one with no path to
    // match — names itself.
    MemberExpression BuildGroupKeyAt(int index, Expression row)
    {
        // The members a key was made from were read once, when the rows were grouped. Returned here,
        // they are returned, and this is the only place that is seen.
        disclosure?.GroupKey(index);
        var key = Expression.Property(row, GroupingKey(row.Type));
        if (compositeKeys is null)
        {
            if (index == 0)
            {
                return key;
            }

            throw new ScryValidationException($"Group key {index} was read, but the query grouped by one.");
        }

        if (index < 0 ||
            index >= compositeKeys.Count)
        {
            throw new ScryValidationException(
                $"Group key {index} was read, but the query grouped by {compositeKeys.Count}.");
        }

        return Expression.Property(key, DistinctRow.Describe(key.Type).Values[index]);
    }

    static bool IsGrouping(Type type) =>
        type.IsGenericType &&
        type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

    /// <summary>
    /// Builds a <c>HAVING</c> predicate <c>IGrouping&lt;TKey,TElement&gt; =&gt; bool</c>, filtering the
    /// groups a <c>GroupBy</c> produced rather than the rows that fed it.
    /// </summary>
    public LambdaExpression BuildGroupPredicate(Node predicate, Type element, Type key)
    {
        var parameter = Expression.Parameter(QueryComposition.Close(typeof(IGrouping<,>), key, element), "g");
        var outer = Enter(ScryDisclosureFieldUse.Read);
        var body = BuildCondition(predicate, parameter);
        Leave(outer);
        return Expression.Lambda(EnsureCondition(body), parameter);
    }

    ConditionalExpression BuildConditional(ConditionalNode conditional, Expression row)
    {
        var test = BuildCondition(conditional.Test, row);

        // The first branch built decides the type the other is built against. A bare null has no
        // type to decide with — built first it would read as text and mismatch a number on the other
        // side — so when the true branch is one, the false branch goes first. So it does where the true
        // branch is a constant that travels as text, which a TimeOnly and a NodaTime value do as much as
        // a string, unless the false branch is a constant too and could say no more.
        Expression ifTrue;
        Expression ifFalse;
        if (conditional.IfTrue is ConstNode {Tag: ClrTypeTag.Null} ||
            conditional is {IfTrue: ConstNode {Tag: ClrTypeTag.String}, IfFalse: not ConstNode})
        {
            ifFalse = Build(conditional.IfFalse, row, null);
            ifTrue = Build(conditional.IfTrue, row, ifFalse.Type);
        }
        else
        {
            ifTrue = Build(conditional.IfTrue, row, null);
            ifFalse = Build(conditional.IfFalse, row, ifTrue.Type);
        }

        Coerce(ref ifTrue, ref ifFalse);

        if (ifTrue.Type != ifFalse.Type)
        {
            throw new ScryValidationException(
                $"The branches of a conditional must have the same type, but were '{ifTrue.Type.Name}' and '{ifFalse.Type.Name}'.");
        }

        return Expression.Condition(test, ifTrue, ifFalse);
    }

    Expression BuildMemberAccess(Expression root, IReadOnlyList<string> path)
    {
        var expression = BuildMemberAccess(root, path, out _, out var shown);

        // Only a nested projection reads on past the navigation a path ends at, and it holds what it
        // reads there to the mask itself. The validator lets a navigation end no other path.
        if (shown is not null)
        {
            throw new ScryValidationException($"'{string.Join('.', path)}' passes a masked navigation, and is read only through a nested projection.");
        }

        return expression;
    }

    // Also says whether the path stepped through a policy, for a caller that goes on reading members
    // off what it returns — a nested projection — and has to widen those the same way. And, for a path
    // ending at a navigation, the condition the row it reaches is shown under where it passed a masked
    // member: a nested projection holds everything it reads off that row to it. A path ending anywhere
    // else is returned masked already, and says null.
    Expression BuildMemberAccess(Expression root, IReadOnlyList<string> path, out bool policied, out Expression? shown)
    {
        var expression = root;
        var origin = disclosure?.Start(root) ?? default;

        // Whether the path stepped into a source whose rows are policy-filtered. Such a step can yield
        // no row where a plain navigation would have yielded one, which is what the widening below is for.
        policied = false;

        // Where everything the path has reached so far is shown: every masked member it stepped onto
        // holds only where its own policy shows it, and what is read beyond one is read through it.
        shown = null;
        Member? last = null;
        for (var index = 0; index < path.Count; index++)
        {
            var segment = path[index];

            // Traversing into an optional struct complex member (Nullable<T>): resolve against the
            // underlying type and unwrap via .Value before accessing the child property.
            var underlying = Nullable.GetUnderlyingType(expression.Type);
            var ownerType = underlying ?? expression.Type;
            if (!schema.TryGetType(ownerType, out var meta) ||
                !meta.TryGetMember(segment, out var member))
            {
                throw new ScryValidationException($"Property '{segment}' is not allow-listed on '{schema.WireName(ownerType)}'.");
            }

            if (underlying is not null)
            {
                expression = Expression.Property(expression, NullableValue(expression.Type));
            }

            var owner = expression;
            expression = Step(expression, ownerType, member, ref policied);

            // Told after the step, so that what follows a navigation is named against the row it
            // reached and that row's key is read off the expression that reaches it.
            if (disclosure is not null)
            {
                origin = disclosure.Step(origin, ownerType, meta, member, expression, index == path.Count - 1);
            }

            if (member.Masked)
            {
                var visible = Visible(member, owner);
                shown = Both(shown, visible);
                if (disclosure is not null)
                {
                    origin = disclosure.Masked(origin, expression, visible);
                }
            }

            last = member;
        }

        // A policied traversal yields SQL NULL for a row the policy hides, so a non-nullable value read
        // through one is widened; without that the shaper faults materializing the null. Mirrors the
        // same widening on the unmatched side of an outer join.
        if (policied)
        {
            var widened = Widened(expression);
            disclosure?.Same(expression, widened);
            expression = widened;
        }

        // Every read of a masked member is of the masked value — a filter, an ordering, a group key, a
        // fold — so none can say anything a returned value would not. A row reached through one is
        // handed back as it is, for the nested projection reading on to mask each read it makes.
        if (shown is not null &&
            last!.Kind != MemberKind.Navigation)
        {
            Expression masked;
            if (last.Element is { } element)
            {
                masked = ShownOnly(expression, element, shown);
            }
            else
            {
                masked = ShownOnly(expression, shown);
            }

            disclosure?.Same(expression, masked);
            expression = masked;
            shown = null;
        }

        return expression;
    }

    // One step of a member path: the value of a member, read off the value the path has reached.
    Expression Step(Expression expression, Type ownerType, Member member, ref bool policied)
    {
        // The validator refuses an attachment wherever a path names one, so reaching here means a
        // request got past it. Its bytes are fetched through the attachment endpoint, under that
        // endpoint's policy, and are the one value the builder refuses to read on its own account.
        if (member.Kind == MemberKind.Attachment)
        {
            throw new ScryValidationException($"'{schema.WireName(ownerType)}.{member.Name}' is an attachment, whose value no query reads.");
        }

        // Computed for the row the path has reached rather than read off it, and never traversed —
        // the validator refuses a path continuing past one, and a bool has no members to continue to.
        if (member.Kind == MemberKind.Capability)
        {
            return Capability(member, expression);
        }

        if (member.Kind == MemberKind.Navigation)
        {
            // The member's own unwrap, for the same reason the owner was unwrapped: an optional
            // struct member names its underlying type.
            var target = member.Target;

            // A navigation into a policied source is read through that source's policy rather than
            // off the owner, so the rows it reaches are the rows a direct query would have returned.
            if (navigations?.Applies(target) == true)
            {
                policied = true;
                return navigations.Correlate(expression, ownerType, member, target);
            }

            // Reached only where no rewriter was supplied, which is a context that cannot read
            // another source. Refused rather than read off the owner, where the policy would
            // silently not run.
            if (navigations is null &&
                schema.TryGetPoliciedSource(target, out _))
            {
                throw new ScryValidationException($"'{schema.WireName(ownerType)}.{member.Name}' navigates into a row-policied source, which cannot be filtered here.");
            }
        }

        // A collection of a policied type is read through that source's policy too, so an aggregate
        // over it counts what a direct query would have returned. Startup refuses the member
        // outright unless the policy opted into being read this way, so reaching here means it did.
        if (member.Element is { } element)
        {
            if (navigations?.Applies(element) == true)
            {
                return navigations.CorrelateMany(expression, ownerType, member, element);
            }

            if (navigations is null &&
                schema.TryGetPoliciedSource(element, out _))
            {
                throw new ScryValidationException($"'{schema.WireName(ownerType)}.{member.Name}' is a collection of a row-policied source, which cannot be filtered here.");
            }
        }

        return Expression.Property(expression, member.ClrProperty);
    }

    // A value able to carry a null: the expression as it is where it already can, and lifted to its
    // nullable where it cannot.
    static Expression Widened(Expression expression)
    {
        if (expression.Type.IsValueType && Nullable.GetUnderlyingType(expression.Type) is null)
        {
            return Expression.Convert(expression, QueryComposition.Close(typeof(Nullable<>), expression.Type));
        }

        return expression;
    }

    Expression BuildBinary(BinaryNode binary, Expression row)
    {
        if (binary.Op == BinaryOp.Coalesce)
        {
            var fallbackOf = Build(binary.Left, row, null);
            if (fallbackOf.Type.IsValueType &&
                Nullable.GetUnderlyingType(fallbackOf.Type) is null)
            {
                throw new ScryValidationException(
                    $"Coalesce requires a nullable left operand, but '{fallbackOf.Type.Name}' cannot be null.");
            }

            var fallback = Build(
                binary.Right,
                row,
                Nullable.GetUnderlyingType(fallbackOf.Type) ?? fallbackOf.Type);
            return Expression.Coalesce(fallbackOf, fallback);
        }

        if (binary.Op is BinaryOp.AndAlso or BinaryOp.OrElse)
        {
            var leftBool = BuildCondition(binary.Left, row);
            var rightBool = BuildCondition(binary.Right, row);
            if (binary.Op == BinaryOp.AndAlso)
            {
                return Expression.AndAlso(leftBool, rightBool);
            }

            return Expression.OrElse(leftBool, rightBool);
        }

        // Arithmetic promotes its operands to a common type; a comparison instead reads its constant at
        // the other side's type, which is what makes '_.Amount > 100' compare decimals — unless the
        // constant was written wider than a numeric member and does not fit it, which BuildComparand
        // explains. Inferring the type that way for arithmetic too would compute in the member's type
        // rather than the one C# would have: '_.Quantity / 2d' over an integer member would answer 0.
        var arithmetic = binary.Op is
            BinaryOp.Add or BinaryOp.Subtract or BinaryOp.Multiply or BinaryOp.Divide or BinaryOp.Modulo;

        Expression left;
        Expression right;
        if (arithmetic)
        {
            if (binary is {Left: ConstNode, Right: not ConstNode})
            {
                right = Build(binary.Right, row, null);
                left = Build(binary.Left, row, Widest(right.Type, binary.Left));
            }
            else
            {
                left = Build(binary.Left, row, null);
                right = Build(binary.Right, row, Widest(left.Type, binary.Right));
            }

            EnsureNotNodaTime(left.Type, binary.Op.ToString());
            EnsureNotNodaTime(right.Type, binary.Op.ToString());
            Promote(ref left, ref right);
        }
        else if (binary is {Left: ConstNode leftConstant, Right: not ConstNode})
        {
            right = Build(binary.Right, row, null);
            left = BuildComparand(leftConstant, right.Type, row);
        }
        else if (binary is {Left: not ConstNode, Right: ConstNode rightConstant})
        {
            left = Build(binary.Left, row, null);
            right = BuildComparand(rightConstant, left.Type, row);
        }
        else
        {
            left = Build(binary.Left, row, null);
            right = Build(binary.Right, row, left.Type);
        }

        Coerce(ref left, ref right);
        PromoteNumeric(ref left, ref right);

        // C# compiles string concatenation to an Add carrying string.Concat as its method. The wire
        // records the operator, never the method, so the concatenation is reconstructed here from the
        // operand types — an Add of two strings can mean nothing else.
        if (binary.Op == BinaryOp.Add &&
            left.Type == typeof(string) &&
            right.Type == typeof(string))
        {
            return Expression.Call(stringConcat, left, right);
        }

        try
        {
            return binary.Op switch
            {
                BinaryOp.Equal => Expression.Equal(left, right),
                BinaryOp.NotEqual => Expression.NotEqual(left, right),
                BinaryOp.LessThan => Expression.LessThan(left, right),
                BinaryOp.LessThanOrEqual => Expression.LessThanOrEqual(left, right),
                BinaryOp.GreaterThan => Expression.GreaterThan(left, right),
                BinaryOp.GreaterThanOrEqual => Expression.GreaterThanOrEqual(left, right),
                BinaryOp.Add => Expression.Add(left, right),
                BinaryOp.Subtract => Expression.Subtract(left, right),
                BinaryOp.Multiply => Expression.Multiply(left, right),
                BinaryOp.Divide => Expression.Divide(left, right),
                BinaryOp.Modulo => Expression.Modulo(left, right),
                _ => throw new ScryValidationException($"Unsupported binary operator '{binary.Op}'.")
            };
        }
        // An operator the two operand types have no definition for — a request pairing, say, a date
        // with a number. Rejected rather than surfacing as a fault.
        catch (InvalidOperationException exception)
        {
            throw new ScryValidationException($"'{binary.Op}' is not defined for '{left.Type.Name}' and '{right.Type.Name}': {exception.Message}");
        }
    }

    /// <summary>
    /// Builds the constant a comparison reads against the other operand. It is read at that operand's
    /// type — what makes <c>_.Amount &gt; 100</c> compare decimals, and the only way a value whose type
    /// the wire has no tag for can be parsed at all — unless the operand is a number, the constant was
    /// a value the member's type does not hold: <c>_.Quantity &gt; 2.5</c>, whose fraction no integer
    /// holds, a value past the member's range, or a negative against an unsigned member. C# promoted
    /// both sides to meet such a constant and the client dropped the promotion with every other
    /// comparison's, so the constant is read at its own tag's type and <c>PromoteNumeric</c>
    /// meets the two again as C# did — <c>long</c> for an <c>int</c> against a <c>uint</c>.
    /// </summary>
    /// <remarks>
    /// A constant whose value an integral member does hold is read at the member's type whatever its
    /// tag: an integer that fits compares the same at either width, and reading it so leaves the column
    /// uncast in the SQL — <c>_.Id == 2L</c> seeks the index where a cast on the column would not. A
    /// floating member against a wider literal is widened whatever the value, since a float read as a
    /// double is not the double the literal spelled. The CLR type is the tag's from the closed set,
    /// never the text's, and a tag that is not a number's is read at the member's type as before.
    /// </remarks>
    Expression BuildComparand(ConstNode constant, Type other, Expression row)
    {
        var value = Nullable.GetUnderlyingType(other) ?? other;
        var own = TagToType(constant.Tag);
        if (!IsNumeric(value) ||
            !IsNumeric(own))
        {
            return BuildConstant(constant, other, row);
        }

        if (IsIntegral(value)
                ? Fits(constant.Value, value)
                : Widest(other, constant) == other)
        {
            return BuildConstant(constant, other, row);
        }

        return BuildConstant(constant, own, row);
    }

    // Whether a constant's text reads as the integral type without loss: a fraction does not, nor a
    // value past the type's range, and nothing but an integral type is asked.
    static bool Fits(string? text, Type integral)
    {
        if (text is null ||
            !IsIntegral(integral))
        {
            return false;
        }

        try
        {
            ParseScalar(text, integral);
            return true;
        }
        catch (Exception exception) when (
            exception is
                FormatException or
                OverflowException or
                InvalidCastException)
        {
            return false;
        }
    }

    static bool IsIntegral(Type type) =>
        !type.IsEnum &&
        Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64;

    UnaryExpression BuildUnary(UnaryNode unary, Expression row)
    {
        if (unary.Op == UnaryOp.Not)
        {
            return Expression.Not(BuildCondition(unary.Operand, row));
        }

        var operand = Build(unary.Operand, row, null);
        return unary.Op switch
        {
            UnaryOp.Negate => Expression.Negate(operand),
            _ => throw new ScryValidationException($"Unsupported unary operator '{unary.Op}'.")
        };
    }

    /// <summary>
    /// Rebinds a function call. The wire names a function, never a method: which CLR member that
    /// resolves to is decided here from the target's real type. A function the target type does not
    /// support (a date part on a number, say) is a rejected query rather than a fault, which is what
    /// the type mismatches surfacing as <see cref="ArgumentException"/> below are translated into.
    /// </summary>
    Expression BuildCall(CallNode call, Expression row)
    {
        var target = Build(call.Target, row, null);
        if (call.Function != KnownFunction.In)
        {
            EnsureNotNodaTime(target.Type, call.Function.ToString());
        }

        try
        {
            return call.Function switch
            {
                KnownFunction.StringContains => Expression.Call(target, stringContains, StringArgument(call, 0, row)),
                KnownFunction.StringStartsWith => InMemory(row)
                    ? Expression.Call(target, stringStartsWithOrdinal, StringArgument(call, 0, row), ordinal)
                    : Expression.Call(target, stringStartsWith, StringArgument(call, 0, row)),
                KnownFunction.StringEndsWith => InMemory(row)
                    ? Expression.Call(target, stringEndsWithOrdinal, StringArgument(call, 0, row), ordinal)
                    : Expression.Call(target, stringEndsWith, StringArgument(call, 0, row)),
                KnownFunction.StringToLower => Expression.Call(target, InMemory(row) ? stringToLowerInvariant : stringToLower),
                KnownFunction.StringToUpper => Expression.Call(target, InMemory(row) ? stringToUpperInvariant : stringToUpper),
                KnownFunction.StringIsNullOrEmpty => Expression.Call(stringIsNullOrEmpty, target),
                KnownFunction.StringIsNullOrWhiteSpace => Expression.Call(stringIsNullOrWhiteSpace, target),
                KnownFunction.StringLength => Expression.Property(target, stringLength),
                KnownFunction.StringTrim => Expression.Call(target, stringTrim),
                KnownFunction.StringTrimStart => Expression.Call(target, stringTrimStart),
                KnownFunction.StringTrimEnd => Expression.Call(target, stringTrimEnd),
                KnownFunction.StringSubstring => BuildSubstring(call, target, row),
                KnownFunction.StringIndexOf => InMemory(row)
                    ? Expression.Call(target, stringIndexOfOrdinal, StringArgument(call, 0, row), ordinal)
                    : Expression.Call(target, stringIndexOf, StringArgument(call, 0, row)),
                KnownFunction.StringReplace => Expression.Call(target, stringReplace, StringArgument(call, 0, row), StringArgument(call, 1, row)),
                KnownFunction.StringFirst => Expression.Call(stringFirstOrDefault, target),
                KnownFunction.StringLast => Expression.Call(stringLastOrDefault, target),

                KnownFunction.BytesLength => Expression.ArrayLength(target),
                KnownFunction.BytesContains => Expression.Call(bytesContains, target, Build(call.Arguments[0], row, typeof(byte))),
                KnownFunction.BytesElementAt => Expression.Call(bytesElementAt, target, Build(call.Arguments[0], row, typeof(int))),

                KnownFunction.DateYear => TemporalProperty(target, "Year"),
                KnownFunction.DateMonth => TemporalProperty(target, "Month"),
                KnownFunction.DateDay => TemporalProperty(target, "Day"),
                KnownFunction.DateHour => TemporalProperty(target, "Hour"),
                KnownFunction.DateMinute => TemporalProperty(target, "Minute"),
                KnownFunction.DateSecond => TemporalProperty(target, "Second"),
                KnownFunction.DateMillisecond => TemporalProperty(target, "Millisecond"),
                KnownFunction.DateDayOfYear => TemporalProperty(target, "DayOfYear"),
                KnownFunction.DateMicrosecond => TemporalProperty(target, "Microsecond"),
                KnownFunction.DateNanosecond => TemporalProperty(target, "Nanosecond"),
                KnownFunction.DateDayNumber => TemporalProperty(target, "DayNumber"),
                KnownFunction.DateDayOfWeek => BuildDayOfWeek(target),
                KnownFunction.DateDate => TemporalProperty(target, "Date"),
                KnownFunction.DateTimeOfDay => TemporalProperty(target, "TimeOfDay"),

                KnownFunction.TimeSpanHours => TemporalProperty(target, "Hours"),
                KnownFunction.TimeSpanMinutes => TemporalProperty(target, "Minutes"),
                KnownFunction.TimeSpanSeconds => TemporalProperty(target, "Seconds"),
                KnownFunction.TimeSpanMilliseconds => TemporalProperty(target, "Milliseconds"),
                KnownFunction.TimeSpanMicroseconds => TemporalProperty(target, "Microseconds"),
                KnownFunction.TimeSpanNanoseconds => TemporalProperty(target, "Nanoseconds"),

                KnownFunction.DateOnlyFromDateTime => TemporalStatic(typeof(Date), "FromDateTime", target),
                KnownFunction.TimeOnlyFromDateTime => TemporalStatic(typeof(Time), "FromDateTime", target),
                KnownFunction.TimeOnlyFromTimeSpan => TemporalStatic(typeof(Time), "FromTimeSpan", target),
                KnownFunction.DateTimeFromDateAndTime => TemporalAdd(call, target, "ToDateTime", row),
                KnownFunction.UnixSecondsFromOffset => TemporalCall(target, "ToUnixTimeSeconds"),
                KnownFunction.UnixMillisecondsFromOffset => TemporalCall(target, "ToUnixTimeMilliseconds"),
                KnownFunction.DateAddYears => TemporalAdd(call, target, "AddYears", row),
                KnownFunction.DateAddMonths => TemporalAdd(call, target, "AddMonths", row),
                KnownFunction.DateAddDays => TemporalAdd(call, target, "AddDays", row),
                KnownFunction.DateAddHours => TemporalAdd(call, target, "AddHours", row),
                KnownFunction.DateAddMinutes => TemporalAdd(call, target, "AddMinutes", row),
                KnownFunction.DateAddSeconds => TemporalAdd(call, target, "AddSeconds", row),
                KnownFunction.DateAddMilliseconds => TemporalAdd(call, target, "AddMilliseconds", row),

                KnownFunction.StringConcat => BuildConcat(target, Build(call.Arguments[0], row, null)),
                KnownFunction.StringFrom => BuildStringFrom(target, InMemory(row)),
                KnownFunction.EnumHasFlag => BuildHasFlag(call, target, row),

                KnownFunction.Int32From => BuildFromText(call.Function, target, convertToInt32, InMemory(row)),
                KnownFunction.Int64From => BuildFromText(call.Function, target, convertToInt64, InMemory(row)),
                KnownFunction.DecimalFrom => BuildFromText(call.Function, target, convertToDecimal, InMemory(row)),
                KnownFunction.DoubleFrom => BuildFromText(call.Function, target, convertToDouble, InMemory(row)),
                KnownFunction.BooleanFrom => BuildFromText(call.Function, target, convertToBoolean, InMemory(row)),
                KnownFunction.ByteFrom => BuildFromText(call.Function, target, convertToByte, InMemory(row)),
                KnownFunction.Int16From => BuildFromText(call.Function, target, convertToInt16, InMemory(row)),
                KnownFunction.SingleFrom => BuildFromText(call.Function, target, singleParse, InMemory(row)),

                KnownFunction.MathAbs => MathCall("Abs", target),
                KnownFunction.MathCeiling => MathCall("Ceiling", target),
                KnownFunction.MathFloor => MathCall("Floor", target),
                KnownFunction.MathRound => BuildRound(call, target, row),
                KnownFunction.MathTruncate => MathCall("Truncate", target),

                // These are defined over double alone, so a decimal or integer member is widened to
                // reach them — which is also the type the provider computes them in.
                KnownFunction.MathSign => BuildSign(target),
                KnownFunction.MathSqrt => Double1("Sqrt", target),
                KnownFunction.MathExp => Double1("Exp", target),
                KnownFunction.MathLog10 => Double1("Log10", target),
                KnownFunction.MathSin => Double1("Sin", target),
                KnownFunction.MathCos => Double1("Cos", target),
                KnownFunction.MathTan => Double1("Tan", target),
                KnownFunction.MathAsin => Double1("Asin", target),
                KnownFunction.MathAcos => Double1("Acos", target),
                KnownFunction.MathAtan => Double1("Atan", target),

                KnownFunction.MathPow => Double2("Pow", target, call, row),
                KnownFunction.MathAtan2 => Double2("Atan2", target, call, row),

                KnownFunction.MathMax => BuildMinMax(call, target, row, max: true),
                KnownFunction.MathMin => BuildMinMax(call, target, row, max: false),
                KnownFunction.MathDegreesToRadians => AngleCall(degreesToRadians, target),
                KnownFunction.MathRadiansToDegrees => AngleCall(radiansToDegrees, target),
                KnownFunction.CompareTo => BuildCompareTo(call, target, row),

                // With no argument this is the natural logarithm; with one it is the logarithm to that
                // base, which is a second double operand exactly like Pow's exponent.
                KnownFunction.MathLog => call.Arguments.Count == 0
                    ? Double1("Log", target)
                    : Double2("Log", target, call, row),

                KnownFunction.In => BuildIn(call, target, row),

                _ => throw new ScryValidationException($"Unsupported function '{call.Function}'.")
            };
        }
        catch (ArgumentException exception)
        {
            throw new ScryValidationException(
                $"Function '{call.Function}' cannot be applied to '{target.Type.Name}': {exception.Message}");
        }
    }

    Expression StringArgument(CallNode call, int index, Expression row) =>
        Build(call.Arguments[index], row, typeof(string));

    // A date part reads off the value, so an optional member is unwrapped first. Under EF that unwrap
    // is part of the translated SQL expression and a null row simply yields null.
    /// <summary>
    /// Builds the day of the week, numbered as <see cref="DayOfWeek"/> is — 0 for Sunday.
    /// </summary>
    /// <remarks>
    /// SQL Server has no deterministic day-of-week function: <c>DATEPART(weekday, …)</c> reads
    /// <c>@@DATEFIRST</c>, a session setting, so the same row answers differently on two connections.
    /// That is why EF refuses to translate <see cref="DateTime.DayOfWeek"/> at all rather than
    /// translating it wrongly. Counting whole days from a fixed Monday and taking the remainder depends
    /// on nothing but the date, translates in full, and numbers the days exactly as .NET does. The wire
    /// carries only the intent; the server owns the SQL, the same way it owns a collation.
    /// </remarks>
    static BinaryExpression BuildDayOfWeek(Expression target)
    {
        var value = NonNullable(target);

        if (DateDiffDay(value.Type) is not { } dateDiffDay)
        {
            throw new ScryValidationException(
                "DayOfWeek is only supported on SQL Server, whose provider supplies the deterministic date arithmetic it is built from. No other provider has been verified to answer it the same way, so it is refused here rather than translated into something that reads a session setting.");
        }

        var epoch = Expression.Constant(Epoch(value.Type), value.Type);
        var days = Expression.Call(dateDiffDay, Expression.Constant(EF.Functions, typeof(DbFunctions)), epoch, value);

        // The epoch is a Monday, so +1 lands Sunday on zero. The second remainder is for dates before
        // the epoch, where the day count — and so the first remainder — is negative.
        var shifted = Expression.Modulo(Expression.Add(days, Expression.Constant(1)), Expression.Constant(7));
        return Expression.Modulo(Expression.Add(shifted, Expression.Constant(7)), Expression.Constant(7));
    }

    // Boxed per branch on purpose: DateTime converts implicitly to DateTimeOffset, so an unboxed
    // conditional would silently hand back the wrong type for a DateTime member.
    static object Epoch(Type type)
    {
        if (type == typeof(Date))
        {
            return new Date(1900, 1, 1);
        }

        if (type == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(new DateTime(1900, 1, 1), TimeSpan.Zero);
        }

        return new DateTime(1900, 1, 1);
    }

    // Resolved by name rather than referenced: Scry.Server depends on EF Core alone, not on any one
    // provider's package. Null when the SQL Server provider is not part of the application at all.
    static Type? sqlServerFunctions = Type.GetType(
        "Microsoft.EntityFrameworkCore.SqlServerDbFunctionsExtensions, Microsoft.EntityFrameworkCore.SqlServer");

    static ConcurrentDictionary<Type, MethodInfo?> dateDiffDays = new();

    static MethodInfo? DateDiffDay(Type type) =>
        dateDiffDays.GetOrAdd(
            type,
            key => sqlServerFunctions?.GetMethod("DateDiffDay", [typeof(DbFunctions), key, key]));

    static MemberExpression TemporalProperty(Expression target, string name)
    {
        var value = NonNullable(target);

        var property = Property(value.Type, name) ??
                       throw new ScryValidationException($"'{value.Type.Name}' has no '{name}'.");
        return Expression.Property(value, property);
    }

    // A static that reads one temporal type as another — DateOnly.FromDateTime and its siblings. The
    // target is the value being read, so it is the argument here rather than the instance.
    static MethodCallExpression TemporalStatic(Type owner, string name, Expression target)
    {
        var value = NonNullable(target);

        var method = Method(owner, name, value.Type) ??
                     throw new ScryValidationException($"'{owner.Name}' has no '{name}' reading a '{value.Type.Name}'.");
        return Expression.Call(method, value);
    }

    // An argument-less instance method on a temporal — the Unix-time readings.
    static MethodCallExpression TemporalCall(Expression target, string name)
    {
        var value = NonNullable(target);

        var method = Method(value.Type, name) ??
                     throw new ScryValidationException($"'{value.Type.Name}' has no '{name}'.");
        return Expression.Call(value, method);
    }

    // AddDays and friends take an int on DateOnly and a double on DateTime, so the argument is built
    // against whatever the resolved overload actually declares.
    MethodCallExpression TemporalAdd(CallNode call, Expression target, string name, Expression row)
    {
        var value = NonNullable(target);

        var method = Unary(value.Type, name) ??
                     throw new ScryValidationException($"'{value.Type.Name}' has no '{name}'.");

        var argument = Build(call.Arguments[0], row, method.GetParameters()[0].ParameterType);
        return Expression.Call(value, method, ConvertTo(argument, method.GetParameters()[0].ParameterType));
    }

    /// <summary>
    /// Reads the value out of an optional member. A function is defined over the value, not over its
    /// nullability; under EF the unwrap is part of the translated expression, so a null row simply
    /// yields null rather than faulting.
    /// </summary>
    static Expression NonNullable(Expression target)
    {
        if (Nullable.GetUnderlyingType(target.Type) is null)
        {
            return target;
        }

        return Expression.Property(target, NullableValue(target.Type));
    }

    // The Value of a closed Nullable<T>, found once per closing: the string overload of
    // Expression.Property looks it up by name on every call.
    internal static PropertyInfo NullableValue(Type nullable) =>
        nullableValues.GetOrAdd(nullable, _ => _.GetProperty(nameof(Nullable<>.Value))!);

    static ConcurrentDictionary<Type, PropertyInfo> nullableValues = new();

    // The Key of a closed IGrouping<TKey, TElement>, found once per closing for the same reason. A
    // composite key closes the grouping over a DistinctRow of whatever member types a request groups
    // by, so the closings are the request's to choose, and the cache is bounded as the row readers' is.
    internal static PropertyInfo GroupingKey(Type grouping) =>
        groupingKeys.GetOrAdd(grouping, _ => _.GetProperty(nameof(IGrouping<,>.Key))!);

    static BoundedTypeCache<PropertyInfo> groupingKeys = new(1024);

    /// <summary>
    /// Builds the sign of a value as -1, 0, or 1, from comparisons rather than from SQL's own
    /// <c>SIGN</c>.
    /// </summary>
    /// <remarks>
    /// The provider does translate <see cref="Math.Sign(decimal)"/>, but SQL's <c>SIGN</c> returns its
    /// argument's type while the CLR method returns an <see cref="int"/>, so the result cannot be read
    /// back: the query succeeds in a predicate, where nothing is materialized, and faults in a
    /// projection. Two comparisons and a conditional say the same thing, are translated by any
    /// relational provider, and yield an int because that is what they are built from.
    /// </remarks>
    /// <summary>
    /// Builds <c>target.HasFlag(flag)</c> over a [Flags] enum member. The CLR call is handed to the
    /// provider as written — EF owns its translation, <c>(x &amp; flag) = flag</c> in SQL — and runs
    /// as itself over an in-memory source. The flag constant is parsed at the member's own enum type,
    /// so a name outside it is a rejected query.
    /// </summary>
    MethodCallExpression BuildHasFlag(CallNode call, Expression target, Expression row)
    {
        var value = NonNullable(target);
        if (!value.Type.IsEnum)
        {
            throw new ScryValidationException($"HasFlag is not supported over '{value.Type.Name}'.");
        }

        var flag = Build(call.Arguments[0], row, value.Type);
        return Expression.Call(value, enumHasFlag, Expression.Convert(flag, typeof(Enum)));
    }

    static ConditionalExpression BuildSign(Expression target)
    {
        var value = NonNullable(target);
        if (Rank(value.Type) is null)
        {
            throw new ScryValidationException($"Sign is not supported over '{value.Type.Name}'.");
        }

        var zero = Expression.Constant(Activator.CreateInstance(value.Type), value.Type);
        var sign = Expression.Condition(
            Expression.GreaterThan(value, zero),
            Expression.Constant(1),
            Expression.Condition(
                Expression.LessThan(value, zero),
                Expression.Constant(-1),
                Expression.Constant(0)));

        if (Nullable.GetUnderlyingType(target.Type) is null)
        {
            return sign;
        }

        // A comparison against null is neither greater nor less, so an unguarded chain would answer
        // zero — the sign of a value that is not there. Null in, null out instead.
        return Expression.Condition(
            Expression.Equal(target, Expression.Constant(null, target.Type)),
            Expression.Constant(null, typeof(int?)),
            Expression.Convert(sign, typeof(int?)));
    }

    /// <summary>
    /// The greater or lesser of the target and the argument (<c>Math.Max</c> / <c>Math.Min</c>).
    /// </summary>
    /// <remarks>
    /// Composed from a comparison rather than handed to the provider: SQL's GREATEST and LEAST exist
    /// only from SQL Server 2022, and a conditional says the same thing anywhere EF translates at
    /// all. A null operand keeps the answer null — GREATEST would skip it and answer with the other
    /// operand, which is the greater of one value rather than of two.
    /// </remarks>
    ConditionalExpression BuildMinMax(CallNode call, Expression target, Expression row, bool max)
    {
        var left = target;
        var right = Build(call.Arguments[0], row, Nullable.GetUnderlyingType(target.Type) ?? target.Type);
        Promote(ref left, ref right);

        // Enums are excluded by hand: their type code reports the underlying number's, and the
        // comparison below would fault over them rather than reject.
        var leftValue = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        var rightValue = Nullable.GetUnderlyingType(right.Type) ?? right.Type;
        if (leftValue.IsEnum ||
            rightValue.IsEnum ||
            Rank(leftValue) is null ||
            Rank(rightValue) is null)
        {
            throw new ScryValidationException(
                $"Math.{(max ? "Max" : "Min")} is not supported over '{leftValue.Name}'.");
        }

        // Promote unifies differing value types but leaves matching ones alone, so two operands can
        // still disagree only in optionality — and the comparison and the answer both need one shape,
        // which has to be the optional one.
        if (left.Type != right.Type)
        {
            var lifted = Nullable.GetUnderlyingType(left.Type) is null ? right.Type : left.Type;
            left = ConvertTo(left, lifted);
            right = ConvertTo(right, lifted);
        }

        var pick = Expression.Condition(
            max ? Expression.GreaterThanOrEqual(left, right) : Expression.LessThanOrEqual(left, right),
            left,
            right);

        if (Nullable.GetUnderlyingType(left.Type) is null)
        {
            return pick;
        }

        // A lifted comparison against null is simply false, so an unguarded conditional would answer
        // the other operand — the greater of one value, not of two. Null in, null out instead.
        return Expression.Condition(
            Expression.OrElse(
                Expression.Equal(left, Expression.Constant(null, left.Type)),
                Expression.Equal(right, Expression.Constant(null, right.Type))),
            Expression.Constant(null, left.Type),
            pick);
    }

    /// <summary>
    /// Three-way comparison: -1, 0, or 1. Emitted as the CLR <c>CompareTo</c> call, whose translation
    /// EF owns — a CASE over the two operands, on any relational provider — and which runs as itself
    /// over an in-memory source. Text compares under the server's collation, exactly as ordering does.
    /// </summary>
    /// <remarks>
    /// A null operand keeps the answer null: a comparison against a value that is not there has no
    /// direction. EF's CASE says the same by falling through, but the guard also spares the in-memory
    /// path a call on a null receiver.
    /// </remarks>
    Expression BuildCompareTo(CallNode call, Expression target, Expression row)
    {
        var argument = Build(call.Arguments[0], row, Nullable.GetUnderlyingType(target.Type) ?? target.Type);
        var left = NonNullable(target);
        var right = NonNullable(argument);
        Promote(ref left, ref right);

        if (!ThreeWayComparable(left.Type) ||
            left.Type != right.Type)
        {
            throw new ScryValidationException($"CompareTo is not supported over '{left.Type.Name}'.");
        }

        // In memory, text compares ordinally for the reason the other string members do; the sign
        // is taken because CompareOrdinal answers with a difference rather than with -1, 0, or 1.
        Expression compared = left.Type == typeof(string) && InMemory(row)
            ? Expression.Call(mathSign, Expression.Call(stringCompareOrdinal, left, right))
            : Expression.Call(left, Method(left.Type, "CompareTo", left.Type)!, right);

        // The operands that can be null: an optional member, or text, whose null no static type
        // records.
        var guards = new List<Expression>();
        if (Nullable.GetUnderlyingType(target.Type) is not null ||
            target.Type == typeof(string))
        {
            guards.Add(Expression.Equal(target, Expression.Constant(null, target.Type)));
        }

        if (Nullable.GetUnderlyingType(argument.Type) is not null ||
            argument.Type == typeof(string))
        {
            guards.Add(Expression.Equal(argument, Expression.Constant(null, argument.Type)));
        }

        if (guards.Count == 0)
        {
            return compared;
        }

        return Expression.Condition(
            guards.Aggregate(Expression.OrElse),
            Expression.Constant(null, typeof(int?)),
            Expression.Convert(compared, typeof(int?)));
    }

    // The types the three-way comparison is defined over: numbers, text, and dates. Enums are
    // excluded by hand — their type code reports the underlying number's.
    static bool ThreeWayComparable(Type type) =>
        type == typeof(string) ||
        type == typeof(DateTime) ||
        type == typeof(Date) ||
        type == typeof(Time) ||
        type == typeof(DateTimeOffset) ||
        (!type.IsEnum && Rank(type) is not null);

    // The angle conversions — statics on the floating types rather than on Math, defined over double
    // alone like the trigonometry they accompany. The target is checked before it is widened: a
    // conversion from something that is not a number has no Convert to widen through.
    static MethodCallExpression AngleCall(MethodInfo method, Expression target)
    {
        var value = NonNullable(target);
        if (value.Type.IsEnum ||
            Rank(value.Type) is null)
        {
            throw new ScryValidationException($"{method.Name} is not supported over '{value.Type.Name}'.");
        }

        return Expression.Call(method, ConvertTo(value, typeof(double)));
    }

    static MethodInfo degreesToRadians = typeof(double).GetMethod("DegreesToRadians", [typeof(double)])!;
    static MethodInfo radiansToDegrees = typeof(double).GetMethod("RadiansToDegrees", [typeof(double)])!;

    // A Math method defined over double alone: the target is widened to reach it.
    static MethodCallExpression Double1(string name, Expression target) =>
        Expression.Call(DoubleMethod(name, 1), ConvertTo(NonNullable(target), typeof(double)));

    // The same, for the two-operand forms — the second operand is the call's one argument.
    MethodCallExpression Double2(string name, Expression target, CallNode call, Expression row) =>
        Expression.Call(
            DoubleMethod(name, 2),
            ConvertTo(NonNullable(target), typeof(double)),
            ConvertTo(NonNullable(Build(call.Arguments[0], row, typeof(double))), typeof(double)));

    static MethodInfo DoubleMethod(string name, int arity) =>
        Method(typeof(Math), name, typeof(double), arity == 2 ? typeof(double) : null)!;

    static MethodCallExpression MathCall(string name, Expression target)
    {
        var value = NonNullable(target);

        var method = Method(typeof(Math), name, value.Type) ??
                     throw new ScryValidationException($"Math.{name} is not defined for '{value.Type.Name}'.");
        return Expression.Call(method, value);
    }

    /// <summary>
    /// Builds <c>Math.Round</c>. SQL's ROUND rounds a midpoint away from zero and the client drops the
    /// mode that says so, while the CLR's default rounds a midpoint to even — so over an in-memory
    /// source the mode is bound back in, and a row's 2.5 rounds to 3 there as a column's does.
    /// </summary>
    MethodCallExpression BuildRound(CallNode call, Expression target, Expression row)
    {
        var inMemory = InMemory(row);
        if (call.Arguments.Count == 0)
        {
            if (!inMemory)
            {
                return MathCall("Round", target);
            }

            var whole = NonNullable(target);
            var awayWhole = Method(typeof(Math), "Round", whole.Type, typeof(MidpointRounding)) ??
                            throw new ScryValidationException($"Math.Round is not defined for '{whole.Type.Name}'.");
            return Expression.Call(awayWhole, whole, awayFromZero);
        }

        var value = NonNullable(target);
        var digits = ConvertTo(Build(call.Arguments[0], row, typeof(int)), typeof(int));

        if (inMemory)
        {
            var awayToDigits = RoundAwayFromZero(value.Type) ??
                               throw new ScryValidationException($"Math.Round is not defined for '{value.Type.Name}'.");
            return Expression.Call(awayToDigits, value, digits, awayFromZero);
        }

        var method = Method(typeof(Math), "Round", value.Type, typeof(int)) ??
                     throw new ScryValidationException($"Math.Round is not defined for '{value.Type.Name}'.");
        return Expression.Call(method, value, digits);
    }

    static Expression awayFromZero = Expression.Constant(MidpointRounding.AwayFromZero);

    // The three-argument overload, out of reach of the two-type lookup. Keyed by a member's type, so
    // bounded by the schema.
    static MethodInfo? RoundAwayFromZero(Type value) =>
        roundsAwayFromZero.GetOrAdd(value, _ => typeof(Math).GetMethod("Round", [_, typeof(int), typeof(MidpointRounding)]));

    static ConcurrentDictionary<Type, MethodInfo?> roundsAwayFromZero = new();

    MethodCallExpression BuildSubstring(CallNode call, Expression target, Expression row)
    {
        var start = ConvertTo(Build(call.Arguments[0], row, typeof(int)), typeof(int));
        if (call.Arguments.Count == 1)
        {
            return Expression.Call(target, stringSubstring, start);
        }

        var length = ConvertTo(Build(call.Arguments[1], row, typeof(int)), typeof(int));
        return Expression.Call(target, stringSubstringWithLength, start, length);
    }

    /// <summary>
    /// Rebinds set membership onto <c>Enumerable.Contains</c> over a typed array of the client's
    /// values, which EF translates to a SQL <c>IN</c>. The array's element type comes from the member
    /// being tested, so every value is parsed into the server's own type — the wire's type tags never
    /// decide it. The array reaches the provider the same way a scalar constant does — as a bound
    /// collection parameter, not statement text — so one cached plan serves every list a client
    /// sends, whatever its values.
    /// </summary>
    MethodCallExpression BuildIn(CallNode call, Expression target, Expression row)
    {
        var elementType = target.Type;
        var underlying = Nullable.GetUnderlyingType(elementType);
        var values = new List<object?>(call.Arguments.Count);

        foreach (var argument in call.Arguments)
        {
            var constant = (ConstNode)argument;
            if (constant.Value is not null &&
                constant.Tag != ClrTypeTag.Null)
            {
                var value = ParseValue(constant.Value, underlying ?? elementType);
                EnsureFitsAColumn(value, constant.Value, row);
                values.Add(value);
            }
            else if (underlying is not null ||
                     !elementType.IsValueType)
            {
                // A null candidate matches the member's own null, as Contains over a list would: an
                // optional value's, or a reference's — text, bytes — which is null without being lifted.
                values.Add(null);
            }

            // Over a required value a null is in no set: C# lifts the member to compare it — which
            // the client drops as lifting — and a lifted required value is never null. Left in the
            // array it would read as the type's default and match key 0, or false.
        }

        var array = Array.CreateInstance(elementType, values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            array.SetValue(values[i], i);
        }

        return Expression.Call(
            QueryComposition.Close(enumerableContains, elementType),
            Parameterization.Parameterize(array, QueryComposition.Close(typeof(IEnumerable<>), elementType)),
            target);
    }

    /// <summary>
    /// Widens two numeric operands to a common type. C# inserts this conversion itself — <c>decimal /
    /// int</c> compiles because the <c>int</c> is promoted — but the wire records the operator and
    /// never the conversion, so it has to be reconstructed from the operand types. Operands that are
    /// not both numeric are left alone: enums, strings and dates have their own comparison rules.
    /// </summary>
    static void PromoteNumeric(ref Expression left, ref Expression right)
    {
        if (left.Type == right.Type)
        {
            return;
        }

        var leftValue = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        var rightValue = Nullable.GetUnderlyingType(right.Type) ?? right.Type;
        if (leftValue == rightValue ||
            NumericTarget(leftValue, rightValue) is not { } target)
        {
            return;
        }

        // An operand that can be null keeps the result nullable, exactly as it would in C#.
        if (Nullable.GetUnderlyingType(left.Type) is not null ||
            Nullable.GetUnderlyingType(right.Type) is not null)
        {
            target = QueryComposition.Close(typeof(Nullable<>), target);
        }

        left = ConvertTo(left, target);
        right = ConvertTo(right, target);
    }

    // Widest wins, in the order C# itself prefers — except where neither side holds the other's range.
    // A uint beside a signed operand no wider than int is promoted to long, as C# promotes it:
    // converting the signed side to uint wraps a negative into a large positive, which an in-memory
    // source then compares as written.
    static Type? NumericTarget(Type left, Type right)
    {
        if (!IsNumeric(left) ||
            !IsNumeric(right))
        {
            return null;
        }

        if (MixesUnsignedWithSigned(left, right) ||
            MixesUnsignedWithSigned(right, left))
        {
            return typeof(long);
        }

        foreach (var candidate in numericWidths)
        {
            if (left == candidate ||
                right == candidate)
            {
                return candidate;
            }
        }

        return typeof(int);
    }

    static Type[] numericWidths =
    [
        typeof(decimal),
        typeof(double),
        typeof(float),
        typeof(ulong),
        typeof(long),
        typeof(uint),
        typeof(int)
    ];

    // uint against sbyte, short or int: the one pair of numeric widths C# widens to neither side.
    static bool MixesUnsignedWithSigned(Type unsigned, Type signed) =>
        unsigned == typeof(uint) &&
        Type.GetTypeCode(signed) is TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32;

    static bool IsNumeric(Type type) =>
        !type.IsEnum &&
        Type.GetTypeCode(type) is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or
            TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or
            TypeCode.Single or TypeCode.Double or TypeCode.Decimal;

    /// <summary>
    /// Reads a value as text. Restricted to the types a provider converts: a value whose text form the
    /// database cannot produce is refused here rather than faulting once the query runs.
    /// </summary>
    /// <remarks>
    /// An enum is the notable exclusion. Its text form is a member name, which lives in the model
    /// rather than in the database — the column holds the underlying value — so converting one in SQL
    /// would yield a number where the client expects a name.
    /// </remarks>
    /// <summary>
    /// Reads text as a value — the inverse of <see cref="BuildStringFrom"/> — or widens a number to a
    /// wider numeric type, which is the cast the client wrote. Text is emitted as the Convert call EF
    /// translates to CONVERT, and faults at execution where it does not parse, exactly as it would in
    /// memory. A number is emitted as the conversion EF translates to CAST, and only a widening one:
    /// SQL's numeric-to-numeric conversions truncate where the CLR's round, so a narrowing one would
    /// answer differently per source and is refused, as the client already refuses to send it.
    /// </summary>
    static Expression BuildFromText(KnownFunction function, Expression target, MethodInfo method, bool invariant)
    {
        var value = NonNullable(target);
        if (value.Type == typeof(string))
        {
            // In memory a parse reads the current culture — a separator, a sign — which request
            // localization sets per request, where the provider's CONVERT reads none. Bound to the
            // invariant overload there, so the same text parses the same whatever Accept-Language said.
            if (invariant &&
                Method(method.DeclaringType!, method.Name, typeof(string), typeof(IFormatProvider)) is { } cultured)
            {
                return Expression.Call(cultured, value, invariantCulture);
            }

            return Expression.Call(method, value);
        }

        var result = method.ReturnType;
        if (Rank(value.Type) is not { } from ||
            Rank(result) is not { } to)
        {
            throw new ScryValidationException($"'{function}' reads text as a value, and '{value.Type.Name}' is already one.");
        }

        if (to <= from)
        {
            throw new ScryValidationException($"'{function}' over a '{value.Type.Name}' would narrow it, which is not carried: the database truncates where the CLR rounds.");
        }

        // Converted as the nullable it may be, so a null widens to a null rather than faulting.
        var lifted = Nullable.GetUnderlyingType(target.Type) is not null;
        if (lifted)
        {
            return Expression.Convert(target, QueryComposition.Close(typeof(Nullable<>), result));
        }

        return Expression.Convert(target, result);
    }

    static Expression BuildStringFrom(Expression target, bool invariant)
    {
        var value = NonNullable(target);
        if (value.Type == typeof(string))
        {
            return value;
        }

        if (value.Type.IsEnum)
        {
            throw new ScryValidationException(
                "ToString is not supported over an enum: its text is a member name the database does not hold, so the conversion would yield the underlying number instead.");
        }

        if (!convertibleToText.Contains(value.Type))
        {
            throw new ScryValidationException($"ToString is not supported over '{value.Type.Name}'.");
        }

        // In memory ToString reads the current culture — a decimal's separator, a date's order — where
        // the provider's CONVERT reads none. Bound to the invariant overload there, where the type has
        // one; a type without one spells itself the same under every culture.
        if (invariant &&
            Method(value.Type, "ToString", typeof(IFormatProvider)) is { } cultured)
        {
            return Expression.Call(value, cultured, invariantCulture);
        }

        return Expression.Call(value, Method(value.Type, "ToString")!);
    }

    static Expression invariantCulture = Expression.Constant(CultureInfo.InvariantCulture, typeof(IFormatProvider));

    // The scalar shapes a relational provider can render as text. Deliberately a list rather than
    // "anything with a ToString": every CLR type has one, and almost none of them mean anything in SQL.
    static HashSet<Type> convertibleToText =
    [
        typeof(bool),
        typeof(char),
        typeof(sbyte),
        typeof(byte),
        typeof(short),
        typeof(ushort),
        typeof(int),
        typeof(uint),
        typeof(long),
        typeof(ulong),
        typeof(float),
        typeof(double),
        typeof(decimal),
        typeof(DateTime),
        typeof(Date),
        typeof(Time),
        typeof(DateTimeOffset),
        typeof(TimeSpan),
        typeof(Guid),
        typeof(byte[])
    ];

    /// <summary>
    /// Joins two operands into a string, reproducing the shape C# compiles <c>+</c> to.
    /// </summary>
    /// <remarks>
    /// A string operand is left alone and only a non-string one is boxed, which is what tells the
    /// provider which side is already text. Converting both instead loses that: the operands become
    /// indistinguishable and the provider reads the whole thing as arithmetic, casting the string to a
    /// number and failing at execution.
    /// </remarks>
    static Expression BuildConcat(Expression left, Expression right)
    {
        if (left.Type == typeof(string) &&
            right.Type == typeof(string))
        {
            return Expression.Call(stringConcat, left, right);
        }

        return Expression.Add(ConcatOperand(left), ConcatOperand(right), stringConcatObjects);
    }

    static Expression ConcatOperand(Expression expression)
    {
        if (expression.Type == typeof(string))
        {
            return expression;
        }

        EnsureNotNodaTime(expression.Type, nameof(KnownFunction.StringConcat));
        return Expression.Convert(expression, typeof(object));
    }

    // A NodaTime value is compared and never taken apart or computed on. What a provider makes of one of
    // its members or methods differs by provider, and under a value converter it is a fault. TemporalProperty
    // finds a member by its name on whatever type it is given, so without this a request could still ask.
    static void EnsureNotNodaTime(Type type, string operation)
    {
        if (NodaTypes.Contains(type))
        {
            var name = (Nullable.GetUnderlyingType(type) ?? type).Name;
            throw new ScryValidationException($"'{operation}' is not supported over a NodaTime '{name}', which is compared, ordered, grouped and returned as it is. Compare it with a range, or compute on the value after the query returns.");
        }
    }

    // Held against a database alone: a source in memory compares to the nanosecond, as the same LINQ would.
    void EnsureFitsAColumn(object value, string text, Expression row)
    {
        if (NodaTypes.Contains(value.GetType()) &&
            !InMemory(row) &&
            !NodaText.FitsAColumn(value))
        {
            throw new ScryValidationException($"'{text}' is finer than 100 nanoseconds, or outside the years 1 to 9999. No database column holds such a value, so comparing with it would leave out rows or return ones it should not. Round it first.");
        }
    }

    /// <summary>
    /// Refuses to order values in memory that NodaTime gives no order, where a database has one of its
    /// own for the column. Left to run, LINQ would fault on the first two it compared.
    /// </summary>
    public static void EnsureOrderedInMemory(Type type, string operation)
    {
        if (NodaTypes.Contains(type) &&
            !NodaTypes.IsOrdered(type))
        {
            throw new ScryValidationException($"'{operation}' over an OffsetDateTime is not supported by a source held in memory: NodaTime gives it no order, since two can be compared by moment or by wall clock. Expose an Instant to order by.");
        }
    }

    static Expression ConvertTo(Expression expression, Type target)
    {
        if (expression.Type == target)
        {
            return expression;
        }

        return Expression.Convert(expression, target);
    }

    // The row is what the constant stands beside, or null for one this server read off a row itself.
    Expression BuildConstant(ConstNode constant, Type? expected, Expression? row)
    {
        var target = expected ?? TagToType(constant.Tag);
        var underlying = Nullable.GetUnderlyingType(target) ?? target;

        if (constant.Value is null ||
            constant.Tag == ClrTypeTag.Null)
        {
            if (target.IsValueType &&
                Nullable.GetUnderlyingType(target) is null)
            {
                var nullable = QueryComposition.Close(typeof(Nullable<>), target);
                return Expression.Constant(null, nullable);
            }

            return Expression.Constant(null, target);
        }

        var parsed = ParseValue(constant.Value, underlying);
        if (row is not null)
        {
            EnsureFitsAColumn(parsed, constant.Value, row);
        }

        return Parameterization.Parameterize(parsed, underlying);
    }

    MethodCallExpression BuildAggregate(AggregateNode aggregate, ParameterExpression group, Type element)
    {
        // A filtered aggregate folds the rows its predicate keeps — g.Where(pred).Sum(…) — which the
        // provider folds into the aggregate itself: SUM(CASE WHEN pred THEN … END).
        Expression source = group;
        if (aggregate.Predicate is { } filtered)
        {
            source = Expression.Call(
                QueryComposition.Close(enumerableWhere, element),
                source,
                BuildPredicate(filtered, element));
        }

        // A distinct aggregate folds the distinct selected values — g.Select(sel).Distinct().Fold() —
        // so the fold runs bare over the values rather than through a selector.
        if (aggregate.Distinct)
        {
            if (aggregate.Selector is not { } distinctSelector)
            {
                throw new ScryValidationException("A distinct aggregate requires a selector.");
            }

            // Any expression over the row, not only a member: a narrow member arrives under the
            // widening C# bound the fold's overload through, which the client carries as a cast.
            var valueParameter = Expression.Parameter(element, "x");
            var distinctly = Enter(Folded());
            var valueBody = Build(distinctSelector, valueParameter, null);
            Leave(distinctly);

            // SQL's distinct aggregates skip nulls where Distinct() keeps one, so a row whose value
            // is absent is filtered first — the same normalization the text aggregate applies, in the
            // same rows-before-values shape the provider composes — and the answer then reads
            // identically from either source.
            if (Nullable.GetUnderlyingType(valueBody.Type) is not null ||
                !valueBody.Type.IsValueType)
            {
                var notNull = Expression.Lambda(
                    Expression.NotEqual(valueBody, Expression.Constant(null, valueBody.Type)),
                    valueParameter);
                source = Expression.Call(QueryComposition.Close(enumerableWhere, element), source, notNull);
            }

            if (aggregate.Function is AggregateFn.Sum or AggregateFn.Average)
            {
                valueBody = PromoteForFold(valueBody, aggregate.Function.ToString());
            }

            var values = Expression.Call(
                QueryComposition.Close(enumerableSelect, element, valueBody.Type),
                source,
                Expression.Lambda(valueBody, valueParameter));
            var distinct = Expression.Call(QueryComposition.Close(enumerableDistinct, valueBody.Type), values);

            return aggregate.Function switch
            {
                AggregateFn.Count => Expression.Call(QueryComposition.Close(enumerableCount, valueBody.Type), distinct),
                AggregateFn.Sum => Expression.Call(BareFold("Sum", valueBody.Type), distinct),
                AggregateFn.Average => Expression.Call(BareFold("Average", valueBody.Type), distinct),
                AggregateFn.Min => BareMinOrMax("Min", distinct, valueBody.Type, InMemory(group)),
                AggregateFn.Max => BareMinOrMax("Max", distinct, valueBody.Type, InMemory(group)),
                _ => throw new ScryValidationException($"Unsupported aggregate '{aggregate.Function}'.")
            };
        }

        if (aggregate.Function == AggregateFn.Count)
        {
            return Expression.Call(QueryComposition.Close(enumerableCount, element), source);
        }

        if (aggregate.Selector is not { } selected)
        {
            throw new ScryValidationException($"Aggregate '{aggregate.Function}' requires a selector.");
        }

        var selectorParameter = Expression.Parameter(element, "x");
        var folding = Enter(Folded());
        var selectorBody = Build(selected, selectorParameter, null);
        Leave(folding);
        if (aggregate.Function is AggregateFn.Sum or AggregateFn.Average)
        {
            selectorBody = PromoteForFold(selectorBody, aggregate.Function.ToString());
        }

        var selector = Expression.Lambda(selectorBody, selectorParameter);
        var returnType = selectorBody.Type;

        // The text aggregate. SQL leaves STRING_AGG's concatenation order unspecified, so the joined
        // values are ordered by themselves — WITHIN GROUP on SQL Server, the same OrderBy in memory —
        // and null values are filtered first, which is what STRING_AGG does on its own and string.Join
        // does not. The answer then reads identically from either source.
        if (aggregate.Function == AggregateFn.Join)
        {
            if (returnType != typeof(string))
            {
                throw new ScryValidationException($"Join aggregates text; its selector reads a '{returnType.Name}'.");
            }

            if (aggregate.Separator is not { } separator)
            {
                throw new ScryValidationException("Join requires a separator.");
            }

            var notNull = Expression.Lambda(
                Expression.NotEqual(selectorBody, Expression.Constant(null, typeof(string))),
                selectorParameter);
            var present = Expression.Call(QueryComposition.Close(enumerableWhere, element), source, notNull);
            var values = Expression.Call(QueryComposition.Close(enumerableSelect, element, typeof(string)), present, selector);

            var value = Expression.Parameter(typeof(string), "v");
            var ordered = Expression.Call(
                QueryComposition.Close(enumerableOrderBy, typeof(string), typeof(string)),
                values,
                Expression.Lambda(value, value));
            if (InMemory(group))
            {
                ordered = Expression.Call(
                    QueryComposition.Close(enumerableOrderByComparing, typeof(string), typeof(string)),
                    values,
                    Expression.Lambda(value, value),
                    ordinalText);
            }

            // The separator is the client's, and travels as every other client value does: bound, so
            // one plan serves every separator a client sends rather than one per distinct string.
            return Expression.Call(stringJoinValues, Parameterization.Parameterize(separator, typeof(string)), ordered);
        }

        return aggregate.Function switch
        {
            AggregateFn.Sum => Expression.Call(SumOrAverage("Sum", element, returnType), source, selector),
            AggregateFn.Average => Expression.Call(SumOrAverage("Average", element, returnType), source, selector),
            AggregateFn.Min => MinOrMax("Min", element, source, selector, InMemory(group)),
            AggregateFn.Max => MinOrMax("Max", element, source, selector, InMemory(group)),
            _ => throw new ScryValidationException($"Unsupported aggregate '{aggregate.Function}'.")
        };
    }

    // The selector-less folds a distinct aggregate runs over its values. Sum and Average have one
    // non-generic overload per numeric type; Min and Max use the generic single-argument form.
    static MethodInfo BareFold(string name, Type valueType) =>
        bareFolds.GetOrAdd(
            (name, valueType),
            key => typeof(Enumerable).GetMethods()
                .Single(_ =>
                    _.Name == key.Item1 &&
                    !_.IsGenericMethodDefinition &&
                    _.GetParameters().Length == 1 &&
                    _.GetParameters()[0].ParameterType == QueryComposition.Close(typeof(IEnumerable<>), key.Item2)));

    // Min and Max of text over an in-memory source compare ordinally, as its ordering does: the
    // default comparer is the current culture's, which answers per request.
    static MethodCallExpression BareMinOrMax(string name, Expression values, Type value, bool inMemory)
    {
        if (inMemory)
        {
            EnsureOrderedInMemory(value, name);
        }

        if (inMemory &&
            value == typeof(string))
        {
            return Expression.Call(name == "Min" ? enumerableMinComparing : enumerableMaxComparing, values, ordinalText);
        }

        return Expression.Call(bareMinMax.GetOrAdd((name, value), BareMinOrMax), values);
    }

    static MethodCallExpression MinOrMax(string name, Type element, Expression source, LambdaExpression selector, bool inMemory)
    {
        if (inMemory)
        {
            EnsureOrderedInMemory(selector.ReturnType, name);
        }

        if (inMemory &&
            selector.ReturnType == typeof(string))
        {
            var values = Expression.Call(QueryComposition.Close(enumerableSelect, element, typeof(string)), source, selector);
            return BareMinOrMax(name, values, typeof(string), inMemory);
        }

        return Expression.Call(MinOrMax(name, element, selector.ReturnType), source, selector);
    }

    static MethodInfo BareMinOrMax((string Name, Type Value) key) =>
        typeof(Enumerable).GetMethods()
            .Single(_ =>
                _.Name == key.Name &&
                _.IsGenericMethodDefinition &&
                _.GetGenericArguments().Length == 1 &&
                _.GetParameters().Length == 1)
            .MakeGenericMethod(key.Value);

    static ConcurrentDictionary<(string, Type), MethodInfo> bareFolds = new();
    static ConcurrentDictionary<(string, Type), MethodInfo> bareMinMax = new();

    static MethodInfo enumerableDistinct = typeof(Enumerable).GetMethods()
        .Single(_ => _.Name == "Distinct" &&
                     _.GetParameters().Length == 1);

    static MethodInfo SumOrAverage(string name, Type element, Type selectorReturnType) =>
        aggregateMethods.GetOrAdd(
            (name, element, selectorReturnType),
            // Sum/Average have one selector overload per numeric type (int, decimal, …), generic only
            // in the source element — pick it by the selector's return type, then close it.
            key => typeof(Enumerable).GetMethods()
                .Single(_ =>
                    _.Name == key.name &&
                    _.IsGenericMethodDefinition &&
                    _.GetParameters().Length == 2 &&
                    _.GetParameters()[1].ParameterType.GetGenericArguments()[1] == key.result)
                .MakeGenericMethod(key.element));

    static MethodInfo MinOrMax(string name, Type element, Type selectorReturnType) =>
        aggregateMethods.GetOrAdd(
            (name, element, selectorReturnType),
            // Min/Max use the fully generic Min<TSource,TResult>(source, selector) overload, closed
            // over both the element and the selector's return type.
            key => typeof(Enumerable).GetMethods()
                .Single(_ =>
                    _.Name == key.name &&
                    _.IsGenericMethodDefinition &&
                    _.GetGenericArguments().Length == 2 &&
                    _.GetParameters().Length == 2)
                .MakeGenericMethod(key.element, key.result));

    static NewArrayExpression ToObjectArray(List<Expression> leaves) =>
        Expression.NewArrayInit(typeof(object), leaves.Select(Box));

    static Expression Box(Expression expression)
    {
        if (expression.Type == typeof(object))
        {
            return expression;
        }

        return Expression.Convert(expression, typeof(object));
    }

    /// <summary>
    /// The type to read a constant at when it sits opposite <paramref name="other"/> in an arithmetic
    /// expression — or, through <see cref="BuildComparand"/>, a comparison: its own, when that is
    /// wider, and otherwise the type it is being combined with.
    /// </summary>
    /// <remarks>
    /// Reading it at the other operand's type is what makes a bare literal take the member's type
    /// rather than its own, and it is the only way a value whose CLR type the wire has no tag for — an
    /// unsigned or narrow integer, which is sent as a string — can be parsed at all. But it must not
    /// narrow a constant that was written wider than the member, which is what silently turns a
    /// floating-point expression into an integer one.
    /// </remarks>
    static Type Widest(Type other, Node node)
    {
        if (node is not ConstNode constant)
        {
            return other;
        }

        var declared = TagToType(constant.Tag);
        var value = Nullable.GetUnderlyingType(other) ?? other;

        if (Rank(declared) is { } declaredRank && Rank(value) is { } valueRank && declaredRank > valueRank)
        {
            return declared;
        }

        return other;
    }

    /// <summary>
    /// Applies C#'s numeric promotion to the operands of an arithmetic expression: both are converted
    /// to the widest of their types before the operation.
    /// </summary>
    /// <remarks>
    /// The client's own cast is not on the wire — translation drops conversions, since nearly all of
    /// them are nullable lifting or enum boxing that the server reproduces anyway — so the promotion is
    /// reapplied here from the operand types themselves. Without it an expression written to evaluate
    /// in floating point would be computed in an integer member's type and silently answer something
    /// else. Nullability is preserved, so a null operand still propagates rather than becoming a zero.
    /// </remarks>
    static void Promote(ref Expression left, ref Expression right)
    {
        var leftValue = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        var rightValue = Nullable.GetUnderlyingType(right.Type) ?? right.Type;

        if (leftValue == rightValue ||
            Rank(leftValue) is not { } leftRank ||
            Rank(rightValue) is not { } rightRank)
        {
            return;
        }

        var target = leftRank >= rightRank ? leftValue : rightValue;

        // A nullable operand makes the whole expression nullable, exactly as it does in C#.
        if (Nullable.GetUnderlyingType(left.Type) is not null ||
            Nullable.GetUnderlyingType(right.Type) is not null)
        {
            target = QueryComposition.Close(typeof(Nullable<>), target);
        }

        left = ConvertTo(left, target);
        right = ConvertTo(right, target);
    }

    // Only pairs C# itself would have promoted can reach here, so the ordering needs no rule for the
    // pairs C# refuses to convert between — decimal and double have no implicit conversion either way,
    // so an expression mixing them could not have been written.
    static int? Rank(Type type) =>
        Type.GetTypeCode(type) switch
        {
            TypeCode.Byte or TypeCode.SByte => 1,
            TypeCode.Int16 or TypeCode.UInt16 => 2,
            TypeCode.Int32 or TypeCode.UInt32 => 3,
            TypeCode.Int64 or TypeCode.UInt64 => 4,
            TypeCode.Decimal => 5,
            TypeCode.Single => 6,
            TypeCode.Double => 7,
            _ => null
        };

    static void Coerce(ref Expression left, ref Expression right)
    {
        if (left.Type == right.Type)
        {
            return;
        }

        var leftNullable = Nullable.GetUnderlyingType(left.Type);
        var rightNullable = Nullable.GetUnderlyingType(right.Type);

        if (leftNullable == right.Type)
        {
            right = Expression.Convert(right, left.Type);
        }
        else if (rightNullable == left.Type)
        {
            left = Expression.Convert(left, right.Type);
        }
    }

    // The methods the builder can emit are a fixed, deterministic set, so scanning string/Enumerable
    // metadata on every query is wasted work. Resolve them once. One ExpressionBuilder is shared across
    // all concurrent requests (it hangs off the singleton ScryProcessor), so these caches are static
    // and thread-safe.
    static MethodInfo stringContains = StringMethod("Contains", typeof(string));
    static MethodInfo stringStartsWith = StringMethod("StartsWith", typeof(string));
    static MethodInfo stringEndsWith = StringMethod("EndsWith", typeof(string));
    static MethodInfo stringToLower = StringMethod("ToLower");
    static MethodInfo stringToUpper = StringMethod("ToUpper");
    static MethodInfo stringIsNullOrEmpty = StringMethod("IsNullOrEmpty", typeof(string));
    static MethodInfo stringIsNullOrWhiteSpace = StringMethod("IsNullOrWhiteSpace", typeof(string));
    static MethodInfo stringTrim = StringMethod("Trim");
    static MethodInfo stringTrimStart = StringMethod("TrimStart");
    static MethodInfo stringTrimEnd = StringMethod("TrimEnd");
    static MethodInfo stringSubstring = StringMethod("Substring", typeof(int));
    static MethodInfo stringSubstringWithLength = StringMethod("Substring", typeof(int), typeof(int));
    static MethodInfo stringIndexOf = StringMethod("IndexOf", typeof(string));
    static MethodInfo stringReplace = StringMethod("Replace", typeof(string), typeof(string));
    static MethodInfo stringConcat = StringMethod("Concat", typeof(string), typeof(string));
    static MethodInfo stringConcatObjects = StringMethod("Concat", typeof(object), typeof(object));

    static PropertyInfo stringLength = typeof(string).GetProperty(nameof(string.Length))!;

    static MethodInfo enumHasFlag = typeof(Enum).GetMethod("HasFlag")!;

    // The first and last character of a string, and the questions about a binary member's bytes. Each
    // is an Enumerable static closed over the element the provider recognizes — char for text, byte
    // for binary — which is the shape the SQL Server translator matches on.
    static MethodInfo stringFirstOrDefault = EnumerableMethod("FirstOrDefault", 1).MakeGenericMethod(typeof(char));
    static MethodInfo stringLastOrDefault = EnumerableMethod("LastOrDefault", 1).MakeGenericMethod(typeof(char));
    static MethodInfo bytesContains = EnumerableMethod("Contains", 2).MakeGenericMethod(typeof(byte));
    // ElementAt carries an Index overload alongside its int one, so it is resolved by the argument
    // type rather than by parameter count: the provider translates the int spelling and knows nothing
    // of the other.
    static MethodInfo bytesElementAt = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(_ => _.Name == "ElementAt" && _.GetParameters()[^1].ParameterType == typeof(int))
        .MakeGenericMethod(typeof(byte));

    static MethodInfo enumerableSelect = typeof(Enumerable).GetMethods()
        .Single(_ => _.Name == "Select" && _.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2);

    static MethodInfo enumerableToList = typeof(Enumerable).GetMethods()
        .Single(_ => _.Name == "ToList" && _.GetParameters().Length == 1);

    static MethodInfo enumerableOrderBy = typeof(Enumerable).GetMethods()
        .Single(_ => _.Name == "OrderBy" && _.GetParameters().Length == 2);

    static MethodInfo stringJoinValues = typeof(string).GetMethod("Join", [typeof(string), typeof(IEnumerable<string>)])!;

    static MethodInfo convertToInt32 = typeof(Convert).GetMethod("ToInt32", [typeof(string)])!;
    static MethodInfo convertToInt64 = typeof(Convert).GetMethod("ToInt64", [typeof(string)])!;
    static MethodInfo convertToDecimal = typeof(Convert).GetMethod("ToDecimal", [typeof(string)])!;
    static MethodInfo convertToDouble = typeof(Convert).GetMethod("ToDouble", [typeof(string)])!;
    static MethodInfo convertToBoolean = typeof(Convert).GetMethod("ToBoolean", [typeof(string)])!;
    static MethodInfo convertToByte = typeof(Convert).GetMethod("ToByte", [typeof(string)])!;
    static MethodInfo convertToInt16 = typeof(Convert).GetMethod("ToInt16", [typeof(string)])!;

    // float.Parse rather than Convert.ToSingle: the provider translates Parse for every numeric type
    // but carries no ToSingle conversion.
    static MethodInfo singleParse = typeof(float).GetMethod("Parse", [typeof(string)])!;


    // The generic Contains<TSource>(source, value) definition, closed per member type by BuildIn.
    static MethodInfo enumerableContains = typeof(Enumerable).GetMethods()
        .Single(_ =>
            _ is { Name: "Contains", IsGenericMethodDefinition: true } &&
            _.GetParameters().Length == 2);

    // The collection-subquery methods, closed per element type. Enumerable rather than Queryable: a
    // navigation collection is an IEnumerable in the expression tree, which is the shape EF translates
    // into a correlated subquery.
    static MethodInfo enumerableAny = EnumerableMethod("Any", 1);
    static MethodInfo enumerableAll = EnumerableMethod("All", 2);

    // Where has an indexed overload too; the wanted one takes Func<TSource, bool> — two generic
    // arguments — rather than Func<TSource, int, bool>.
    static MethodInfo enumerableWhere = typeof(Enumerable).GetMethods()
        .Single(_ =>
            _ is { Name: "Where", IsGenericMethodDefinition: true } &&
            _.GetParameters().Length == 2 &&
            _.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2);

    static MethodInfo EnumerableMethod(string name, int parameters) =>
        typeof(Enumerable).GetMethods()
            .Single(_ =>
                _.Name == name &&
                _.IsGenericMethodDefinition &&
                _.GetGenericArguments().Length == 1 &&
                _.GetParameters().Length == parameters &&
                _.GetParameters()[0].ParameterType.IsGenericType &&
                _.GetParameters()[0].ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>));

    // string.Compare(string, string) — the seek predicate uses it so a string ordering key rebinds to
    // a SQL relational comparison (EF has no translation for the > / < operators on string directly).
    static MethodInfo stringCompare = StringMethod("Compare", typeof(string), typeof(string));

    // The generic Count<TSource>(source) definition is type-independent; only MakeGenericMethod varies.
    static MethodInfo enumerableCount = typeof(Enumerable).GetMethods()
        .Single(_ =>
            _ is { Name: "Count", IsGenericMethodDefinition: true } &&
            _.GetParameters().Length == 1);

    // Closed Sum/Average/Min/Max methods, keyed by (name, element type, selector return type). The
    // key space is bounded by the queryable schema, so this never grows unboundedly.
    static ConcurrentDictionary<(string name, Type element, Type result), MethodInfo> aggregateMethods = new();

    /// <summary>
    /// Whether the row is one of an in-memory source, where a string member runs under LINQ to Objects
    /// rather than as SQL. The culture-sensitive members — a prefix, a suffix, a search, a casing, a
    /// three-way comparison, the conversions between text and a value — are bound to their ordinal or
    /// invariant forms there: a relational provider answers by the column's collation whatever the
    /// request's culture, and the same wire request over an in-memory source should be as steady, not
    /// answer per Accept-Language. The same source rounds a midpoint as the provider does, too.
    /// </summary>
    bool InMemory(Expression row)
    {
        var type = IsGrouping(row.Type) ? row.Type.GetGenericArguments()[1] : row.Type;
        return schema.TryGetSourceForType(type, out var source) &&
               source.Kind == SourceKind.Poco;
    }

    static Expression ordinal = Expression.Constant(StringComparison.Ordinal);
    static MethodInfo stringStartsWithOrdinal = StringMethod("StartsWith", typeof(string), typeof(StringComparison));
    static MethodInfo stringEndsWithOrdinal = StringMethod("EndsWith", typeof(string), typeof(StringComparison));
    static MethodInfo stringIndexOfOrdinal = StringMethod("IndexOf", typeof(string), typeof(StringComparison));
    static MethodInfo stringToLowerInvariant = StringMethod("ToLowerInvariant");
    static MethodInfo stringToUpperInvariant = StringMethod("ToUpperInvariant");
    static MethodInfo stringCompareOrdinal = StringMethod("CompareOrdinal", typeof(string), typeof(string));
    static MethodInfo mathSign = typeof(Math).GetMethod(nameof(Math.Sign), [typeof(int)])!;

    /// <summary>How text is ordered over an in-memory source: ordinally, as it is compared there.</summary>
    internal static Expression ordinalText = Expression.Constant(StringComparer.Ordinal, typeof(IComparer<string>));

    static MethodInfo enumerableMinComparing = ComparingFold(typeof(Enumerable), "Min");
    static MethodInfo enumerableMaxComparing = ComparingFold(typeof(Enumerable), "Max");

    internal static MethodInfo ComparingFold(Type over, string name) =>
        over.GetMethods()
            .Single(_ =>
                _.Name == name &&
                _.IsGenericMethodDefinition &&
                _.GetGenericArguments().Length == 1 &&
                _.GetParameters().Length == 2 &&
                _.GetParameters()[1].ParameterType.IsGenericType &&
                _.GetParameters()[1].ParameterType.GetGenericTypeDefinition() == typeof(IComparer<>))
            .MakeGenericMethod(typeof(string));

    static MethodInfo enumerableOrderByComparing = typeof(Enumerable).GetMethods()
        .Single(_ => _.Name == "OrderBy" && _.GetParameters().Length == 3);

    static MethodInfo StringMethod(string name, params Type[] parameters) =>
        typeof(string).GetMethod(name, parameters) ??
        throw new ScryValidationException($"string.{name} not found.");

    static Type TagToType(ClrTypeTag tag) =>
        tag switch
        {
            ClrTypeTag.String => typeof(string),
            ClrTypeTag.Boolean => typeof(bool),
            ClrTypeTag.Int32 => typeof(int),
            ClrTypeTag.Int64 => typeof(long),
            ClrTypeTag.Decimal => typeof(decimal),
            ClrTypeTag.Double => typeof(double),
            ClrTypeTag.DateTime => typeof(DateTime),
            ClrTypeTag.DateOnly => typeof(Date),
            ClrTypeTag.Guid => typeof(Guid),
            ClrTypeTag.Bytes => typeof(byte[]),
            _ => typeof(string)
        };

    /// <summary>
    /// Parses one attachment key off the wire into the key member's own type. The same reconciliation
    /// a constant in a predicate gets, and for the same reason: the wire's tag is a hint, and the type
    /// that is actually constructed comes from the schema.
    /// </summary>
    public object ParseKey(string value, Type memberType) =>
        ParseValue(value, Nullable.GetUnderlyingType(memberType) ?? memberType);

    /// <summary>
    /// Parses a wire constant into <paramref name="underlying"/> — the member's own type, resolved
    /// from the schema, never from the wire's tag.
    /// </summary>
    object ParseValue(string value, Type underlying)
    {
        if (underlying.IsEnum)
        {
            var resolved = schema.ResolveEnumValue(underlying, value);
            object parsed;
            try
            {
                parsed = Enum.Parse(underlying, resolved);
            }
            // A value the client knows and the server does not — a stale client after the value was
            // renamed (without a [PreviousNames] entry) or removed — or a number past the underlying
            // type's range, which Enum.Parse reads as a number before the check below can refuse it.
            // Each is a rejected query rather than a server fault.
            catch (Exception exception) when (exception is ArgumentException or OverflowException)
            {
                throw new ScryValidationException($"'{value}' is not a value of enum '{underlying.Name}'.");
            }

            // Enum.Parse accepts any integer, defined or not, and an undefined one matches nothing —
            // or, for a flags enum, matches by bits nobody named. A defined value or combination
            // spells itself as names; only an undefined one spells itself as its number.
            var spelled = parsed.ToString()!;
            if (spelled.Length > 0 &&
                (char.IsAsciiDigit(spelled[0]) || spelled[0] == '-'))
            {
                throw new ScryValidationException($"'{value}' is not a value of enum '{underlying.Name}'.");
            }

            return parsed;
        }

        try
        {
            return ParseScalar(value, underlying);
        }
        // A value that does not parse as the member's type is a malformed request — most often a
        // client generated before the member's representation changed server-side — so it is reported
        // as a rejected query rather than surfacing as a server fault.
        catch (Exception exception) when (
            exception is
                FormatException or
                OverflowException or
                InvalidCastException or
                ArgumentException)
        {
            throw new ScryValidationException($"'{value}' is not a valid {underlying.Name} value.");
        }
    }

    static object ParseScalar(string value, Type underlying)
    {
        var culture = CultureInfo.InvariantCulture;
        if (underlying == typeof(string))
        {
            return value;
        }

        if (underlying == typeof(bool))
        {
            return bool.Parse(value);
        }

        // C# promotes char to int to compare it, so the literal reaches the wire as a code point about
        // as often as it does as the character itself. Both spell the same value.
        if (underlying == typeof(char))
        {
            if (value.Length == 1)
            {
                return value[0];
            }

            if (int.TryParse(value, NumberStyles.Integer, culture, out var code) &&
                code is >= char.MinValue and <= char.MaxValue)
            {
                return (char)code;
            }

            throw new ScryValidationException($"'{value}' is not a character.");
        }

        if (underlying == typeof(int))
        {
            return int.Parse(value, culture);
        }

        if (underlying == typeof(long))
        {
            return long.Parse(value, culture);
        }

        if (underlying == typeof(decimal))
        {
            return decimal.Parse(value, culture);
        }

        if (underlying == typeof(double))
        {
            return double.Parse(value, culture);
        }

        if (underlying == typeof(DateTime))
        {
            return DateTime.Parse(value, culture, DateTimeStyles.RoundtripKind);
        }

        if (underlying == typeof(Date))
        {
            return Date.Parse(value, culture);
        }

        if (underlying == typeof(Time))
        {
            return Time.Parse(value, culture);
        }

        if (underlying == typeof(DateTimeOffset))
        {
            return DateTimeOffset.Parse(value, culture, DateTimeStyles.RoundtripKind);
        }

        // An elapsed time travels as its constant spelling — 01:02:03.4560000 — which is also how a
        // cursor spells one; Convert.ChangeType has no reading of it and would refuse every one.
        if (underlying == typeof(TimeSpan))
        {
            return TimeSpan.Parse(value, culture);
        }

        if (underlying == typeof(Guid))
        {
            return Guid.Parse(value);
        }

        if (underlying == typeof(byte[]))
        {
            return Convert.FromBase64String(value);
        }

        if (NodaTypes.Contains(underlying))
        {
            return NodaText.Read(value, underlying);
        }

        return Convert.ChangeType(value, underlying, culture);
    }
}
