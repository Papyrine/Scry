/// <summary>
/// Puts what client versions have sent through today's validator, and compares the model each of them
/// was generated from with today's. See <see cref="ScryProcessor.CheckClients"/>.
/// </summary>
sealed class ClientCheck(Schema schema, ScryOptions options, CommandBinder binder)
{
    DescribedModel today = new(schema.Describe(options));

    Findings breaks = new();
    Findings risks = new();
    Findings inUse = new();

    public ScryClientReport Run(ScryClientUsage usage, Date? since)
    {
        List<string> names = [];
        List<string> incomplete = [];
        foreach (var client in usage.Clients)
        {
            List<ScryUsageShape> shapes = [.. client.Shapes.Where(_ => _.Seen.Since(since))];

            // One with nothing in the window is no longer in use. Unless it is incomplete: what was
            // left out of it has no day.
            if (shapes.Count == 0 &&
                !client.Incomplete)
            {
                continue;
            }

            if (!names.Contains(client.Name))
            {
                names.Add(client.Name);
            }

            if (client.Incomplete &&
                !incomplete.Contains(client.Name))
            {
                incomplete.Add(client.Name);
            }

            Check(new(client), shapes, since);
        }

        IReadOnlyList<string> notInUse = [];
        if (incomplete.Count == 0)
        {
            notInUse = [.. Retirable().Where(_ => !inUse.Has(_)).Distinct().Order(StringComparer.Ordinal)];
        }

        return new(names, incomplete, breaks.Sorted(names), risks.Sorted(names), inUse.Sorted(names), notInUse);
    }

    void Check(Client client, List<ScryUsageShape> shapes, Date? since)
    {
        foreach (var shape in shapes)
        {
            switch (shape.Kind)
            {
                case ScryUsageKind.Query:
                    CheckQuery(client, shape, since);
                    break;

                case ScryUsageKind.Command:
                    CheckCommand(client, shape);
                    break;

                case ScryUsageKind.Attachment:
                    CheckAttachment(client, shape);
                    break;
            }
        }

        // A capability is read from a document that lists them all, so no request says which a client
        // asks for. One it was generated with is taken to be.
        foreach (var capability in schema.Capabilities)
        {
            foreach (var previous in capability.PreviousNames)
            {
                if (client.Model.Description.Capabilities?.Any(_ => _.Name == previous) == true)
                {
                    UsesPrevious(client, previous, capability.Name);
                }
            }
        }
    }

    void CheckQuery(Client client, ScryUsageShape shape, Date? since)
    {
        QueryRequest request;
        try
        {
            request = ScryJson.DeserializeRequest(shape.Shape);
        }
        catch (Exception exception)
            when (exception is JsonException or ScryWireException)
        {
            // The wire itself has changed under it, or the file was written by hand.
            breaks.Add(client, $"A query this server cannot read: {exception.Message}", shape.Shape);
            return;
        }

        CheckLimits(client, request.Root, shape);
        CheckRequest(client, request);
        foreach (var condition in shape.Conditions.Where(_ => _.Seen.Since(since)))
        {
            QueryRequest restored;
            try
            {
                restored = UsageForm.Restore(request, condition.Condition);
            }
            catch (Exception exception)
                when (exception is JsonException or ScryWireException or InvalidOperationException or FormatException)
            {
                breaks.Add(client, $"{request.Root}: A condition this server cannot read: {exception.Message}", condition.Condition);
                continue;
            }

            CheckRequest(client, restored);
        }
    }

    // The numbers were taken out of the query, so they are held here to what the validator would have
    // held them to there.
    void CheckLimits(Client client, string root, ScryUsageShape shape)
    {
        if (shape.Rows > options.MaxPageSize)
        {
            breaks.Add(client, $"{root}: Asking for {shape.Rows} rows exceeds the maximum page size of {options.MaxPageSize}.", shape.Shape);
        }

        if (shape.InValues > options.MaxInValues)
        {
            breaks.Add(client, $"{root}: A Contains set of {shape.InValues} values exceeds the maximum of {options.MaxInValues}.", shape.Shape);
        }

        if (shape.Nodes > options.MaxExpressionNodes)
        {
            breaks.Add(client, $"{root}: The request carries {shape.Nodes} expression nodes, more than the maximum of {options.MaxExpressionNodes}.", shape.Shape);
        }
    }

