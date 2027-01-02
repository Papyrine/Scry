/// <summary>
/// The server's authoritative allow-list, built once from the model assembly's annotations. The
/// generator and the server derive the same surface from the same attributes; this is the runtime
/// source of truth that every incoming query is validated against.
/// </summary>
sealed partial class Schema
{
    Dictionary<string, ScrySource> sources = new(StringComparer.Ordinal);
    Dictionary<Type, TypeMeta> types = [];

    // The policied sources keyed by the CLR type a navigation would land on. Only the policied ones:
    // this exists so a traversal can ask whether the type it is stepping into filters its rows, and a
    // source with no policy is nothing for that question to find.
    Dictionary<Type, ScrySource> policiedSources = [];

    // Every source keyed by its CLR type, which is how the denied-row probe finds the rows that own a
    // traversal. Kept apart from the name lookup above: a source answers to previous names too, and a
    // type is exactly one source.
    Dictionary<Type, ScrySource> sourcesByType = [];

    // Previous wire names still answered to, kept apart from the current surface above so they never
    // leak into introspection or the stamp. Enum values are keyed by enum type, then previous name.
    Dictionary<string, ScrySource> sourcePreviousNames = new(StringComparer.Ordinal);
    Dictionary<Type, Dictionary<string, string>> enumPreviousNames = [];

    // Captured for the startup guardrail (ValidateAgainstModel): the CLR types the annotations claim
    // are EF-mapped entities/views versus the ones claimed to be complex value types. The classifiers
    // work from attributes alone; only the live EF model can confirm the claim is right.
    List<Type> entitySourceTypes = [];
    List<Type> complexTypes = [];

    // The cached row policies, for the facade a host invalidates and primes through.
    List<CachedPolicyRegistration> cachedPolicies = [];

    /// <summary>Every cached row policy registered, or nothing where none is.</summary>
    internal IReadOnlyList<CachedPolicyRegistration> CachedPolicies => cachedPolicies;

    public bool TryGetSource(string name, [MaybeNullWhen(false)] out ScrySource source) =>
        sources.TryGetValue(name, out source) ||
        sourcePreviousNames.TryGetValue(name, out source);

    public bool TryGetType(Type type, [MaybeNullWhen(false)] out TypeMeta meta) =>
        types.TryGetValue(type, out meta);

    /// <summary>
    /// The attachment member of a source, for a fetch carrying <paramref name="keyCount"/> key values.
    /// Refused where there is no such member, or its rows are found by a different number of values.
    /// </summary>
    public (ScrySource Source, TypeMeta Type, Member Member) ResolveAttachment(string root, string name, int keyCount)
    {
        if (!TryGetSource(root, out var source))
        {
            throw new ScryValidationException($"Unknown source '{root}'.");
        }

        if (!TryGetType(source.ClrType, out var meta) ||
            !meta.TryGetMember(name, out var member) ||
            member.Kind != MemberKind.Attachment)
        {
            throw new ScryValidationException($"'{name}' is not an attachment member of '{root}'.");
        }

        var keys = meta.AttachmentKeys!;
        if (keys.Count != keyCount)
        {
            throw new ScryValidationException($"'{root}' is keyed by {keys.Count} value(s); the request carried {keyCount}.");
        }

        return (source, meta, member);
    }

    /// <summary>
    /// The source for <paramref name="type"/> where it carries a row policy. A navigation into such a
    /// type is rewritten to read through that policy (see <see cref="NavigationPolicy"/>) rather than
    /// straight off the owner, which is what keeps a policy that filters a source from being walked
    /// around by naming the source as another type's member.
    /// </summary>
    public bool TryGetPoliciedSource(Type type, [MaybeNullWhen(false)] out ScrySource source) =>
        policiedSources.TryGetValue(type, out source);

    /// <summary>
    /// The source a CLR type is exposed as, where it is one at all. A complex type is not, which is
    /// what a caller asking for the rows that own a traversal has to be able to find out.
    /// </summary>
    public bool TryGetSourceForType(Type type, [MaybeNullWhen(false)] out ScrySource source) =>
        sourcesByType.TryGetValue(type, out source);

    /// <summary>Every policied source, for the startup probe that translates each one's rewrite.</summary>
    internal IEnumerable<ScrySource> PoliciedSources => policiedSources.Values;

    /// <summary>Every allow-listed type, for a reader that has no path to resolve one by.</summary>
    internal IEnumerable<TypeMeta> Types => types.Values;

    /// <summary>Every source, for the startup check that each of its policies can be constructed.</summary>
    internal IEnumerable<ScrySource> Sources => sources.Values;

    /// <summary>Every name a source used to have that it still answers to, with the source.</summary>
    internal IEnumerable<KeyValuePair<string, ScrySource>> SourcePreviousNames => sourcePreviousNames;

    /// <summary>
    /// How a type is named to a client: a source's wire name, or the model name introspection
    /// publishes for a type that is not one. What a rejection names, so the message never carries a
    /// CLR name a <c>Name</c> override was chosen to keep off the wire.
    /// </summary>
    public string WireName(Type type)
    {
        if (sourcesByType.TryGetValue(type, out var source))
        {
            return source.Name;
        }

        return $"{type.Name}QueryModel";
    }

    /// <summary>
    /// The sources whose rows may depend on who asked, each with why: one carrying a row or
    /// attachment policy, one carrying a capability a command policy decides, one that can read a
    /// masked member, and a POCO source supplied by a factory, which is given the request's services.
    /// Ordered by name so a startup message names the same one every run.
    /// </summary>
    internal IEnumerable<CallerDependence> CallerDependentSources
    {
        get
        {
            var masked = ReachingMasks();
            foreach (var source in sources.Values.OrderBy(_ => _.Name, StringComparer.Ordinal))
            {
                if (source.Policies.Count > 0 ||
                    source.AttachmentPolicy is not null)
                {
                    yield return new(source.Name, "carries a policy, so its rows depend on who asked", Hint: null);
                }
                else if (CarriesPoliciedCapability(source))
                {
                    yield return new(source.Name, "carries a capability decided by a policy, so its rows depend on who asked", Hint: null);
                }
                else if (masked.Contains(source.ClrType))
                {
                    yield return new(source.Name, "reads a masked member, whose value depends on who asked", Hint: null);
                }
                else if (source.FactorySupplied)
                {
                    yield return new(
                        source.Name,
                        "is supplied by a factory, which is given the request's services and may answer by who asked",
                        "Data that is the same for every caller is registered as the collection itself, which asks nothing of the caller.");
                }
            }
        }
    }

    // A capability is decided per call by its command's policy — false where Allow refuses the caller,
    // the policy's Rows read against the row where it has them — so the same row reads differently
    // for two callers, with nothing in the URL to say which asked. One with no policy is true for
    // everyone, and asks nothing of the caller.
    // A capability not tied to a command always has a policy, so always carries the caller. So does one
    // the host's read-only policy decides first, which may answer by who asked as any policy may.
    bool CarriesPoliciedCapability(ScrySource source) =>
        types[source.ClrType].Members.Values
            .Any(_ => _.Kind == MemberKind.Capability &&
                      (capabilities.ContainsKey(_.Command!) ||
                       commands.TryGetValue(_.Command!, out var command) &&
                       (command.Policy is not null || command.ReadOnly is not null)));

    /// <summary>
    /// Maps an enum value name off the wire to its current name, translating one a client was
    /// generated against before the value was renamed. Unknown names are returned unchanged, so the
    /// caller reports them against the real enum.
    /// </summary>
    public string ResolveEnumValue(Type enumType, string name)
    {
        if (enumPreviousNames.TryGetValue(enumType, out var previous) &&
            previous.TryGetValue(name, out var current))
        {
            return current;
        }

        return name;
    }

    /// <summary>
    /// The enum renames declared by [PreviousNames], in wire form: current value name to the previous
    /// names still honoured. Attached to responses for a drifted client, whose reader resolves a value
    /// name it does not know to one it does — the response-side counterpart of
    /// <see cref="ResolveEnumValue"/>. Empty when no exposed enum value carries a previous name.
    /// </summary>
    public IReadOnlyList<EnumAlias> EnumAliases { get; private set; } = [];

    /// <summary>
    /// Whether any allow-listed member anywhere carries <c>[BinaryTransfer]</c>. False for almost every
    /// model, and the only form of the question a batch can ask.
    /// </summary>
    /// <remarks>
    /// A single query decides whether it may spill from its own projection plan, which is exact. A batch
    /// cannot: it commits to one framing for the whole envelope before the first entry runs, and only
    /// entry n's own plan says whether entry n diverts — so entry 1 draining would be a bet that no
    /// later entry produces a part the drained bytes would have had to precede. This answers it the one
    /// way that is sound up front, at the cost of holding a whole batch whole on any model that has a
    /// binary member at all.
    /// </remarks>
    public bool CarriesBinary { get; private set; }

    IReadOnlyList<EnumAlias> BuildEnumAliases() =>
    [
        .. enumPreviousNames
            .SelectMany(entry => entry.Value
                .GroupBy(_ => _.Value)
                .Select(group => new EnumAlias(entry.Key.Name, group.Key, [.. group.Select(_ => _.Key).Order(StringComparer.Ordinal)])))
            .OrderBy(_ => _.EnumName, StringComparer.Ordinal)
            .ThenBy(_ => _.ValueName, StringComparer.Ordinal)
    ];

    /// <summary>
    /// Projects the allow-list into the public introspection contract. Type displays mirror the
    /// source generator's emission exactly, so a client can synthesize byte-compatible query models.
    /// Ordered for deterministic output.
    /// </summary>
    public ScryIntrospection Describe(ScryOptions options)
    {
        var (sourceInfos, typeInfos, enumInfos, commandInfos) = DescribeSurface();
        return new(ScryIntrospection.CurrentVersion, options.MaxPageSize, sourceInfos, typeInfos, enumInfos)
        {
            SchemaStamp = Stamp,
            QueryUrlLimit = options.QueryUrlLimit,
            Commands = commandInfos,
            Capabilities = DescribeCapabilities()
        };
    }

    /// <summary>
    /// A hash of the allow-listed surface, compared against <see cref="QueryRequest.Stamp"/> to
    /// distinguish a stale client from an invalid query. The generator computes the same value over
    /// the same canonical form (the shared SchemaStamp source), so client and server stamps agree
    /// exactly when their queryable surfaces do. Computed once, at build.
    /// </summary>
    public string Stamp { get; private set; } = "";

    string ComputeStamp()
    {
        // Deprecation is deliberately not hashed, matching the generator: [Obsolete] leaves the
        // queryable surface exactly as it was, and hashing it would report every deployed client as
        // stale over what is only a note to whoever next rebuilds one.
        var (sourceInfos, typeInfos, enumInfos, commandInfos) = DescribeSurface();
        return SchemaStamp.Compute(
            sourceInfos.Select(_ => (_.Name, _.Kind, _.Model)).ToList(),
            typeInfos.Select(_ => (_.Model, _.Base, StampMembers(_))).ToList(),
            enumInfos.Select(_ => (_.Name, _.Underlying, _.IsFlags, StampEnumMembers(_))).ToList(),
            commandInfos.Select(_ => (_.Name, _.Target, StampCommandMembers(_))).ToList(),
            commandInfos
                .Select(_ => _.Result)
                .OfType<ScryResultInfo>()
                .DistinctBy(_ => _.Name, StringComparer.Ordinal)
                .Select(_ => (_.Name, _.Properties.Select(_ => (_.Name, _.TypeDisplay)).ToList()))
                .ToList(),
            Capabilities.Select(_ => (_.Name, _.Target?.Name)).ToList());
    }

    /// <summary>
    /// The members a command contributes to the stamp: its payload, plus synthetic members naming the
    /// payload properties its target's key is bound to and the class it answers with. Mirrors
    /// <c>ModelStamp.StampCommandMembers</c>, byte for byte.
    /// </summary>
    static List<(string, string)> StampCommandMembers(ScryCommandInfo command)
    {
        var members = command.Properties
            .Select(_ => (_.Name, _.TypeDisplay))
            .ToList();
        if (command.Keys is {Count: > 0} keys)
        {
            members.Add(("~keys", string.Join(" ", keys)));
        }

        if (command.Result is { } result)
        {
            members.Add(("~result", result.Name));
        }

        return members;
    }

    static List<(string Name, string Value)> StampEnumMembers(ScryEnumInfo enumeration) =>
        enumeration.Values
            .Zip(enumeration.Constants!, (name, value) => (name, value))
            .ToList();

    /// <summary>
    /// The members a type contributes to the stamp: its own, plus — for one carrying an attachment —
    /// a synthetic member naming the key that attachment is fetched by. Mirrors
    /// <c>ModelStamp.StampMembers</c>; <c>~</c> cannot begin an identifier, so the synthetic name
    /// can never collide with a real member's, and a type without an attachment hashes exactly as it
    /// did before attachments existed.
    /// </summary>
    static List<(string, string)> StampMembers(ScryTypeInfo type)
    {
        var members = type.Members
            .Select(_ => (_.Name, _.TypeDisplay))
            .ToList();
        if (type.Keys is { } keys)
        {
            members.Add(("~keys", string.Join(' ', keys)));
        }

        if (Sensitivity(type) is {Length: > 0} sensitive)
        {
            members.Add(("~sensitive", sensitive));
        }

        return members;
    }

    /// <summary>
    /// The sensitivity line a type contributes to the stamp: the members it marks, and <c>*</c> where
    /// the type itself is marked. Present only where something is, so a model that marks nothing hashes
    /// exactly as it did before <c>[Sensitive]</c> existed.
    /// </summary>
    /// <remarks>
    /// Hashed — unlike <c>[Obsolete]</c> — because it changes what an already-deployed client may do
    /// rather than only what it should be told. A client generated before a member was marked keeps
    /// asking in URLs and is refused; moving the stamp is what turns that into a reported staleness
    /// with a regenerate to fix it. <c>*</c> is not a member name, so it cannot collide with one.
    /// </remarks>
    static string Sensitivity(ScryTypeInfo type)
    {
        // Sorted here too, though the members already arrive in name order: the generator meets them
        // in declaration order, and the joined value is hashed whole. Mirrors ModelStamp.Sensitivity.
        var names = type.Members
            .Where(_ => _.IsSensitive)
            .Select(_ => _.Name)
            .OrderBy(_ => _, StringComparer.Ordinal)
            .ToList();
        if (type.IsSensitive)
        {
            names.Insert(0, "*");
        }

        return string.Join(' ', names);
    }

    (List<ScrySourceInfo> Sources, List<ScryTypeInfo> Types, List<ScryEnumInfo> Enums, List<ScryCommandInfo> Commands) DescribeSurface()
    {
        var enums = new DescribedEnums();

        var typeInfos = types.Values
            .OrderBy(_ => _.ClrType.Name, StringComparer.Ordinal)
            .Select(meta => new ScryTypeInfo(
                $"{meta.ClrType.Name}QueryModel",
                // Declared members only. Reflection reports the base's properties here too, but the
                // generated model inherits them, so describing them again would make the two sides
                // disagree about the surface and read as drift on every client.
                Declared(meta)
                    .OrderBy(_ => _.Name, StringComparer.Ordinal)
                    .Select(_ => DescribeMember(_, enums))
                    .ToList())
            {
                Base = meta.Base is { } clrBase ? $"{clrBase.Name}QueryModel" : null,
                Obsolete = ObsoleteOf(meta.ClrType),
                IsSensitive = meta.Sensitive,
                // Carried only where something fetches by it, which keeps every other type's
                // description — and so its stamp — exactly what it was.
                Keys = meta.AttachmentKeys?.Select(_ => _.Name).ToList(),
                Declared = [.. DeclarationOrder(Declared(meta)).Select(_ => _.Name)]
            })
            .ToList();

        var sourceInfos = sources.Values
            .OrderBy(_ => _.Name, StringComparer.Ordinal)
            .Select(_ =>
                new ScrySourceInfo(_.Name, _.Kind.ToString(), $"{_.ClrType.Name}QueryModel")
                {
                    Obsolete = ObsoleteOf(_.ClrType)
                })
            .ToList();

        // Before the enums are listed: an enum a command's payload or result names is re-emitted to
        // clients as surely as one a query model does.
        var commandInfos = DescribeCommands(enums);

        var enumInfos = enums.Values
            .OrderBy(_ => _.Name, StringComparer.Ordinal)
            .ToList();

        return (sourceInfos, typeInfos, enumInfos, commandInfos);
    }

    // The members a type contributes itself: everything it exposes, less whatever its allow-listed
    // base already exposes under the same name.
    IEnumerable<Member> Declared(TypeMeta meta)
    {
        if (meta.Base is not { } clrBase ||
            !types.TryGetValue(clrBase, out var baseMeta))
        {
            return meta.Members.Values;
        }

        return meta.Members.Values.Where(_ => !baseMeta.Members.ContainsKey(_.Name));
    }

    // Members in the order a generated client declares them: what a base that is not itself a model
    // contributes first, as the generator flattens it, then each type's own in the order it declares
    // them. Reflection lists a type's own properties before its base's, so the depth of the type that
    // declares each one decides; within one type, the order reflection gives is the declaration order.
    // A member with no property, a capability, keeps its place at the end.
    static IEnumerable<Member> DeclarationOrder(IEnumerable<Member> members) =>
        members
            .Select((member, index) => (member, index))
            .OrderBy(_ => Depth(_.member.Property?.DeclaringType))
            .ThenBy(_ => _.index)
            .Select(_ => _.member);

    static int Depth(Type? type)
    {
        if (type is null)
        {
            return int.MaxValue;
        }

        var depth = 0;
        for (var at = type.BaseType; at is not null; at = at.BaseType)
        {
            depth++;
        }

        return depth;
    }

    static ScryMemberInfo DescribeMember(Member member, DescribedEnums enums)
    {
        // A capability is backed by no property, so it has no deprecation or sensitivity of its own to
        // publish — only the command it answers for. Mirrors the generator's capability and refusal
        // members: a refusal reads as a string that is null where the command is allowed.
        if (member.Kind == MemberKind.Capability)
        {
            var display = member.IsRefusal ? "string?" : "bool";
            return new(member.Name, display, NeedsNullDefault: false, IsNavigation: false)
            {
                IsCapability = true,
                Command = member.Command
            };
        }

        return DescribeShape(member, enums) with
        {
            Obsolete = ObsoleteAlongOverrides(member.ClrProperty),
            IsSensitive = member.Sensitive,
            IsMasked = member.Masked
        };
    }

    static ScryMemberInfo DescribeShape(Member member, DescribedEnums enums)
    {
        // Mirrors the generator's emission exactly: the schema stamp hashes this string, so any
        // divergence would read as model drift on every client.
        if (member.Kind == MemberKind.Collection)
        {
            var element = CollectionElement(member.Type)!;

            // A collection of values (an EF primitive collection) spells its element as the scalar
            // itself; one of rows spells it as that type's query model.
            var argument = IsScalar(element) ? ScalarShape(element, enums) : $"{element.Name}QueryModel";
            return new(
                member.Name,
                $"global::System.Collections.Generic.IReadOnlyList<{argument}>",
                NeedsNullDefault: true,
                IsNavigation: false,
                IsCollection: true);
        }

        if (member.Kind == MemberKind.Navigation)
        {
            // The member's own unwrap: an optional struct complex member displays as its model, not
            // as Nullable`1.
            return new(member.Name, $"{member.Target.Name}QueryModel?", NeedsNullDefault: false, IsNavigation: true);
        }

        // An attachment is emitted as the handle rather than as the byte[] it is declared as, which is
        // exactly why — unlike [BinaryTransfer] — it moves the schema stamp. Mirrors ModelStamp.Display.
        if (member.Kind == MemberKind.Attachment)
        {
            return new(member.Name, "global::Scry.ScryAttachment", NeedsNullDefault: true, IsNavigation: false)
            {
                IsAttachment = true,
                ContentType = member.ContentType
            };
        }

        var shape = ScalarShape(member.Type, enums);

        // A non-nullable reference-type scalar needs ' = null!;' to satisfy nullable analysis, matching
        // the generator.
        var reference = shape is "string" or "byte[]";

        // A masked value reads as null wherever its policy hides it, so one of a value type that is
        // never null is described as its nullable, to hold that null. Mirrors
        // MetadataModelReader.Masked.
        if (member.Masked &&
            !reference &&
            !shape.EndsWith('?'))
        {
            shape += "?";
        }

        return new(member.Name, shape, NeedsNullDefault: reference, IsNavigation: false);
    }

    /// <summary>
    /// How a scalar is spelled in generated code — as a member's own type, or as the element of a
    /// collection of values. Any enum it names is collected on the way past, since an enum is only
    /// re-emitted to clients when something exposed reaches it.
    /// </summary>
    static string ScalarShape(Type type, DescribedEnums enums)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        var nullable = underlying is not null;
        var actual = underlying ?? type;

        // A BCL enum is on every client already, so it is spelled as itself and never described.
        if (BclEnumDisplay(actual) is { } bclEnum)
        {
            if (nullable)
            {
                return $"{bclEnum}?";
            }

            return bclEnum;
        }

        if (actual.IsEnum)
        {
            enums.Add(actual, DescribeEnum);
            if (nullable)
            {
                return $"{actual.Name}?";
            }

            return actual.Name;
        }

        var display = ScalarDisplay(actual);
        if (display is "string" or "byte[]")
        {
            return display;
        }

        if (nullable)
        {
            return $"{display}?";
        }