    void CheckRequest(Client client, QueryRequest request)
    {
        if (Validate(client, request, request))
        {
            return;
        }

        foreach (var single in OneMemberEach(request))
        {
            Validate(client, single, request);
        }
    }

    bool Validate(Client client, QueryRequest request, QueryRequest whole)
    {
        var uses = new SurfaceUses();
        var accepted = true;
        try
        {
            new QueryValidator(schema, options, uses).Validate(request);
        }
        catch (ScryValidationException exception)
        {
            breaks.Add(client, $"{request.Root}: {exception.Message}", ScryJson.Serialize(whole));
            accepted = false;
        }

        // What was found before a refusal counts: it is what the client asks for, whatever else it does.
        var returned = ReturnedPaths.Of(request);
        foreach (var (asked, source) in uses.Sources)
        {
            UsesSource(client, asked, source);
        }

        foreach (var use in uses.Members)
        {
            UsesMember(client, use.Type, use.Asked, use.Member, use.Last && returned.Contains(use.Path));
        }

        return accepted;
    }

    // The validator stops at the first thing it refuses, so a query returning two removed members has
    // said so of one. It is asked again for each member it returns by itself, with what came before.
    static IEnumerable<QueryRequest> OneMemberEach(QueryRequest request)
    {
        for (var i = 0; i < request.Pipeline.Count; i++)
        {
            var before = request.Pipeline.Take(i);
            switch (request.Pipeline[i])
            {
                case SelectOp select:
                    foreach (var single in OneMemberEach(select.Projection))
                    {
                        yield return request with {Pipeline = [.. before, select with {Projection = single}]};
                    }

                    break;

                // A group join returns nothing by itself but its aggregates.
                case JoinOp {Kind: not JoinKind.Group} join:
                    foreach (var member in join.Result)
                    {
                        yield return request with {Pipeline = [.. before, join with {Result = [member]}]};
                    }

                    break;
            }
        }
    }

    static IEnumerable<Projection> OneMemberEach(Projection projection)
    {
        foreach (var member in projection.Members)
        {
            switch (member.Value)
            {
                case NestedValue nested:
                    foreach (var single in OneMemberEach(nested.Projection))
                    {
                        yield return new([member with {Value = nested with {Projection = single}}]);
                    }

                    break;

                case CollectionValue {Projection: { } elements} collection:
                    foreach (var single in OneMemberEach(elements))
                    {
                        yield return new([member with {Value = collection with {Projection = single}}]);
                    }

                    break;

                default:
                    yield return new([member]);
                    break;
            }
        }
    }

    void CheckCommand(Client client, ScryUsageShape shape)
    {
        if (!Read(client, shape, UsageForm.ReadCommand, out var sent))
        {
            return;
        }

        if (!schema.TryGetCommand(sent.Command, out var meta))
        {
            breaks.Add(client, $"{sent.Command}: Unknown command '{sent.Command}'.", shape.Shape);
            return;
        }

        if (options.MaxPendingCommands <= 0 ||
            !meta.Available)
        {
            breaks.Add(client, $"{sent.Command}: Command '{meta.Name}' is not available on this server.", shape.Shape);
        }

        if (binder.Misnamed(meta, sent.Properties) is { } misnamed)
        {
            breaks.Add(client, $"{sent.Command}: {misnamed}", shape.Shape);
        }

        UsesAction(client, sent.Command, meta.Name, meta.Obsolete);

        if (client.Model.Command(sent.Command) is not { } was ||
            today.Command(meta.Name) is not { } now)
        {
            return;
        }

        foreach (var name in sent.Properties)
        {
            if (Payload(was, name) is { } before &&
                Payload(now, name) is { } after)
            {
                Compare(client, $"{meta.Name}.{after.Name}", before, after, Use.Sent);
                CompareFile(client, $"{meta.Name}.{after.Name}", before.File, after.File);
            }
        }

        // What a command answers with is read whole, into the class its client was generated with.
        foreach (var before in was.Result?.Properties ?? [])
        {
            if (now.Result?.Properties.FirstOrDefault(_ => _.Name == before.Name) is { } after)
            {
                Compare(client, $"{meta.Name}'s result, {after.Name}", before, after, Use.Returned);
                continue;
            }

            risks.Add(client, $"{meta.Name}'s result, {before.Name}: is no longer returned");
        }
    }