        return display;
    }

    /// <summary>
    /// The deprecation an annotated member or type carries, in the form introspection publishes it:
    /// null when it is not <c>[Obsolete]</c>, otherwise the message, or empty when the attribute gave
    /// none. Only the message is read — the <c>error</c> flag is dropped, because an obsolete member
    /// is still one this server validates and executes, and a client build break would claim
    /// otherwise. <c>[QueryIgnore]</c> is the hard stop.
    /// </summary>
    /// <remarks>
    /// <c>inherit: false</c>: a type's deprecation is its own on both sides, as the opt-in attributes
    /// above are, and a property's is read by <see cref="ObsoleteAlongOverrides"/>. Must stay in
    /// lockstep with MetadataModelReader.ObsoleteOf, which the generator reads the same attribute with.
    /// </remarks>
    static string? ObsoleteOf(MemberInfo member)
    {
        if (member.GetCustomAttribute<ObsoleteAttribute>(inherit: false) is not { } obsolete)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(obsolete.Message))
        {
            return "";
        }

        return obsolete.Message;
    }

    /// <summary>
    /// A property's deprecation: that of the nearest of its declarations along the override chain that
    /// the model assembly holds. C# binds a use of an override to the declaration it overrides, so a
    /// deprecated virtual deprecates every override of it — and the generator, which merges the
    /// declarations it reads, describes it that way. A declaration in another assembly is one the
    /// generator cannot read, so it is passed over here too.
    /// </summary>
    static string? ObsoleteAlongOverrides(PropertyInfo property)
    {
        foreach (var declaration in Declarations(property))
        {
            if (declaration.DeclaringType?.Assembly == property.DeclaringType?.Assembly &&
                ObsoleteOf(declaration) is { } obsolete)
            {
                return obsolete;
            }
        }

        return null;
    }

    // Names and values come back in the same order from both calls, so they pair positionally. The
    // value is spelled as the metadata side spells it — the underlying integer, invariant culture —
    // since the two descriptions have to hash identically. Must stay in lockstep with
    // MetadataModelReader.CollectEnum, which reads the values in declaration order; ModelDescriber
    // puts those in EnumOrder's order as this does.
    static ScryEnumInfo DescribeEnum(Type type)
    {
        var ordered = EnumOrder.Of(
            Enum.GetNames(type),
            Enum.GetValuesAsUnderlyingType(type)
                .Cast<object>()
                .Select(_ => Convert.ToString(_, CultureInfo.InvariantCulture)!));
        return new(type.Name, [.. ordered.Select(_ => _.Name)])
        {
            Constants = [.. ordered.Select(_ => _.Value)],
            IsFlags = type.IsDefined(typeof(FlagsAttribute), inherit: false),
            Underlying = ScalarDisplay(Enum.GetUnderlyingType(type))
        };
    }

    // Mirrors MetadataModelReader's PrimitiveKeyword + ScalarKeyword so introspection type displays
    // are identical to generated code.
    static string ScalarDisplay(Type type) =>
        type.FullName switch
        {
            "System.Boolean" => "bool",
            "System.Char" => "char",
            "System.SByte" => "sbyte",
            "System.Byte" => "byte",
            "System.Int16" => "short",
            "System.UInt16" => "ushort",
            "System.Int32" => "int",
            "System.UInt32" => "uint",
            "System.Int64" => "long",
            "System.UInt64" => "ulong",
            "System.Single" => "float",
            "System.Double" => "double",
            "System.String" => "string",
            "System.Decimal" => "decimal",
            "System.DateTime" => "global::System.DateTime",
            "System.DateOnly" => "global::System.DateOnly",
            "System.TimeOnly" => "global::System.TimeOnly",
            "System.DateTimeOffset" => "global::System.DateTimeOffset",
            "System.TimeSpan" => "global::System.TimeSpan",
            "System.Guid" => "global::System.Guid",
            // byte[] has no ScalarKeyword counterpart; the metadata side reaches it via SignatureDecoder's
            // GetSZArrayType -> BytesDecoded, since arrays are not NamedDecoded.
            "System.Byte[]" => "byte[]",
            _ => BclEnumDisplay(type) ?? type.Name
        };

    /// <summary>
    /// How a BCL enum a member may be typed as is spelled in generated code, or null for any other
    /// type. Asked of the type itself, not just its name: a model declaring its own <c>System.DayOfWeek</c>
    /// has an enum of its own to describe, which the generator, reading it as a definition rather than
    /// a reference, re-emits too. Mirrors MetadataModelReader.Classify.
    /// </summary>
    internal static string? BclEnumDisplay(Type type) =>
        BclEnums.Display(type);

    public static Schema Build(ScryOptions options)
    {
        if (options.ContextType is not { } contextType)
        {
            throw new("No model configured. Call options.UseModel<TContext>() in AddScry.");
        }

        EnsureCollationIsAName(options.CaseSensitiveCollation, nameof(options.CaseSensitiveCollation));
        EnsureCollationIsAName(options.CaseInsensitiveCollation, nameof(options.CaseInsensitiveCollation));

        if (options.QueryUrlLimit < 0)
        {
            throw new($"ScryOptions.{nameof(options.QueryUrlLimit)} must be zero or greater. Zero maps no GET route; any other value is the longest encoded query a client is asked to keep in a URL.");
        }

        if (options.LimitWatchFraction is <= 0 or > 1)
        {
            throw new($"ScryOptions.{nameof(options.LimitWatchFraction)} must be greater than zero and at most one: it is the fraction of a limit a query has to reach to be reported, so 0.8 reports one that used eight tenths of it. Null reports nothing.");
        }

        if (options.MaxListRows is { } maxListRows)
        {
            AtLeast(maxListRows, 1, nameof(options.MaxListRows), "It is the most rows one list may hold; null sets no limit.");
        }

        if (options.MaxResponseBytes is { } maxResponseBytes)
        {
            AtLeast(maxResponseBytes, 1, nameof(options.MaxResponseBytes), "It is the most a response may carry; null sets no limit.");
        }

        EnsureSubscriptionOptions(options);
        EnsureCommandOptions(options);
        EnsureDisclosureOptions(options);

        var schema = new Schema();
        var found = new List<(Type Type, string Name, SourceKind Kind)>();

        foreach (var type in options.ModelAssembly.GetTypes())
        {
            EnsureOneOptIn(type);
            EnsureNotGeneric(type);
            if (TryClassify(type, out var kind, out var name))
            {
                EnsureNameIsIdentifier(type, name);
                found.Add((type, name, kind));
                if (kind is SourceKind.Entity or SourceKind.View)
                {
                    schema.entitySourceTypes.Add(type);
                }
            }
            else if (type.HasAttribute<QueryableComplexAttribute>(inherit: false))
            {
                // A complex type is a traversable member type, not a root source: it gets member
                // metadata (below) but no source entry and no resolver.
                schema.complexTypes.Add(type);

                // A policy filters a source, and this type has none — so one attached here would never
                // run, whether the type is reached by traversal or aggregated as a [QueryableCollection]
                // of it. The equivalent mistake on a collection of entities is refused below; that check
                // can never fire for a complex element, because a complex type is never in `discovered`.
                if (type.Declared<IReturnableWith>() is not null ||
                    options.Policies.ContainsKey(type))
                {
                    throw new($"'{type.Name}' is [QueryableComplex] and carries a row policy, which cannot apply: a policy filters a source, and a complex type is a member type with no source of its own. Filter on the type that owns it instead.");
                }

                // Only its members are ever named on the wire, so a previous name on the type itself
                // has nothing to apply to.
                if (PreviousNamesOf(type).Count > 0)
                {
                    throw new($"[PreviousNames] on '{type.Name}' has no effect: a [QueryableComplex] type is not a source and has no wire name. Put it on the renamed member instead.");
                }
            }
            else if (PreviousNamesOf(type).Count > 0)
            {
                // A command and a capability do have a wire name. Theirs are registered once every
                // current name is known, as a source's are.
                if (!type.HasAttribute<CommandAttribute>(inherit: false) &&
                    !type.HasAttribute<CapabilityAttribute>(inherit: false))
                {
                    throw new($"[PreviousNames] on '{type.Name}', which has no wire name: it is not an opted-in source, command or capability. Put it on a [Queryable]/[QueryableView]/[QueryablePoco] type, a [Command] or [Capability] class, an exposed member, or an enum value.");
                }
            }
        }

        // Navigation targets are every opted-in type — the sources plus the complex value types.
        var queryableTypes = found.Select(_ => _.Type).Concat(schema.complexTypes).ToHashSet();

        // Pass 1: build the allow-listed member metadata for every queryable type.
        foreach (var type in queryableTypes)
        {
            schema.types[type] = BuildTypeMeta(type, queryableTypes);
        }

        // Pass 1b: link each type to its nearest allow-listed base, which is what OfType narrows along
        // and what lets the generated models inherit rather than repeat the base's members. A base that
        // was not opted in is skipped over, so leaving it out hides it without hiding its descendants.
        foreach (var meta in schema.types.Values)
        {
            for (var candidate = meta.ClrType.BaseType; candidate is not null; candidate = candidate.BaseType)
            {
                if (queryableTypes.Contains(candidate))
                {
                    meta.Base = candidate;
                    break;
                }
            }
        }

        // A member a derived type hides with `new` is described once, on the base, and the generated
        // derived model inherits it as the base declares it. One redeclared with another type would
        // then be read by a client as the base's type and answered by the server as the derived one's,
        // so it is refused here; the generator refuses the same shape.
        EnsureHidingKeepsTheType(schema);

        // Pass 1c: build the cached policies' adapters, which need the member metadata above to derive
        // the key their answers are remembered by. One adapter per registration however many sources
        // carry it, since what it holds — the answers, and the gate serializing the work to produce
        // them — is exactly what those sources have to share.
        var cached = BuildCachedPolicies(schema, options, found);

        // Resolved here rather than during discovery: a cached policy's adapter is part of the chain,
        // and building one needs the metadata that pass 1 produced.
        var discovered = found
            .Select(_ => (_.Type, _.Name, _.Kind, Policies: ResolvePolicies(_.Type, _.Name, options, cached)))
            .ToList();

        // Pass 2: register each source with its resolver. Complex types are deliberately absent.
        foreach (var (type, name, kind, policies) in discovered)
        {
            if (schema.sources.ContainsKey(name))
            {
                throw new($"Duplicate queryable source name '{name}'.");
            }

            var source = new ScrySource(name, type, kind, policies, BuildResolver(name, type, kind, options))
            {
                AttachmentPolicy = ResolveAttachmentPolicy(schema, type, name, kind, options),
                // Through the registration the rows actually come from, so a derived POCO reading a
                // caller-dependent base's rows counts as caller-dependent itself.
                FactorySupplied = kind == SourceKind.Poco &&
                                  RegisteredPocoType(type, options) is { } supplied &&
                                  options.FactoryPocoSources.Contains(supplied)
            };
            schema.sources[name] = source;
            schema.sourcesByType[type] = source;
            if (policies.Count > 0)
            {
                schema.policiedSources[type] = source;
            }
        }

        // A query model is named after its CLR type, so two opted-in types of one name — sources under
        // distinct wire names, or complex types, in two namespaces — would be one model generated
        // twice, which the generator refuses: no client could be built against this server, and the
        // described types would have no one order. After the source names, so two same-named types
        // with no Name of their own are still reported as the duplicate source they also are.
        EnsureTypeNamesDistinct(queryableTypes);

        // Pass 2b: derive the key every attachment is fetched by. Deferred until the member metadata
        // and base links exist, since a key declared on a base is still the derived row's.
        foreach (var meta in schema.types.Values)
        {
            if (Attachments(meta).Any())
            {
                meta.AttachmentKeys = DeriveAttachmentKeys(meta);
            }
        }

        // An attachment on a complex type has no row to be fetched from — nothing keys it, and it is
        // never a source. Caught here rather than in BuildTypeMeta, which cannot yet tell a complex
        // type from an entity.
        foreach (var complex in schema.complexTypes)
        {
            if (schema.types[complex].Members.Values.FirstOrDefault(_ => _.Kind == MemberKind.Attachment) is { } member)
            {
                throw new(
                    $"'{complex.Name}.{member.Name}' is an [Attachment] on a [QueryableComplex] type, which has no row of its own to fetch it from. Move it to the entity that owns the complex member.");
            }
        }

        // Pass 2c: the commands, which need every source registered — a targeted one names its target's
        // source and is bound to its key — and which add their capability members to the types above
        // before anything describes, stamps, or walks them.
        BuildCommands(schema, options);

        // Pass 2c': the capabilities, which add their members the same way and share the commands' names.
        BuildCapabilities(schema, options);

        // Pass 2c'': the names commands and capabilities still answer to. After both, since the two
        // share one set of names and a previous name must never shadow a current one of either.
        RegisterActionPreviousNames(schema);

        // Pass 2d: the policy behind each masked member, which needs every type's members and keys.
        BuildMasks(schema, options);

        // A model read from the wrong assembly finds nothing to refuse, and would start serving an empty
        // schema: every query an unknown source, every client stale. The usual cause is annotated types
        // shipped apart from the context, which reads as this rather than as a model with no opt-ins.
        if (schema.sources.Count == 0 &&
            schema.commands.Count == 0)
        {
            throw new($"Nothing in assembly '{options.ModelAssembly.GetName().Name}' is opted in: no type carries [Queryable], [QueryableView], [QueryablePoco] or [Command], so a client would have nothing to query or send. The model is read from ScryOptions.ModelAssembly, which defaults to {contextType.Name}'s own assembly. Set it to the assembly that declares the annotated types.");
        }

        // Pass 3: register the previous names sources still answer to. Deferred until every current
        // name is known, so a previous name can never shadow a live source whatever the discovery order.
        foreach (var (type, name, _, _) in discovered)
        {
            schema.RegisterSourcePreviousNames(type, schema.sources[name]);
        }

        // A row policy filters a source, and a subquery over a collection has none of its own, so an
        // aggregate over a policied type counts exactly the rows the policy exists to hide unless the
        // subquery is read through that policy. Which of the two a host wants is its call, and the
        // default is neither: refuse the member at startup rather than guess at query time.
        var policied = discovered
            .Where(_ => _.Policies.Count > 0)
            .ToDictionary(_ => _.Type, _ => _.Policies);
        foreach (var (owner, member) in schema.types.Values
                     .SelectMany(meta => meta.Members.Values.Select(member => (meta.ClrType, member)))
                     .Where(_ => _.member.Kind == MemberKind.Collection))
        {
            var element = CollectionElement(member.Type)!;
            if (!policied.TryGetValue(element, out var elementPolicies))
            {
                continue;
            }

            // Any one refusal refuses the member: the policies all narrow, so a chain is only as
            // readable through a collection as its least permissive link says it is.
            if (elementPolicies.FirstOrDefault(_ => _.Handling.CollectionNavigation == DeniedCollectionMode.Refuse) is {Policy: not null} refusing)
            {
                throw new(
                    $"The [QueryableCollection] '{owner.Name}.{member.Name}' holds '{element.Name}' rows, and row policy '{refusing.Policy.Name}' on '{element.Name}' is set to refuse being read through a collection (CollectionNavigation = DeniedCollectionMode.Refuse). Set CollectionNavigation = DeniedCollectionMode.Hide on that policy to read the collection through it, as a navigation into '{element.Name}' is — or Error, to fail a query that would have skipped a denied row — or take [QueryableCollection] off '{owner.Name}.{member.Name}'.");
            }
        }

        // Enum value names travel on the wire as constants, so a renamed value needs the same
        // migration window as a source or a member. Only enums reachable from an allow-listed scalar
        // member are on the wire at all.
        foreach (var enumType in schema.types.Values
                     .SelectMany(_ => _.Members.Values)
                     // A collection of values reaches an enum through its element, which is sent on the
                     // wire as a constant exactly as a scalar member's is.
                     .Select(member => member.Kind switch
                     {
                         MemberKind.Scalar => member.Type,
                         MemberKind.Collection => CollectionElement(member.Type),
                         _ => null
                     })
                     .Where(_ => _ is not null)
                     .Select(_ => Nullable.GetUnderlyingType(_!) ?? _!)
                     // A BCL enum is not the model's to rename, and its values carry no [PreviousNames].
                     .Where(_ => _.IsEnum && BclEnumDisplay(_) is null)
                     .Distinct())
        {
            var previous = BuildEnumPreviousNames(enumType);
            if (previous.Count > 0)
            {
                schema.enumPreviousNames[enumType] = previous;
            }
        }

        schema.EnumAliases = schema.BuildEnumAliases();
        schema.CarriesBinary = schema.types.Values
            .SelectMany(_ => _.Members.Values)
            .Any(_ => _.BinaryTransfer);
        schema.Sensitive = new(schema);
        schema.Stamp = schema.ComputeStamp();
        return schema;
    }

    /// <summary>
    /// The resolver the sensitivity walk asks, built with the schema: whether a member path off a
    /// source is one the model marked <c>[Sensitive]</c>.
    /// </summary>
    internal SensitiveSchema Sensitive { get; private set; } = null!;

    /// <summary>
    /// Refuses a source name that cannot be written as a C# member name. A source name is not only a
    /// wire name — the generated client exposes it as a property, and so does the model the explorer
    /// synthesizes from introspection — so one that is not an identifier produces code neither can
    /// compile. The generator reports the same name as SCRY003; failing here means the mistake
    /// surfaces at startup whichever side is built first.
    /// </summary>
    /// <remarks>
    /// Only the current name is checked. A [PreviousNames] entry is a wire name and nothing else — the
    /// generator ignores it entirely — so it never has to be expressible in C#.
    /// </remarks>
    static void EnsureNameIsIdentifier(Type type, string name)
    {
        if (CSharpIdentifier.IsValid(name))
        {
            return;
        }

        throw new(
            $"Source name '{name}' on '{type.Name}' cannot be written as a C# property name. A source name is also the property the generated client and the explorer expose it as, so it has to be one C# can express. Set [Queryable(Name = \"...\")] to a plain identifier that is not a reserved keyword.");
    }

    // Read through the override chain, as the other member attributes are: an override is the member
    // the declaration it overrides renamed.
    static IReadOnlyList<string> PreviousNamesOf(MemberInfo member) =>
        member.GetCustomAttribute<PreviousNamesAttribute>()?.Names ?? [];

    // Declared-only for a type, like every other opt-in read here: a derived source has a wire name of
    // its own, so a base's previous names are the base's. Read inheritably, a type would claim every
    // name a base it derives from used to answer to, and two opted-in types would claim each one.
    static IReadOnlyList<string> PreviousNamesOf(Type type) =>
        type.GetCustomAttribute<PreviousNamesAttribute>(inherit: false)?.Names ?? [];

    /// <summary>
    /// Refuses two opted-in types — sources or complex types — sharing a simple name, as
    /// <see cref="DescribedEnums"/> refuses two enums: every query model is emitted into one namespace
    /// under <c>{Type}QueryModel</c>, so two types of one name would be one model twice.
    /// </summary>
    static void EnsureTypeNamesDistinct(HashSet<Type> queryableTypes)
    {
        var clash = queryableTypes
            .GroupBy(_ => _.Name, StringComparer.Ordinal)
            .Where(_ => _.Count() > 1)
            .OrderBy(_ => _.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        if (clash is null)
        {
            return;
        }

        var names = clash
            .Select(_ => _.FullName)
            .OrderBy(_ => _, StringComparer.Ordinal)
            .ToList();
        throw new($"The types '{names[0]}' and '{names[1]}' are both opted in and share the name '{clash.Key}'. A client is generated with a query model per opted-in type, named '{clash.Key}QueryModel' after the type, so two types of one name would be one model twice. Rename one.");
    }

    /// <summary>
    /// Refuses a member an opted-in type declares with <c>new</c> over an opted-in base's member of
    /// another type. The derived model is generated inheriting the base's, so the member is described
    /// once, as the base declares it; the server would read the derived declaration. Compared by the
    /// display the client is generated with, which is what the two sides have to agree on.
    /// </summary>
    static void EnsureHidingKeepsTheType(Schema schema)
    {
        foreach (var meta in schema.types.Values.OrderBy(_ => _.ClrType.Name, StringComparer.Ordinal))
        {
            if (meta.Base is not { } clrBase ||
                !schema.types.TryGetValue(clrBase, out var baseMeta))
            {
                continue;
            }

            foreach (var member in meta.Members.Values.OrderBy(_ => _.Name, StringComparer.Ordinal))
            {
                if (!baseMeta.Members.TryGetValue(member.Name, out var hidden))
                {
                    continue;
                }

                var display = Display(member);
                var hiddenDisplay = Display(hidden);
                if (display == hiddenDisplay)
                {
                    continue;
                }

                throw new($"'{meta.ClrType.Name}.{member.Name}' hides '{clrBase.Name}.{member.Name}' with another type: '{display}' over '{hiddenDisplay}'. Both types are opted in, and a generated {meta.ClrType.Name}QueryModel inherits the member from {clrBase.Name}QueryModel as the base declares it, so a client would read it as '{hiddenDisplay}' where the server answers with '{display}'. Declare the member with one type along the hierarchy, or rename the one on '{meta.ClrType.Name}'.");
            }
        }
    }

    // How a member is spelled in generated code, asked of one member alone: the enums it reaches are
    // collected into a scratch list and dropped.
    static string Display(Member member) =>
        DescribeShape(member, new()).TypeDisplay;

    void RegisterSourcePreviousNames(Type type, ScrySource source)
    {
        foreach (var previous in PreviousNamesOf(type))
        {
            EnsureNotBlank(previous, $"'{type.Name}'");

            if (previous == source.Name)
            {
                throw new($"[PreviousNames] on '{type.Name}' lists '{previous}', which is already its current source name. Remove it.");
            }

            if (sources.TryGetValue(previous, out var live))
            {
                throw new($"[PreviousNames] on '{type.Name}' lists '{previous}', which is the current source name of '{live.ClrType.Name}'.");
            }

            if (sourcePreviousNames.TryGetValue(previous, out var claimed))
            {
                throw new($"[PreviousNames] on '{type.Name}' lists '{previous}', which is already a previous name of source '{claimed.Name}'.");
            }

            sourcePreviousNames[previous] = source;
        }
    }

    static Dictionary<string, string> BuildEnumPreviousNames(Type enumType)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var current = Enum.GetNames(enumType).ToHashSet(StringComparer.Ordinal);

        foreach (var field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            foreach (var previous in PreviousNamesOf(field))
            {
                EnsureNotBlank(previous, $"'{enumType.Name}.{field.Name}'");

                if (current.Contains(previous))
                {
                    throw new($"[PreviousNames] on '{enumType.Name}.{field.Name}' lists '{previous}', which is a current value of that enum.");
                }

                if (map.TryGetValue(previous, out var claimed))
                {
                    throw new($"[PreviousNames] on '{enumType.Name}.{field.Name}' lists '{previous}', which is already a previous name of '{enumType.Name}.{claimed}'.");
                }

                map[previous] = field.Name;
            }
        }

        return map;
    }

    static void EnsureNotBlank(string previous, string what)
    {
        if (string.IsNullOrWhiteSpace(previous))
        {
            throw new($"[PreviousNames] on {what} contains a blank name.");
        }
    }

    /// <summary>
    /// Confirms the annotations match the live EF model, throwing a directed error otherwise. The
    /// generator and the reflection classifier both work from attributes alone (the generator never
    /// sees <c>OnModelCreating</c>), so a type marked <c>[Queryable]</c> that is really a complex type,
    /// or a <c>[QueryableComplex]</c> that is really an entity, would otherwise fail obscurely at query
    /// time. Invoked once at startup from <c>MapScry</c>, where a live model is available.
    /// </summary>
    public void ValidateAgainstModel(IModel model, Type contextType)
    {
        // The CLR types EF actually maps as complex types. A source-annotated type appearing here (or a
        // complex-annotated type that is really a mapped entity) is the mix-up worth catching; a type
        // simply absent from the model is left alone, since [Queryable] is deliberately allowed on types
        // that carry no DbSet.
        var complexClrTypes = model.GetEntityTypes()
            .SelectMany(_ => _.GetComplexProperties())
            .Select(_ => _.ComplexType.ClrType)
            .ToHashSet();

        foreach (var type in entitySourceTypes)
        {
            if (complexClrTypes.Contains(type))
            {
                throw new($"'{type.Name}' is marked [Queryable]/[QueryableView] but is an EF complex type in {contextType.Name}. Use [QueryableComplex].");
            }
        }

        foreach (var type in complexTypes)
        {
            if (model.FindEntityType(type) is not null)
            {
                throw new($"'{type.Name}' is marked [QueryableComplex] but is a mapped entity in {contextType.Name}. Use [Queryable] (or [QueryableView] for a keyless view).");
            }
        }

        ValidateAttachmentKeys(model, contextType);
        ValidateCachedPolicyKeys(model, contextType);
        ValidateCommandKeys(model, contextType);
    }

    /// <summary>
    /// Confirms the key each cached policy files its answers under is the key EF really gives the
    /// entity — the check an attachment's key gets, for the same reason: the derivation reads <c>[Key]</c>
    /// and the naming conventions, never <c>OnModelCreating</c>. Filed under a member that is not the
    /// row's identity, an answer made for one row would stand for every row sharing the value.
    /// </summary>
    void ValidateCachedPolicyKeys(IModel model, Type contextType)
    {
        foreach (var registration in cachedPolicies)
        {
            if (model.FindEntityType(registration.Entity) is not { } entity)
            {
                continue;
            }

            // Derived to exactly one member at build, which is what let the registration be made.
            var derived = DeriveKeys(types[registration.Entity]).Single().Name;
            var actual = entity.FindPrimaryKey()?.Properties.Select(_ => _.Name).ToList() ?? [];
            if (actual is [var only] &&
                only == derived)
            {
                continue;
            }

            var entityName = registration.Entity.Name;
            var describe = actual.Count == 0 ? "no primary key" : $"a primary key of ({string.Join(", ", actual)})";
            throw new($"Cached row policy '{registration.Policy.Name}' files its answers for '{entityName}' under a key derived as '{derived}', but {contextType.Name} gives '{entityName}' {describe}. The derivation reads [Key] and the 'Id'/'{entityName}Id' conventions, as a client's does, and never sees OnModelCreating — so a fluently configured key cannot be found there. Mark the key member with [Key] to state it where both can read it; an entity whose real key has several members cannot carry a cached policy.");
        }
    }

    /// <summary>
    /// Confirms the key each attachment-bearing type was derived to have is the key EF really gives
    /// it. The derivation reads annotations and naming conventions alone, because the generator has to
    /// reach the same answer from metadata and never sees <c>OnModelCreating</c> — so a key configured
    /// fluently would leave the client fetching by one key and the server keyed on another. Comparing
    /// here turns that into a startup failure naming the fix.
    /// </summary>
    /// <remarks>
    /// Compared as a set: the derived order is ordinal by name and EF's is the declared one, and the
    /// wire order is the derived one on both sides, so only membership has to agree. A type absent
    /// from the model is skipped, matching how the checks above treat one.
    /// </remarks>
    void ValidateAttachmentKeys(IModel model, Type contextType)
    {
        foreach (var meta in types.Values)
        {
            if (meta.AttachmentKeys is not { } derived ||
                model.FindEntityType(meta.ClrType) is not { } entity)
            {
                continue;
            }

            var actual = entity.FindPrimaryKey()?.Properties.Select(_ => _.Name).ToList() ?? [];
            var expected = derived.Select(_ => _.Name).ToList();
            if (actual.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            {
                continue;
            }

            var attachment = Attachments(meta).First().Name;
            var describe = actual.Count == 0 ? "no primary key" : $"a primary key of ({string.Join(", ", actual)})";
            throw new(
                $"'{meta.ClrType.Name}.{attachment}' is an [Attachment], fetched by a key derived as ({string.Join(", ", expected)}), but {contextType.Name} gives '{meta.ClrType.Name}' {describe}. The derivation reads [Key] and the 'Id'/'{meta.ClrType.Name}Id' conventions, because a client is generated from the model's metadata and never sees OnModelCreating — so a fluently configured key cannot be found there. Mark the key member(s) with [Key] to state it where both sides can read it.");
        }
    }

    static bool TryClassify(Type type, out SourceKind kind, out string name)
    {
        // The source name defaults to the type name and is overridden by the attribute's Name. This
        // must stay in lockstep with the generator's MetadataModelReader.TryClassify, which derives
        // the same name from metadata alone.
        //
        // Every lookup here is inherit: false. An opt-in attribute is a statement about the type it is
        // written on, so a derived type has to opt in on its own — otherwise adding a subclass to the
        // model would silently expose it and its members, which is the opposite of default-deny. It is
        // also what the generator does, since metadata attributes are declared-only, and the two
        // classifiers have to agree. A row policy is the deliberate exception, and ResolvePolicies
        // walks the base chain for it: a subclass cannot shed the policy its base carries.
        kind = default;
        name = type.Name;

        if (type.GetCustomAttribute<QueryablePocoAttribute>(inherit: false) is { } poco)
        {
            kind = SourceKind.Poco;
            name = Named(poco.Name, name);
            return true;
        }

        if (type.GetCustomAttribute<QueryableViewAttribute>(inherit: false) is { } view)
        {
            kind = SourceKind.View;
            name = Named(view.Name, name);
            return true;
        }

        if (type.GetCustomAttribute<QueryableAttribute>(inherit: false) is { } queryable)
        {
            // EF [Keyless] on a [Queryable] type means it is a view.
            kind = IsKeyless(type) ? SourceKind.View : SourceKind.Entity;
            name = Named(queryable.Name, name);
            return true;
        }

        return false;
    }

    // A type opts in as exactly one thing. TryClassify reads the attributes in an order of its own and
    // the generator in another, so a type carrying two would be one kind here and another there, with
    // every client reporting itself stale as the only symptom. The generator refuses it as SCRY008.
    internal static void EnsureOneOptIn(Type type)
    {
        List<string>? optIns = null;
        if (type.HasAttribute<QueryableAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[Queryable]");
        }

        if (type.HasAttribute<QueryableViewAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[QueryableView]");
        }

        if (type.HasAttribute<QueryablePocoAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[QueryablePoco]");
        }

        if (type.HasAttribute<QueryableComplexAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[QueryableComplex]");
        }

        if (type.HasAttribute<CommandAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[Command]");
        }

        if (type.HasAttribute<CapabilityAttribute>(inherit: false))
        {
            (optIns ??= []).Add("[Capability]");
        }

        if (optIns is {Count: > 1})
        {
            throw new($"'{type.Name}' carries {string.Join(" and ", optIns)}. A type opts in as exactly one of [Queryable], [QueryableView], [QueryablePoco], [QueryableComplex], [Command], or [Capability].");
        }
    }

    // An open generic type has no members a client could name until its parameters are filled in, and no
    // query model it could be generated as; the generator refuses it as SCRY018. The types deriving from
    // it opt in instead, and read its members with the arguments they supply. A generic command is
    // refused by EnsureConcreteCommand, as the generator's SCRY017.
    static void EnsureNotGeneric(Type type)
    {
        if (!type.IsGenericTypeDefinition)
        {
            return;
        }

        string? optIn = null;
        if (type.HasAttribute<QueryableAttribute>(inherit: false))
        {
            optIn = "[Queryable]";
        }
        else if (type.HasAttribute<QueryableViewAttribute>(inherit: false))
        {
            optIn = "[QueryableView]";
        }
        else if (type.HasAttribute<QueryablePocoAttribute>(inherit: false))
        {
            optIn = "[QueryablePoco]";
        }
        else if (type.HasAttribute<QueryableComplexAttribute>(inherit: false))
        {
            optIn = "[QueryableComplex]";
        }

        if (optIn is null)
        {
            return;
        }

        var name = type.Name;
        var tick = name.IndexOf('`');
        if (tick > 0)
        {
            name = name[..tick];
        }

        throw new($"'{name}' carries {optIn} but is generic. A client is generated with a query model per opted-in type, and an open generic type has no members a client could name until its type parameters are filled in. Opt in the types deriving from it instead: a generic base in the model assembly gives each of them its members, with its parameters filled in.");
    }

    // A blank Name is treated as unset, matching the generator.
    static string Named(string? configured, string fallback)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return fallback;
        }

        return configured;
    }

    // Through inheritance, as EF reads it: a type deriving from a keyless one is keyless too. The
    // generator walks the same chain, but only as far as the model assembly goes, so a [Keyless] only a
    // base elsewhere carries would make the type a view here and an entity in every client.
    static bool IsKeyless(Type type)
    {
        if (!type.HasAttribute<KeylessAttribute>())
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Assembly != type.Assembly)
            {
                throw new($"'{type.Name}' is keyless only because '{current.Name}' in assembly '{current.Assembly.GetName().Name}' carries [Keyless]. A client is generated from the model assembly's metadata alone, so it could never see that, and every client would report itself stale. Repeat [Keyless] on '{type.Name}'.");
            }

            if (current.HasAttribute<KeylessAttribute>(inherit: false))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A collation is the one configured value that reaches the database as SQL text rather than as a
    /// parameter, so its shape is checked at startup rather than trusted. Every real collation name is
    /// a bare identifier; anything else is a configuration mistake at best.
    /// </summary>
    /// <remarks>
    /// A request can never carry one — the wire names a <see cref="StringMatch"/> and the string is
    /// looked up here — so this guards the remaining path: a deployment wiring the option up from
    /// somewhere it does not control. Providers do quote the name, but that is provider-overridable
    /// behaviour rather than a guarantee this library can make, so it is not relied on.
    /// </remarks>
    static void EnsureCollationIsAName(string? collation, string option)
    {
        if (collation is null)
        {
            return;
        }

        if (collation.Length == 0 ||
            collation.Length > 128 ||
            !collation.All(_ => char.IsAsciiLetterOrDigit(_) || _ == '_'))
        {
            throw new(
                $"ScryOptions.{option} must be a plain collation name — letters, digits and underscores only. It is emitted into SQL rather than parameterized, so it has to be trusted configuration, never a value taken from a request or from anywhere a caller can influence.");
        }
    }

    // Checked whether or not live queries are on, so a deployment that turns them on later finds out
    // about a bad value at the startup that set it rather than at the one that enabled them.
    static void EnsureSubscriptionOptions(ScryOptions options)
    {
        AtLeast(options.MaxSubscriptions, 0, nameof(options.MaxSubscriptions), "Zero maps no subscribe route.");
        AtLeast(options.MaxSubscriptionsPerCaller, 1, nameof(options.MaxSubscriptionsPerCaller), "It is how many live queries one caller may hold.");
        AtLeast(options.MaxSubscriptionBytes, 1, nameof(options.MaxSubscriptionBytes), "It is the largest answer a live query may hold.");
        AtLeast(options.MaxConcurrentSubscriptionRuns, 1, nameof(options.MaxConcurrentSubscriptionRuns), "It is how many live queries may run at once.");
        NotNegative(options.SubscriptionThrottle, nameof(options.SubscriptionThrottle));
        Positive(options.SubscriptionPollInterval, nameof(options.SubscriptionPollInterval), "Null runs a live query only when a change is reported.");
        Positive(options.SubscriptionHeartbeat, nameof(options.SubscriptionHeartbeat), "It is how often an idle live query is sent a heartbeat.");
        Positive(options.SubscriptionLifetime, nameof(options.SubscriptionLifetime), "Null ends a live query only when its authentication ticket expires.");
        Positive(options.ChangeProbeInterval, nameof(options.ChangeProbeInterval), "It is how often the change probe is asked.");
    }

    // Checked whether or not commands are on, for the reason the subscription options are.
    static void EnsureCommandOptions(ScryOptions options)
    {
        AtLeast(options.MaxPendingCommands, 0, nameof(options.MaxPendingCommands), "Zero maps no command route.");
        AtLeast(options.MaxPendingCommandsPerCaller, 1, nameof(options.MaxPendingCommandsPerCaller), "It is how many commands one caller may have in flight.");
        AtLeast(options.MaxCommandBytes, 1, nameof(options.MaxCommandBytes), "It is the largest command body read.");
        AtLeast(options.MaxCommandFileBytes, 1, nameof(options.MaxCommandFileBytes), "It is the most one command's files may come to together.");
        if (options.CommandSyncWindow < TimeSpan.Zero)
        {
            throw new($"ScryOptions.{nameof(options.CommandSyncWindow)} must not be negative. Zero answers every command as pending.");
        }

        Positive(options.CommandRetention, nameof(options.CommandRetention), "It is how long a finished command's outcome is kept for a client asking again.");
    }

    /// <summary>
    /// Refuses settings no disclosure audit could run with.
    /// </summary>
    static void EnsureDisclosureOptions(ScryOptions options)
    {
        if (options.Disclosure is not { } disclosure)
        {
            return;
        }

        if (disclosure.StreamChunkBytes < 0)
        {
            throw new($"ScryDisclosureOptions.{nameof(disclosure.StreamChunkBytes)} must be zero or greater. It is how much of a stream is held back while the record of it is accepted; zero holds back one row at a time.");
        }

        if (disclosure.RememberedQueries < 0)
        {
            throw new($"ScryDisclosureOptions.{nameof(disclosure.RememberedQueries)} must be zero or greater. It is how many queries asked by URL the server remembers the record of, to record a 304 from; zero remembers none, and every such query is answered in full.");
        }

        if (disclosure.AddressKey is {Length: < 16})
        {
            throw new($"ScryDisclosureOptions.{nameof(disclosure.AddressKey)} must be at least 16 bytes. It is the key every address is an HMAC under, and a short one can be searched for; 32 random bytes is the usual choice.");
        }

        if (string.IsNullOrWhiteSpace(disclosure.Node))
        {
            throw new($"ScryDisclosureOptions.{nameof(disclosure.Node)} must name this node. It is recorded on every event, and is what tells two servers' records apart.");
        }
    }

    static void AtLeast(long value, int least, string option, string what)
    {
        if (value < least)
        {
            throw new($"ScryOptions.{option} must be {least} or greater. {what}");
        }
    }

    static void NotNegative(TimeSpan value, string option)
    {
        if (value < TimeSpan.Zero)
        {
            throw new($"ScryOptions.{option} must not be negative. Zero runs a live query as often as changes are reported.");
        }
    }

    static void Positive(TimeSpan? value, string option, string what)
    {
        if (value is { } span &&
            span <= TimeSpan.Zero)
        {
            throw new($"ScryOptions.{option} must be greater than zero. {what}");
        }
    }

    /// <summary>
    /// The row policies a source carries, ordered base-most first. The type's own declaration is read
    /// first and then every base's in turn, which is the one place inheritance is deliberate: the
    /// opt-in attributes are declared-only (see <see cref="TryClassify"/>) so a subclass has to expose
    /// itself, but a policy it inherits is one it must not be able to shed by opting in.
    /// </summary>
    /// <remarks>
    /// A programmatic <c>AddPolicy</c> replaces the attribute on the same type, which is what it
    /// documents. It does not replace what a base declares — that would let registering a policy
    /// remove one — so both stay in the chain and both narrow.
    /// </remarks>
    static List<PolicyUse> ResolvePolicies(
        Type type,
        string name,
        ScryOptions options,
        Dictionary<Type, PolicyUse> cached)
    {
        List<PolicyUse> policies = [];
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            // Both kinds at each level, and the level's own before anything its base declares is
            // reached: a derived source's chain has to extend its base's rather than interleave with
            // it, which is what lets narrowing apply only the levels the base has not.
            List<PolicyUse> declared = [];

            // inherit: false, because the walk is done here. Reading the attribute inheritably would
            // find a base's policy again at every level below it and apply it once per level.
            if (DeclaredPolicy(candidate, options) is { } use)
            {
                declared.Add(use);
            }

            if (cached.TryGetValue(candidate, out var adapter))
            {
                declared.Add(adapter);
            }

            foreach (var policy in declared)
            {
                // The policy filters the type it was written against, which the executor widens the
                // query to. One written against something outside this hierarchy has no rows to filter.
                var entityType = RowPolicy.EntityType(policy.Policy);
                if (!entityType.IsAssignableFrom(type))
                {
                    throw new(
                        $"Row policy '{policy.Policy.Name}' on '{candidate.Name}' filters '{entityType.Name}', which source '{name}' does not derive from. A policy has to be written against the type it is attached to, or one of its bases.");
                }

                policies.Add(policy);
            }
        }


        // Collected derived-first and applied base-first, so narrowing to a subclass filters exactly as
        // the base it narrows from would have — the invariant the OfType operator relies on.
        policies.Reverse();
        return policies;
    }

    /// <summary>
    /// Builds one adapter per registered cached policy: the ordinary row policy the rest of the server
    /// applies, holding the store its answers live in and the accessors for the key they are remembered
    /// by and the version that says a row needs deciding again.
    /// </summary>
    static Dictionary<Type, PolicyUse> BuildCachedPolicies(
        Schema schema,
        ScryOptions options,
        List<(Type Type, string Name, SourceKind Kind)> found)
    {
        Dictionary<Type, PolicyUse> adapters = [];
        var kinds = found.ToDictionary(_ => _.Type, _ => _.Kind);

        // The store files a policy's answers under the policy type's name, so one type registered
        // against two entities would file both under one record: the entity registered first.
        Dictionary<Type, Type> filing = [];
        foreach (var (entity, (policy, version, handling)) in options.CachedPolicies)
        {
            // A cached policy filters a source, and a type that is not one has no rows for it to
            // decide about — the same reason an ordinary policy on a complex type is refused.
            if (!kinds.TryGetValue(entity, out var kind))
            {
                throw new($"Cached row policy '{policy.Name}' is registered against '{entity.Name}', which is not an opted-in source. Attach it to a [Queryable] type.");
            }

            // Answers are filed per row under its primary key, and the rows owed one are read back from
            // the context's set — which a POCO has no table for, and a keyless view no key for. Either
            // would start, and then fault on the first query to read it.
            if (kind != SourceKind.Entity)
            {
                throw new($"Cached row policy '{policy.Name}' is registered against '{entity.Name}', a {kind.ToString().ToLowerInvariant()} source. Answers are filed per row under its primary key and the rows owed one are read back from the context's set, which a POCO has no table for and a keyless view no key for. Attach it to a [Queryable] entity.");
            }

            if (!filing.TryAdd(policy, entity))
            {
                var first = filing[policy];
                throw new($"Cached row policy '{policy.Name}' is registered against both '{first.Name}' and '{entity.Name}'. Answers are filed in the store under the policy type's name, so the two registrations would share one record, and one entity's allowed keys and watermark would stand for the other's. Derive a subclass per entity — sealed class {entity.Name}{policy.Name} : {policy.Name} — and register each against its own.");
            }

            var meta = schema.types[entity];
            var keys = DeriveKeys(meta);
            if (keys.Count != 1)
            {
                throw new(
                    $"Cached row policy '{policy.Name}' is registered against '{entity.Name}', whose key is {(keys.Count == 0 ? "not derivable" : $"made of {keys.Count} members")}. Answers are remembered per row by a single key value, so the type needs one key member — a [Key], an 'Id', or an '{entity.Name}Id'.");
            }

            var parameter = Expression.Parameter(entity, "e");
            var key = Expression.Lambda(Expression.Property(parameter, keys[0].ClrProperty), parameter);

            var registration = new CachedPolicyRegistration(entity, policy, keys[0].Type, options.CachedPolicyStore, options.MaxCachedPolicyKeys, options.MaxCachedPolicyRows, options.CachedPolicySettle);
            var adapter = typeof(CachedRowPolicyAdapter<,,>).MakeGenericType(entity, keys[0].Type, version.ReturnType);

            registration.Adapter = Activator.CreateInstance(adapter, registration, key, version)!;
            schema.cachedPolicies.Add(registration);
            adapters[entity] = new(adapter, handling)
            {
                Instance = registration.Adapter
            };
        }

        return adapters;
    }

    /// <summary>
    /// The policy one type declares for itself, programmatically or by attribute, with what its denied
    /// rows produce. Nothing where the type declares none — a base's is the caller's walk to make.
    /// </summary>
    static PolicyUse? DeclaredPolicy(Type type, ScryOptions options)
    {
        if (options.Policies.TryGetValue(type, out var registered))
        {
            return new(registered.Policy, registered.Handling);
        }

        if (type.Declared<IReturnableWith>() is not { } attribute)
        {
            return null;
        }

        return new(
            attribute.Policy,
            new()
            {
                RootSingle = attribute.RootSingle,
                RootList = attribute.RootList,
                Navigation = attribute.Navigation,
                CollectionNavigation = attribute.CollectionNavigation
            });
    }

    /// <summary>
    /// Every row policy that covers a type, its own and each base's, with the type declaring it. What
    /// <see cref="ResolvePolicies"/> gives a source, asked of any type and as the host wrote it: a type
    /// that is not a source has no chain to read, and a cached policy's holds an adapter in its place.
    /// </summary>
    internal static IEnumerable<(Type DeclaredOn, Type Policy)> DeclaredPolicies(Type type, ScryOptions options)
    {
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (DeclaredPolicy(candidate, options) is { } use)
            {
                yield return (candidate, use.Policy);
            }

            if (options.CachedPolicies.TryGetValue(candidate, out var cached))
            {
                yield return (candidate, cached.Policy);
            }
        }
    }

    /// <summary>The attachment members a type exposes, its inherited ones included.</summary>
    static IEnumerable<Member> Attachments(TypeMeta meta) =>
        meta.Members.Values.Where(_ => _.Kind == MemberKind.Attachment);

    /// <summary>
    /// The members forming a row's primary key, derived from the annotations and EF's own naming
    /// conventions: <c>[Key]</c> where written, else a member named <c>Id</c>, else one named
    /// <c>{TypeName}Id</c>. Ordinal by name, which is the order attachment keys travel in.
    /// </summary>
    /// <remarks>
    /// Must stay in lockstep with <c>MetadataModelReader.Keys</c>, which repeats this over metadata to
    /// generate the client. Deriving rather than reading the EF key is what keeps the two able to
    /// agree at all — the generator never runs the model, so fluent configuration is invisible to it —
    /// and <see cref="ValidateAgainstModel"/> verifies the answer against the real key at startup.
    /// </remarks>
    internal static List<Member> DeriveKeys(TypeMeta meta)
    {
        // An attachment is not a value and a navigation is not one either, so neither can be a key.
        var candidates = meta.Members.Values
            .Where(_ => _.Kind == MemberKind.Scalar)
            .ToList();

        var declared = candidates
            .Where(_ => _.ClrProperty.HasAttribute<KeyAttribute>())
            .OrderBy(_ => _.Name, StringComparer.Ordinal)
            .ToList();
        if (declared.Count > 0)
        {
            return declared;
        }

        var type = meta.ClrType.Name;
        foreach (var convention in new[]
                 {
                     "Id",
                     $"{type}Id"
                 })
        {
            if (candidates.FirstOrDefault(_ => string.Equals(_.Name, convention, StringComparison.Ordinal)) is { } match)
            {
                return [match];
            }
        }

        return [];
    }

    /// <summary>
    /// The same, for an attachment — which is what a key was first derived for, and so what the failure
    /// where none can be says.
    /// </summary>
    static List<Member> DeriveAttachmentKeys(TypeMeta meta)
    {
        if (DeriveKeys(meta) is {Count: > 0} keys)
        {
            return keys;
        }

        var type = meta.ClrType.Name;
        var attachment = Attachments(meta).First().Name;
        throw new(
            $"'{type}.{attachment}' is an [Attachment], but no primary key could be derived for '{type}'. An attachment is fetched by its row's key, so one has to be nameable by a client: mark the key member(s) with [Key], or name a member 'Id' or '{type}Id'. The member must also be exposed — a key a client cannot read is one it cannot send back.");
    }

    /// <summary>
    /// The attachment check a source carries, or null where it exposes no attachment. Refuses a source
    /// exposing one with no check: the fetch endpoint is reached by key, so leaving it unauthorized
    /// would serve any row whose key can be guessed.
    /// </summary>
    static Type? ResolveAttachmentPolicy(Schema schema, Type type, string name, SourceKind kind, ScryOptions options)
    {
        var meta = schema.types[type];
        if (Attachments(meta).FirstOrDefault() is not { } attachment)
        {
            return null;
        }

        // A view and a POCO have no key: a keyless view is not addressable by row, and a POCO has no
        // table to read one back from. The same reasoning already disables cursor paging for both.
        if (kind != SourceKind.Entity)
        {
            throw new(
                $"'{type.Name}.{attachment.Name}' is an [Attachment], but source '{name}' is a {kind.ToString().ToLowerInvariant()} and has no primary key to fetch the value by. Only a [Queryable] entity can carry an attachment.");
        }

        if (DeclaredAttachmentPolicy(type, options) is not { } use)
        {
            throw new(
                $"'{type.Name}.{attachment.Name}' is an [Attachment], but '{type.Name}' has no attachment policy. An attachment is fetched by row key through an endpoint of its own, so it stays unreadable until something authorizes it: add [AttachmentWith<...>] or ScryOptions.AddAttachmentPolicy, implementing IAttachmentPolicy<{type.Name}>.");
        }

        var entityType = AttachmentPolicy.EntityType(use.Policy);
        if (!entityType.IsAssignableFrom(type))
        {
            throw new(
                $"Attachment policy '{use.Policy.Name}' on '{use.DeclaredOn.Name}' authorizes '{entityType.Name}', which source '{name}' does not derive from. A policy has to be written against the type it is attached to, or one of its bases.");
        }

        return use.Policy;
    }

    /// <summary>
    /// The attachment policy that answers for a type, with the type declaring it, or null where none
    /// does. Walked like a row policy's chain, and for the same reason: a subclass must not be able to
    /// shed the check its base declared by opting itself in. The nearest declaration is the one.
    /// </summary>
    internal static (Type DeclaredOn, Type Policy)? DeclaredAttachmentPolicy(Type type, ScryOptions options)
    {
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            var policy = options.AttachmentPolicies.GetValueOrDefault(candidate) ??
                         candidate.Declared<IAttachmentWith>()?.Policy;
            if (policy is not null)
            {
                return (candidate, policy);
            }
        }

        return null;
    }

    /// <summary>
    /// The element type of a collection member, or null when the type is not a collection. A string is
    /// excluded deliberately — it is <c>IEnumerable&lt;char&gt;</c> and is always a scalar here.
    /// </summary>
    // Answered once per type, for a bounded number of them: the walk below reflects over the type's
    // interfaces, and the builder asks about the same declared collection types on every request that
    // flattens or aggregates one. Bounded because a composition asks about the type of every call it
    // composes, and a deduplicated or set query's is a row type closed over whatever the request
    // projected — one more for every shape a client thinks of.
    static BoundedTypeCache<Type?> collectionElements = new(1024);

    public static Type? CollectionElement(Type type) =>
        collectionElements.GetOrAdd(type, FindCollectionElement);

    static Type? FindCollectionElement(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        if (type.IsGenericType &&
            type.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(IEnumerable<>) ||
             typeof(IEnumerable<>).MakeGenericType(type.GetGenericArguments()[0]).IsAssignableFrom(type)))
        {
            return type.GetGenericArguments()[0];
        }

        return type.GetInterfaces()
            .FirstOrDefault(_ => _.IsGenericType && _.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }

    // A type's public properties, less any a derived class hides with 'new': reflection returns both,
    // and the hidden one, coming later, would otherwise win — where the generator, and C#, take the
    // derived one.
    static IEnumerable<PropertyInfo> Visible(Type type)
    {
        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        foreach (var property in properties)
        {
            if (properties.Any(_ => _.Name == property.Name &&
                                    _.DeclaringType != property.DeclaringType &&
                                    _.DeclaringType!.IsSubclassOf(property.DeclaringType!)))
            {
                continue;
            }

            yield return property;
        }
    }

    internal static TypeMeta BuildTypeMeta(Type type, HashSet<Type> queryableTypes)
    {
        // Declared-only, like every other opt-in read here: a subclass of a sensitive type is not
        // itself sensitive unless it says so, matching what the metadata side can see.
        var meta = new TypeMeta(type)
        {
            Sensitive = type.HasAttribute<SensitiveAttribute>(inherit: false)
        };

        foreach (var property in Visible(type))
        {
            if (property.GetMethod is not {IsPublic: true} ||
                property.GetIndexParameters().Length > 0 ||
                Carries<QueryIgnoreAttribute>(type, property))
            {
                EnsureHiddenCarriesNothing(type, property);
                continue;
            }

            EnsureReadableByTheGenerator(type, property, queryableTypes);
            foreach (var attribute in describingAttributes)
            {
                EnsureStatedInModel(type, property, attribute);
            }

            if (IsScalar(property.PropertyType))
            {
                EnsureEnumInModelAssembly(type, property, property.PropertyType);
                if (property.PropertyType != typeof(byte[]))
                {
                    EnsureNoBinaryTransfer(type, property, $"which is a '{ScalarDisplay(property.PropertyType)}'. Only byte[] members can travel as binary parts.");
                    EnsureNoAttachment(type, property, $"which is a '{ScalarDisplay(property.PropertyType)}'. Only byte[] members can be attachments.");
                }

                if (property.HasAttribute<AttachmentAttribute>())
                {
                    // The two describe opposite fates for the same value: one encodes what the query
                    // read, the other means the query never read it.
                    if (property.HasAttribute<BinaryTransferAttribute>())
                    {
                        throw new($"'{type.Name}.{property.Name}' carries both [Attachment] and [BinaryTransfer]. [BinaryTransfer] changes how a value the query read is encoded; [Attachment] means the query never reads it. Keep one.");
                    }

                    var attachment = new Member(property.Name, property, MemberKind.Attachment);
                    ValidateContentType(type, attachment);
                    meta.Members[property.Name] = attachment;
                    continue;
                }

                meta.Members[property.Name] = new(property.Name, property, MemberKind.Scalar);
                continue;
            }

            EnsureNoBinaryTransfer(type, property, "which is not a scalar member. Only byte[] members can travel as binary parts.");
            EnsureNoAttachment(type, property, "which is not a scalar member. Only byte[] members can be attachments.");

            // A reference navigation or a complex value type: traversable when the target is opted in.
            // Unwrap Nullable<T> so an optional struct complex member (Address?) resolves to Address.
            var target = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (queryableTypes.Contains(target))
            {
                meta.Members[property.Name] = new(property.Name, property, MemberKind.Navigation);
                continue;
            }

            // A collection is exposed only when the member asks for it — default-deny applies to the
            // member, not just to the type — and its element must be something a query can already
            // read: an opted-in type, or a scalar (an EF primitive collection, whose elements are
            // values with no allow-list of their own to consult).
            if (property.HasAttribute<QueryableCollectionAttribute>())
            {
                var element = ExposableCollectionElement(property.PropertyType);
                if (element is null &&
                    CollectionElement(property.PropertyType) is not null)
                {
                    throw new($"'{type.Name}.{property.Name}' is a '{property.PropertyType.Name}', a collection shape the generator does not read, so a client could never see the member and every client would report itself stale. Declare it as {CollectionShapes.Described}.");
                }

                if (element is not null &&
                    (queryableTypes.Contains(element) || IsScalar(element)))
                {
                    EnsureEnumInModelAssembly(type, property, element);
                    meta.Members[property.Name] = new(property.Name, property, MemberKind.Collection);
                    continue;
                }
            }

            // Anything else (an un-opted-in collection, a non-queryable complex type) stays excluded.
            EnsureNoPreviousNames(type, property);
        }

        // Registered once the whole current surface is known, so a previous name cannot shadow a live
        // member that happens to be declared later in the type.
        foreach (var member in meta.Members.Values)
        {
            RegisterMemberPreviousNames(meta, member);
        }

        return meta;
    }

    /// <summary>
    /// Refuses a member the generator could never read. A client is generated from the model
    /// assembly's metadata alone, so a member inherited from a base in another assembly is invisible
    /// to it — while reflection here would expose it, and every client would then report itself
    /// stale. A base in the model assembly is read on both sides, generic or not and whether or not it
    /// opted in, and an opted-in base is the generated model's own base, so neither is refused.
    /// </summary>
    static void EnsureReadableByTheGenerator(Type type, PropertyInfo property, HashSet<Type> queryableTypes)
    {
        var declaring = property.DeclaringType;
        if (declaring is null ||
            declaring == type ||
            declaring.Assembly == type.Assembly ||
            queryableTypes.Contains(declaring))
        {
            return;
        }

        throw new($"'{type.Name}.{property.Name}' is inherited from '{declaring.Name}' in assembly '{declaring.Assembly.GetName().Name}'. A client is generated from the model assembly's metadata alone, so it could never see the member, and every client would report itself stale. Declare the member on a type in the model assembly, or hide it by overriding it with [QueryIgnore].");
    }

    // The attributes that change what a client is told about a member, beyond [QueryIgnore], which is
    // read through Carries where it decides exposure. [BinaryTransfer] only changes how a value travels,
    // [PreviousNames] is an alias the server alone answers to, and [Obsolete] is not inherited. [Masked]
    // stands for both of its forms (Defines).
    static Type[] describingAttributes =
    [
        typeof(SensitiveAttribute),
        typeof(AttachmentAttribute),
        typeof(QueryableCollectionAttribute),
        typeof(KeyAttribute),
        typeof(MaskedAttribute)
    ];

    /// <summary>
    /// Whether <paramref name="property"/> carries <typeparamref name="T"/>, read through every
    /// declaration it overrides — once <see cref="EnsureStatedInModel"/> has confirmed the generator
    /// can see the same answer.
    /// </summary>
    static bool Carries<T>(Type type, PropertyInfo property)
        where T : Attribute
    {
        EnsureStatedInModel(type, property, typeof(T));
        return property.HasAttribute<T>();
    }

    /// <summary>
    /// Refuses an attribute only a declaration in another assembly carries. Reflection reads an
    /// attribute through every declaration a member overrides, in any assembly; the generator merges
    /// the declarations it can read, which are the model assembly's alone. An override of a virtual
    /// declared elsewhere would then be described one way here and another in every client.
    /// </summary>
    /// <remarks>
    /// Refused rather than read from the model's declarations alone, which would also align the two:
    /// every attribute checked here restricts, so ignoring one would expose what its author hid, put a
    /// sensitive value in a URL, or hand an attachment's bytes back inline. A member declared outside
    /// the model assembly is not checked: it is refused or hidden on its own terms.
    /// </remarks>
    static void EnsureStatedInModel(Type type, PropertyInfo property, Type attribute)
    {
        if (property.DeclaringType is not { } declaring ||
            declaring.Assembly != type.Assembly ||
            !Defines(property, attribute, inherit: true))
        {
            return;
        }

        PropertyInfo? foreign = null;
        foreach (var declaration in Declarations(property))
        {
            if (!Defines(declaration, attribute, inherit: false))
            {
                continue;
            }

            if (declaration.DeclaringType?.Assembly == type.Assembly)
            {
                return;
            }

            foreign ??= declaration;
        }

        if (foreign?.DeclaringType is not { } foreignType)
        {
            return;
        }

        var name = attribute.Name[..^nameof(Attribute).Length];
        throw new($"'{type.Name}.{property.Name}' overrides '{foreignType.Name}.{property.Name}' in assembly '{foreignType.Assembly.GetName().Name}', which carries [{name}]. The server reads an attribute through every declaration a member overrides, but a client is generated from the model assembly's metadata alone, so it could never see this one, and every client would report itself stale. Repeat [{name}] on the override in '{declaring.Name}', to state it where both sides can read it.");
    }

    // Whether a property carries an attribute. [Masked] and [Masked<TPolicy>] are two attribute types,
    // which the generator reads as one mark, so either is asked about as [Masked].
    static bool Defines(PropertyInfo property, Type attribute, bool inherit)
    {
        if (attribute == typeof(MaskedAttribute))
        {
            return property.AttributesOf<IMasked>(inherit).Any();
        }

        return Attribute.IsDefined(property, attribute, inherit);
    }

    // The declarations a property overrides, nearest first and itself included: the chain reflection's
    // inherit walk reads attributes along.
    static IEnumerable<PropertyInfo> Declarations(PropertyInfo property)
    {
        for (var current = property; current is not null; current = Overridden(current))
        {
            yield return current;
        }
    }

    // The declaration a property overrides, as reflection finds it: only through an accessor that is
    // virtual and takes over a slot rather than starting one, so a member hiding another with 'new'
    // ends the chain.
    static PropertyInfo? Overridden(PropertyInfo property)
    {
        var accessor = property.GetMethod ?? property.SetMethod;
        if (accessor is null ||
            !accessor.IsVirtual ||
            (accessor.Attributes & MethodAttributes.VtableLayoutMask) == MethodAttributes.NewSlot)
        {
            return null;
        }

        for (var current = property.DeclaringType?.BaseType; current is not null; current = current.BaseType)
        {
            var declared = current
                .GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .FirstOrDefault(_ => _.Name == property.Name &&
                                     _.GetIndexParameters().Length == 0);
            if (declared is not null)
            {
                return declared;
            }
        }

        return null;
    }

    /// <summary>
    /// The same refusal for an enum: the generator re-emits one from the model assembly's metadata,
    /// and cannot read the members of one declared elsewhere. A BCL enum is exempt — every client has
    /// it already, so there is nothing to re-emit (<see cref="BclEnums"/>).
    /// </summary>
    static void EnsureEnumInModelAssembly(Type type, PropertyInfo property, Type valueType)
    {
        var underlying = Nullable.GetUnderlyingType(valueType) ?? valueType;
        if (!underlying.IsEnum ||
            underlying.Assembly == type.Assembly ||
            BclEnumDisplay(underlying) is not null)
        {
            return;
        }

        throw new($"'{type.Name}.{property.Name}' is a '{underlying.Name}', an enum declared in assembly '{underlying.Assembly.GetName().Name}'. A client re-emits an enum from the model assembly's metadata alone, so it could never see this one, and every client would report itself stale. Declare the enum in the model assembly, or exclude the member with [QueryIgnore].");
    }

    /// <summary>
    /// The element type of a collection declared in a shape the generator reads too — a
    /// one-dimensional array or one of <see cref="CollectionShapes.GenericDefinitions"/> — or null.
    /// Decides exposure, where <see cref="CollectionElement"/> reads any collection already exposed.
    /// </summary>
    internal static Type? ExposableCollectionElement(Type type)
    {
        if (type.IsArray)
        {
            if (type.GetArrayRank() == 1)
            {
                return type.GetElementType();
            }

            return null;
        }

        if (type.IsGenericType &&
            CollectionShapes.GenericDefinitions.Contains(type.GetGenericTypeDefinition().FullName!))
        {
            return type.GetGenericArguments()[0];
        }

        return null;
    }

    static void RegisterMemberPreviousNames(TypeMeta meta, Member member)
    {
        var owner = meta.ClrType.Name;
        foreach (var previous in PreviousNamesOf(member.ClrProperty))
        {
            EnsureNotBlank(previous, $"'{owner}.{member.Name}'");

            if (previous == member.Name)
            {
                throw new($"[PreviousNames] on '{owner}.{member.Name}' lists '{previous}', which is already its current name. Remove it.");
            }

            if (meta.Members.ContainsKey(previous))
            {
                throw new($"[PreviousNames] on '{owner}.{member.Name}' lists '{previous}', which is a current member of '{owner}'.");
            }

            if (meta.PreviousNames.TryGetValue(previous, out var claimed))
            {
                throw new($"[PreviousNames] on '{owner}.{member.Name}' lists '{previous}', which is already a previous name of '{owner}.{claimed.Name}'.");
            }

            meta.PreviousNames[previous] = member;
        }
    }

    const string notExposed = "which is not exposed to clients. Remove it, or remove whatever excludes the member.";

    /// <summary>
    /// Refuses, on a member kept from clients, what only an exposed member can use — where the model's
    /// author wrote it. Read from the model assembly's declarations alone: a member a base in another
    /// assembly declares is hidden by overriding it with <c>[QueryIgnore]</c>, the fix
    /// <see cref="EnsureReadableByTheGenerator"/> names, and what that base's own declaration carries is
    /// neither the author's to remove nor anything the generator reads.
    /// </summary>
    static void EnsureHiddenCarriesNothing(Type type, PropertyInfo property)
    {
        EnsureNoPreviousNames(type, property);

        if (WrittenInModel<BinaryTransferAttribute>(type, property))
        {
            throw new($"[BinaryTransfer] on '{type.Name}.{property.Name}', {notExposed}");
        }

        if (WrittenInModel<AttachmentAttribute>(type, property))
        {
            throw new($"[Attachment] on '{type.Name}.{property.Name}', {notExposed}");
        }
    }

    // Only ever asked of a member that is not exposed, so read as EnsureHiddenCarriesNothing reads.
    static void EnsureNoPreviousNames(Type type, PropertyInfo property)
    {
        if (ModelDeclarations(type, property).Any(_ => _.GetCustomAttribute<PreviousNamesAttribute>(inherit: false)?.Names.Count > 0))
        {
            throw new($"[PreviousNames] on '{type.Name}.{property.Name}', {notExposed}");
        }
    }

    // The declarations of a property along its override chain that the model assembly holds: what the
    // model's author wrote, and all the generator reads.
    static IEnumerable<PropertyInfo> ModelDeclarations(Type type, PropertyInfo property) =>
        Declarations(property).Where(_ => _.DeclaringType?.Assembly == type.Assembly);

    static bool WrittenInModel<T>(Type type, PropertyInfo property)
        where T : Attribute =>
        ModelDeclarations(type, property).Any(_ => _.HasAttribute<T>(inherit: false));

    static void EnsureNoBinaryTransfer(Type type, PropertyInfo property, string reason)
    {
        if (property.HasAttribute<BinaryTransferAttribute>())
        {
            throw new($"[BinaryTransfer] on '{type.Name}.{property.Name}', {reason}");
        }
    }

    /// <summary>
    /// Checks that a declared content type is one that can be sent. The value reaches a response
    /// header, so a line break in it would let the model author split the response — not a caller's
    /// input, but a mistake worth refusing at startup rather than serving.
    /// </summary>
    static void ValidateContentType(Type type, Member member)
    {
        if (member.ContentType is not { } contentType)
        {
            return;
        }

        if (IsMediaType(contentType))
        {
            return;
        }

        throw new($"'{type.Name}.{member.Name}' declares ContentType '{contentType}', which is not a media type. Write one as 'type/subtype' — for example 'image/png' — or leave it unset to serve the bytes as '{AttachmentMedia.Default}'.");
    }

    /// <summary>
    /// Whether a value is shaped as a media type — <c>type/subtype</c>, optionally with parameters,
    /// and nothing a header cannot carry. The same rule for what a model declares and for what an
    /// attachment policy replaces it with; only the first is checked at startup.
    /// </summary>
    internal static bool IsMediaType(string contentType)
    {
        var media = contentType.AsSpan();
        var index = media.IndexOf(';');
        if (index != -1)
        {
            media = media[..index];
        }

        media = media.Trim();
        return media.Length > 0 &&
               media.Count('/') == 1 &&
               media[0] != '/' &&
               media[^1] != '/' &&
               !contentType.Any(char.IsControl);
    }

    static void EnsureNoAttachment(Type type, PropertyInfo property, string reason)
    {
        if (property.HasAttribute<AttachmentAttribute>())
        {
            throw new($"[Attachment] on '{type.Name}.{property.Name}', {reason}");
        }
    }

    /// <summary>
    /// Whether a type is one of the closed scalar set — the values a query may compare, order by,
    /// project, and hold in a collection of values.
    /// </summary>
    public static bool IsScalar(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying.IsEnum)
        {
            return true;
        }

        // nint and nuint are primitive to reflection, but a value as wide as the machine's word has
        // no one spelling a client could be generated with, and the generator's keyword map — the
        // other half of this list, MetadataModelReader.PrimitiveKeyword — has no case for them. Exposed
        // here alone, every client would report itself stale.
        if (underlying.IsPrimitive)
        {
            return underlying != typeof(IntPtr) &&
                   underlying != typeof(UIntPtr);
        }

        return underlying == typeof(string) ||
               underlying == typeof(decimal) ||
               underlying == typeof(DateTime) ||
               underlying == typeof(Date) ||
               underlying == typeof(Time) ||
               underlying == typeof(DateTimeOffset) ||
               underlying == typeof(TimeSpan) ||
               underlying == typeof(Guid) ||
               underlying == typeof(byte[]);
    }

    // The set a context holds for an entity type, read through a static so it can be closed over the
    // type once and held as a delegate. Set<T>() itself is a generic virtual method, and the runtime
    // refuses an open-instance delegate over one of those.
    static DbSet<T> SetOf<T>(DbContext db)
        where T : class =>
        db.Set<T>();

    static MethodInfo setOf = typeof(Schema).GetMethod(nameof(SetOf), BindingFlags.NonPublic | BindingFlags.Static)!;

    static MethodInfo ofTypeMethod = typeof(Queryable).GetMethod(nameof(Queryable.OfType))!;

    /// <summary>
    /// The registration a POCO source reads its rows from: its own, or the nearest base's. A POCO
    /// hierarchy is one collection of rows, so a derived type opted in without rows of its own reads
    /// the base's narrowed by type — registering it twice would be registering the same rows twice.
    /// </summary>
    internal static Type? RegisteredPocoType(Type type, ScryOptions options)
    {
        for (var candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (options.PocoSources.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    static Func<DbContext, IServiceProvider, IQueryable> BuildResolver(
        string name,
        Type type,
        SourceKind kind,
        ScryOptions options)
    {
        if (kind == SourceKind.Poco)
        {
            if (RegisteredPocoType(type, options) is not { } registered)
            {
                throw new($"POCO source '{type.Name}' has no data registered. Call options.AddPocoSource<{type.Name}>(...).");
            }

            var factory = options.PocoSources[registered];
            if (registered == type)
            {
                return (_, services) => factory(services);
            }

            // The base's rows, narrowed to this type: what a query of the derived source reads, and
            // exactly what narrowing from the base source with OfType reads too. Closed once and
            // called as a delegate: a source is resolved on every request that reads it, and the
            // reflective invoke per resolution is what the delegate saves.
            var narrow = ofTypeMethod.MakeGenericMethod(type).CreateDelegate<Func<IQueryable, IQueryable>>();
            return (_, services) => narrow(factory(services));
        }

        // Closed over the type once: what is held is the way to ask a context for its set, never a
        // set, which belongs to the one context that made it.
        var typedSet = setOf.MakeGenericMethod(type).CreateDelegate<Func<DbContext, IQueryable>>();
        return (db, _) =>
        {
            // A type the context does not map is refused at startup unless the host said its
            // assembly serves several contexts; then a query naming one is a rejection here — the
            // same answer as a source that does not exist — rather than the fault Set<T>() would
            // raise, which a client could otherwise produce on demand.
            if (db.Model.FindEntityType(type) is null)
            {
                throw new ScryValidationException($"Unknown source '{name}'.");
            }

            return typedSet(db);
        };
    }
}