    // A client refuses a file by the limits it was generated with, and no stamp says they have moved. So
    // it goes on sending what today's server refuses, which depends on a file nothing here knows of.
    void CompareFile(Client client, string member, ScryFileInfo? before, ScryFileInfo? after)
    {
        if (before is null ||
            after is null)
        {
            return;
        }

        if (after.MaxBytes < before.MaxBytes)
        {
            risks.Add(client, $"{member}: took up to {before.MaxBytes} bytes, takes up to {after.MaxBytes}");
        }

        var taken = after.ContentTypes ?? [];
        if (taken.Count > 0 &&
            (before.ContentTypes is not { } were ||
             were.Any(_ => !CommandFileRules.Takes(taken, _))))
        {
            risks.Add(client, $"{member}: took {Types(before)}, takes {Types(after)}");
        }
    }

    static string Types(ScryFileInfo file) =>
        file.ContentTypes is { } types ? string.Join(" or ", types) : "any type";

    static ScryMemberInfo? Payload(ScryCommandInfo command, string name) =>
        command.Properties.FirstOrDefault(_ => JsonNamingPolicy.CamelCase.ConvertName(_.Name) == name);

    void CheckAttachment(Client client, ScryUsageShape shape)
    {
        if (!Read(client, shape, UsageForm.ReadAttachment, out var fetched))
        {
            return;
        }

        ScrySource source;
        TypeMeta type;
        Member member;
        try
        {
            (source, type, member) = schema.ResolveAttachment(fetched.Source, fetched.Member, fetched.Keys.Count);
        }
        catch (ScryValidationException exception)
        {
            breaks.Add(client, $"{fetched.Source}: {exception.Message}", shape.Shape);
            return;
        }

        UsesSource(client, fetched.Source, source);
        UsesMember(client, type, fetched.Member, member, returned: false);

        // By position, as a fetch carries them: the names are each side's own.
        var before = client.TypeOf(type.ClrType)?.Keys ?? fetched.Keys;
        var after = type.AttachmentKeys!;
        for (var i = 0; i < after.Count && i < before.Count; i++)
        {
            if (type.TryGetMember(before[i], out var same) &&
                same == after[i])
            {
                UsesMember(client, type, before[i], after[i], returned: false);
                continue;
            }

            risks.Add(client, $"{NameOf(type.ClrType)}.{member.Name}: was fetched by {before[i]}, is fetched by {after[i].Name}");
        }
    }

    bool Read<T>(Client client, ScryUsageShape shape, Func<string, T> read, [MaybeNullWhen(false)] out T value)
    {
        try
        {
            value = read(shape.Shape);
            return true;
        }
        catch (Exception exception)
            when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            breaks.Add(client, $"Something this server cannot read: {exception.Message}", shape.Shape);
            value = default;
            return false;
        }
    }

    void UsesSource(Client client, string asked, ScrySource source)
    {
        client.Know(source.ClrType, client.Model.Source(asked));
        if (asked != source.Name)
        {
            UsesPrevious(client, asked, source.Name);
        }

        if (today.Description.Sources.First(_ => _.Name == source.Name).Obsolete is not null)
        {
            inUse.Add(client, Obsolete(source.Name));
        }
    }

    void UsesMember(Client client, TypeMeta type, string asked, Member member, bool returned)
    {
        // Computed for the command or the capability it answers for, whose name is the one that changed.
        if (member is {Kind: MemberKind.Capability, Command: { } action})
        {
            var prefix = member.Name.Length - action.Length;
            var obsolete = schema.TryGetCommand(action, out var command) ? command.Obsolete :
                schema.TryGetCapability(action, out var capability) ? capability.Obsolete : null;
            UsesAction(client, asked[prefix..], action, obsolete);
            return;
        }

        var owner = NameOf(Owner(type, member.Name));
        if (asked != member.Name)
        {
            UsesPrevious(client, $"{owner}.{asked}", member.Name);
        }

        var before = client.Model.Member(client.TypeOf(type.ClrType), asked);
        var after = today.Member(today.Type(Client.ModelName(type.ClrType)), member.Name)!;
        if (after.Obsolete is not null)
        {
            inUse.Add(client, Obsolete($"{owner}.{member.Name}"));
        }

        if (before is null)
        {
            return;
        }

        // Where the client's own model goes from here, since a class can have been renamed without the
        // client seeing anything of it but this.
        client.Know(member.Target, client.Model.Target(before));
        Compare(client, $"{owner}.{member.Name}", before, after, returned ? Use.Returned : Use.Read);
    }

    void UsesAction(Client client, string asked, string name, string? obsolete)
    {
        if (asked != name)
        {
            UsesPrevious(client, asked, name);
        }

        if (obsolete is not null)
        {
            inUse.Add(client, Obsolete(name));
        }
    }

    void UsesPrevious(Client client, string previous, string name) =>
        inUse.Add(client, Previous(previous, name));

    static string Previous(string previous, string name) =>
        $"{previous}, a previous name of {name}";

    static string Obsolete(string name) =>
        $"{name}, marked obsolete";

    // How a client uses a member, in the words a report says it in.
    enum Use
    {
        Read,
        Returned,
        Sent
    }

    static string Said(Use use) =>
        use switch
        {
            Use.Returned => "returned",
            Use.Sent => "sent",
            _ => "read"
        };

    void Compare(Client client, string member, ScryMemberInfo before, ScryMemberInfo after, Use use)
    {
        if (CanBeNullSince(before, after))
        {
            risks.Add(client, $"{member}: is masked, so can be null");
        }

        // Rows of another type are compared member by member, as each is read.
        if (client.Model.Target(before) is not null &&
            today.Target(after) is not null &&
            before.IsCollection == after.IsCollection)
        {
            return;
        }

        if (before.TypeDisplay != after.TypeDisplay)
        {
            risks.Add(client, $"{member}: was {DescribedModel.Shown(before.TypeDisplay)}, is {DescribedModel.Shown(after.TypeDisplay)}");
        }

        if (client.Model.Enum(before) is { } was &&
            today.Enum(after) is { } now &&
            was.Name == now.Name)
        {
            CompareEnum(client, member, was, now, use);
        }
    }

    // Whether a mask the client was told nothing of can hand it a null its own model does not say. A value
    // is described as its nullable once it is masked, so its type says it; a string, a byte[] and a row
    // reached through a navigation are described alike either way. A hidden collection is an empty one.
    static bool CanBeNullSince(ScryMemberInfo before, ScryMemberInfo after) =>
        after.IsMasked &&
        !before.IsMasked &&
        !after.IsCollection &&
        (after.IsNavigation ||
         (before.TypeDisplay == after.TypeDisplay &&
          !before.TypeDisplay.EndsWith('?')));

    void CompareEnum(Client client, string member, ScryEnumInfo before, ScryEnumInfo after, Use use)
    {
        var renamed = schema.EnumAliases
            .Where(_ => _.EnumName == after.Name)
            .SelectMany(alias => alias.PreviousNames.Select(_ => (Previous: _, alias.ValueName)))
            .ToDictionary(_ => _.Previous, _ => _.ValueName, StringComparer.Ordinal);

        HashSet<string> known = [];
        for (var i = 0; i < before.Values.Count; i++)
        {
            var value = before.Values[i];
            var current = value;
            if (renamed.TryGetValue(value, out var name))
            {
                // No value is kept, so whether it is this one that is asked for is not known. It is one
                // the client can ask for, and reads the member it would ask it of.
                UsesPrevious(client, $"{after.Name}.{value}", name);
                current = name;
            }

            known.Add(current);
            if (!after.Values.Contains(current))
            {
                risks.Add(client, $"{after.Name}: lost {value}, and {member} is {Said(use)}");
                continue;
            }

            if (Constant(before, value) is { } was &&
                Constant(after, current) is { } now &&
                was != now)
            {
                risks.Add(client, $"{after.Name}: {value} was {was}, is {now}, and {member} is {Said(use)}");
            }
        }

        // Only what comes back can be a value the client has no name for.
        if (use != Use.Returned)
        {
            return;
        }

        foreach (var value in after.Values.Where(_ => !known.Contains(_)))
        {
            risks.Add(client, $"{after.Name}: gained {value}, and {member} is returned");
        }
    }

    static string? Constant(ScryEnumInfo info, string value)
    {
        for (var i = 0; i < info.Values.Count; i++)
        {
            if (info.Values[i] == value)
            {
                return info.Constants?[i];
            }
        }

        return null;
    }

    // Everything kept for older clients alone, in the words its use is reported in.
    IEnumerable<string> Retirable()
    {
        foreach (var (previous, source) in schema.SourcePreviousNames)
        {
            yield return Previous(previous, source.Name);
        }

        foreach (var type in schema.Types)
        {
            foreach (var (previous, member) in type.PreviousNames)
            {
                // A capability's are those of its command, below.
                if (member.Kind != MemberKind.Capability)
                {
                    yield return Previous($"{NameOf(Owner(type, member.Name))}.{previous}", member.Name);
                }
            }

            foreach (var member in today.Type(Client.ModelName(type.ClrType))!.Members)
            {
                if (member.Obsolete is not null)
                {
                    yield return Obsolete($"{NameOf(type.ClrType)}.{member.Name}");
                }
            }
        }

        foreach (var alias in schema.EnumAliases)
        {
            foreach (var previous in alias.PreviousNames)
            {
                yield return Previous($"{alias.EnumName}.{previous}", alias.ValueName);
            }
        }

        foreach (var source in today.Description.Sources.Where(_ => _.Obsolete is not null))
        {
            yield return Obsolete(source.Name);
        }

        var actions = schema.Commands
            .Select(_ => (_.Name, _.PreviousNames, _.Obsolete))
            .Concat(schema.Capabilities.Select(_ => (_.Name, _.PreviousNames, _.Obsolete)));
        foreach (var (name, previousNames, obsolete) in actions)
        {
            foreach (var previous in previousNames)
            {
                yield return Previous(previous, name);
            }

            if (obsolete is not null)
            {
                yield return Obsolete(name);
            }
        }
    }

    // The type a member is declared by, as the model describes it: what a base exposes is the base's,
    // whichever derived type it was read off.
    Type Owner(TypeMeta type, string member)
    {
        while (type.Base is { } parent &&
               schema.TryGetType(parent, out var meta) &&
               meta.Members.ContainsKey(member))
        {
            type = meta;
        }

        return type.ClrType;
    }

    string NameOf(Type type)
    {
        if (schema.TryGetSourceForType(type, out var source))
        {
            return source.Name;
        }

        return type.Name;
    }

    /// <summary>A client version being checked: its own model, and which of its types is which of today's.</summary>
    sealed class Client(ScryUsageClient client)
    {
        Dictionary<Type, ScryTypeInfo> types = [];

        public string Name => client.Name;

        public DescribedModel Model { get; } = new(client.Description);

        public void Know(Type type, ScryTypeInfo? described)
        {
            if (described is not null)
            {
                types.TryAdd(type, described);
            }
        }

        // By how the client reached it, and failing that by its name.
        public ScryTypeInfo? TypeOf(Type type) =>
            types.GetValueOrDefault(type) ??
            Model.Type(ModelName(type));

        public static string ModelName(Type type) =>
            $"{type.Name}QueryModel";
    }

    /// <summary>What was found of one sort: each thing said once for each client, however many requests it was found in.</summary>
    sealed class Findings
    {
        Dictionary<(string Client, string Message), string?> found = [];

        public void Add(Client client, string message, [Json] string? sent = null) =>
            found.TryAdd((client.Name, message), sent);

        public bool Has(string message) =>
            found.Keys.Any(_ => _.Message == message);

        public IReadOnlyList<ScryClientFinding> Sorted(List<string> clients) =>
        [
            .. found
                .OrderBy(_ => clients.IndexOf(_.Key.Client))
                .ThenBy(_ => _.Key.Message, StringComparer.Ordinal)
                .Select(_ => new ScryClientFinding(_.Key.Client, _.Key.Message)
                {
                    Sent = _.Value
                })
        ];
    }
}
