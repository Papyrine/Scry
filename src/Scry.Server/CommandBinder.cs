/// <summary>
/// Binds a command's payload into the server's own class, through its allow-listed properties alone:
/// a member the payload names that the class does not expose to clients is refused, a key it omits is
/// refused, an enum travels by name only, and nothing is polymorphic. Then the class's own validation
/// runs over what arrived.
/// </summary>
/// <remarks>
/// A serializer of its own rather than <see cref="ScryJson.Options"/>: those options read the wire
/// vocabulary, and what is read here is the consumer's class, restricted to what the schema says a
/// client may set. Its failures are rewritten to name wire names only — the serializer's own messages
/// name CLR types.
/// </remarks>
sealed class CommandBinder
{
    JsonSerializerOptions options;
    Dictionary<Type, CommandMeta> byType;
    ConcurrentDictionary<Type, List<PropertyInfo>> nonNullElements = new();
    ConcurrentDictionary<Type, ValidationAttribute[]> classAttributes = new();

    public CommandBinder(IEnumerable<CommandMeta> commands)
    {
        byType = commands.ToDictionary(_ => _.ClrType);
        options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectNullableAnnotations = true,
            AllowDuplicateProperties = false,
            MaxDepth = 16,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers = {Restrict}
            }
        };

        // By name, and only by name: a number would be a value the enum may not define. And by the
        // declared spelling alone: the built-in reader matches a name whatever its case, which would
        // make "gym" a second spelling of Gym where the wire has one.
        options.Converters.Add(new ExactEnumConverterFactory());
        options.Converters.Add(new NodaConverterFactory());
        options.Converters.Add(new FileConverter());
    }

    void Restrict(JsonTypeInfo type)
    {
        if (type.Kind == JsonTypeInfoKind.Object)
        {
            type.PolymorphismOptions = null;
        }

        if (!byType.TryGetValue(type.Type, out var meta))
        {
            return;
        }

        var allowed = meta.Payload.Select(_ => _.Name).ToHashSet(StringComparer.Ordinal);
        // The row a targeted command acts on is named by its keys; one that names none is refused rather
        // than bound to the default key, which is a row too. And a file that has to be there is refused
        // where it is not, rather than handed to a handler as a property declared never to be null.
        var required = meta.TargetKeys
            .Select(_ => _.Payload.Name)
            .Concat(meta.Files.Where(_ => !_.IsOptional).Select(_ => _.Property.Name))
            .ToHashSet(StringComparer.Ordinal);
        for (var i = type.Properties.Count - 1; i >= 0; i--)
        {
            var property = type.Properties[i];
            if (property.AttributeProvider is not PropertyInfo clr ||
                !allowed.Contains(clr.Name))
            {
                type.Properties.RemoveAt(i);
                continue;
            }

            if (required.Contains(clr.Name))
            {
                property.IsRequired = true;
            }
        }

        type.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
    }

    /// <summary>
    /// Binds a payload into a new instance of the command's class, or refuses it.
    /// <paramref name="files"/> is what followed the command, or null where nothing can have.
    /// </summary>
    public async ValueTask<object> Bind(CommandMeta meta, JsonElement payload, CommandFiles? files, Cancel cancel)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            throw new ScryValidationException($"The payload of command '{meta.Name}' must be a JSON object.");
        }

        object? command;
        try
        {
            command = payload.Deserialize(meta.ClrType, options);
        }
        catch (Exception exception)
            when (exception is
                      JsonException or
                      NotSupportedException or
                      InvalidOperationException)
        {
            throw new ScryValidationException(Describe(meta, payload, exception));
        }

        if (command is null)
        {
            throw new ScryValidationException($"The payload of command '{meta.Name}' must be a JSON object.");
        }

        RefuseNullFiles(meta, command);
        RefuseNullElements(meta, command);

        // Ahead of the command's rules, which may wait: one sent in a form it cannot be taken in is
        // refused whatever they would say.
        CommandFiles.Expect(meta, command, files);
        await Validate(meta, command, cancel);
        return command;
    }

    // Names what was wrong in wire terms, and never a CLR type: a member the command does not have, a
    // required one missing, or where in the payload it could not be read.
    string Describe(CommandMeta meta, JsonElement payload, Exception exception)
    {
        if (Misnamed(meta, [.. payload.EnumerateObject().Select(_ => _.Name)]) is { } misnamed)
        {
            return misnamed;
        }

        var path = exception is JsonException {Path: {Length: > 0} at} ? at : "$";
        return $"The payload of command '{meta.Name}' is not valid at '{Bounded(path)}'.";
    }

    /// <summary>
    /// What is wrong with a payload by the names of its properties alone: one the command does not
    /// have, or a required one that is missing. Null where neither.
    /// </summary>
    public string? Misnamed(CommandMeta meta, IReadOnlyList<string> names)
    {
        var info = options.GetTypeInfo(meta.ClrType);
        var known = info.Properties.Select(_ => _.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!known.Contains(name))
            {
                return $"The payload of command '{meta.Name}' carries '{Bounded(name)}', which the command does not have.";
            }
        }

        // A file the command cannot be sent without is refused by RefuseNullFiles, which the serializer
        // knows nothing of.
        var missing = info.Properties
            .Where(_ => _.IsRequired)
            .Select(_ => _.Name)
            .Union(meta.Files.Where(_ => !_.IsOptional).Select(_ => _.Name), StringComparer.Ordinal)
            .Except(names, StringComparer.Ordinal)
            .ToList();
        if (missing.Count > 0)
        {
            return $"The payload of command '{meta.Name}' is missing {string.Join(", ", missing.Select(_ => $"'{_}'"))}.";
        }

        return null;
    }

    // A name read off the payload goes back into a message, so it is cut to a length a message can carry.
    static string Bounded(string value)
    {
        if (value.Length <= 128)
        {
            return value;
        }

        return $"{value[..128]}…";
    }

    // A model compiled without nullable annotations says nothing about a null, and its files are
    // required all the same.
    static void RefuseNullFiles(CommandMeta meta, object command)
    {
        foreach (var file in meta.Files)
        {
            if (!file.IsOptional &&
                file.Of(command) is null)
            {
                throw new ScryValidationException($"The payload of command '{meta.Name}' is missing '{file.Name}'.");
            }
        }
    }

    // RespectNullableAnnotations refuses a null where a property is declared to hold a value, but says
    // nothing about the elements of a list, so ["a", null] would reach a handler as a list holding a null
    // it was declared never to hold.
    void RefuseNullElements(CommandMeta meta, object command)
    {
        foreach (var property in nonNullElements.GetOrAdd(meta.ClrType, _ => NonNullElementProperties(meta)))
        {
            if (property.GetValue(command) is IEnumerable items &&
                items.Cast<object?>().Any(_ => _ is null))
            {
                throw new ScryValidationException($"An element of '{JsonNamingPolicy.CamelCase.ConvertName(property.Name)}' in the payload of command '{meta.Name}' cannot be null.");
            }
        }
    }

    static List<PropertyInfo> NonNullElementProperties(CommandMeta meta)
    {
        // A context of its own: one is not safe to share between threads, and this runs once per command.
        var nullability = new NullabilityInfoContext();
        var properties = new List<PropertyInfo>();
        foreach (var property in meta.Payload)
        {
            if (Schema.ExposableCollectionElement(property.PropertyType) is null)
            {
                continue;
            }

            var state = nullability.Create(property);
            var element = state.ElementType ?? state.GenericTypeArguments.FirstOrDefault();
            if (element?.ReadState == NullabilityState.NotNull)
            {
                properties.Add(property);
            }
        }

        return properties;
    }

    // The class's own rules over what the client set, in the order the framework asks them: those on its
    // properties, and, where every property is valid, those about the class as a whole. A rule about
    // several properties is written expecting each of them to be valid by itself.
    // The refusal's message says every error, for a client that shows only that.
    async ValueTask Validate(CommandMeta meta, object command, Cancel cancel)
    {
        var errors = await PropertyErrors(meta, command, cancel);
        if (errors.Count == 0)
        {
            errors = await ClassErrors(meta, command, cancel);
        }

        if (CommandErrors.Checked(meta, errors, "A DataAnnotations rule") is not { } invalid)
        {
            return;
        }

        throw new ScryValidationException(CommandErrors.Refusal(meta, invalid))
        {
            Errors = invalid
        };
    }

    // [Required], [Range], [StringLength]: each broken rule is an error about the property it is on, so a
    // form can show it beside that field. A property behind [CommandIgnore] is the server's to fill after
    // this, so it is not asked.
    static async ValueTask<List<CommandError>> PropertyErrors(CommandMeta meta, object command, Cancel cancel)
    {
        var errors = new List<CommandError>();

        // What is said of each file, held to what its property takes: the first thing a file can be
        // refused for, and decided before any of it is read.
        foreach (var file in meta.Files)
        {
            if (file.Of(command) is { } described &&
                CommandFileRules.Refusal(file.Property.Name, file.MaxBytes, file.ContentTypes, described.Name, described.ContentType, described.Length) is { } refusal)
            {
                errors.Add(
                    new(refusal)
                    {
                        Member = file.Property.Name
                    });
            }
        }

        foreach (var property in meta.Payload)
        {
            var results = new List<ValidationResult>();
            var context = new ValidationContext(command)
            {
                MemberName = property.Name
            };
            await Validator.TryValidatePropertyAsync(property.GetValue(command), context, results, cancel);
            foreach (var result in results)
            {
                errors.Add(
                    new(result.ErrorMessage ?? $"'{property.Name}' is not valid.")
                    {
                        Member = property.Name
                    });
            }
        }

        return errors;
    }

    // The attributes on the class, and, where they pass, what the class says of itself. Not the
    // framework's TryValidateObject, which would ask every property again, those the server fills included.
    async ValueTask<List<CommandError>> ClassErrors(CommandMeta meta, object command, Cancel cancel)
    {
        // Under the name the client knows it by, since an attribute's message may say it.
        // No services: this runs before the target is found and the payload policy asked, where a rule
        // reading the database could tell a caller something it is about to be refused.
        var context = new ValidationContext(command)
        {
            DisplayName = meta.Name
        };
        var results = new List<ValidationResult>();
        var attributes = classAttributes.GetOrAdd(meta.ClrType, _ => [.. _.GetCustomAttributes<ValidationAttribute>(inherit: true)]);
        await Validator.TryValidateValueAsync(command, context, results, attributes, cancel);

        if (results.Count == 0)
        {
            // The asynchronous form first: such a class has the synchronous one too, which may only throw.
            if (command is IAsyncValidatableObject asynchronous)
            {
                await foreach (var result in asynchronous.ValidateAsync(context, cancel))
                {
                    results.Add(result);
                }
            }
            else if (command is IValidatableObject validatable)
            {
                // The framework takes a null for nothing found, whatever the annotation says.
                results.AddRange(validatable.Validate(context) ?? []);
            }
        }

        // ValidationResult.Success is null, and a class may answer with it.
        return results
            .Where(_ => _ != ValidationResult.Success)
            .SelectMany(Errors)
            .ToList();
    }

    // One error beside each member the result names, or about the command as a whole where it names none.
    static IEnumerable<CommandError> Errors(ValidationResult result)
    {
        var names = result.MemberNames.ToList();
        if (names.Count == 0)
        {
            yield return new(result.ErrorMessage ?? "The command is not valid.");
            yield break;
        }

        foreach (var name in names)
        {
            var (member, index) = Element(name);
            yield return new(result.ErrorMessage ?? $"'{name}' is not valid.")
            {
                Member = member,
                Index = index
            };
        }
    }

    // Items[2], which is how a result names one element of a list. Any other spelling is taken as the
    // member's name, and is refused as the server's mistake where the payload has no such member.
    static (string Member, int? Index) Element(string name)
    {
        var open = name.IndexOf('[');
        if (open > 0 &&
            name[^1] == ']' &&
            int.TryParse(name.AsSpan(open + 1, name.Length - open - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return (name[..open], index);
        }

        return (name, null);
    }

    /// <summary>
    /// Reads an enum by a declared name, exactly as spelled — for a flags enum, declared names joined
    /// as the writer joins them — and nothing else: no number, no other casing, no padding. The rule
    /// the wire's own reader holds a request to, applied here because the payload is read by a
    /// serializer of its own.
    /// </summary>
    sealed class ExactEnumConverterFactory :
        JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter) Activator.CreateInstance(typeof(ExactEnumConverter<>).MakeGenericType(typeToConvert))!;
    }

    /// <summary>
    /// Reads what the payload says of a file, which is all of it that is in the payload: its name, its
    /// content type and, where it is known, its length. Its bytes follow the command.
    /// </summary>
    sealed class FileConverter :
        JsonConverter<ScryFile>
    {
        public override ScryFile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var described = JsonSerializer.Deserialize<Description>(ref reader, options)!;
            return new(described.Name, described.ContentType, described.Length);
        }

        public override void Write(Utf8JsonWriter writer, ScryFile value, JsonSerializerOptions options) =>
            throw new NotSupportedException("A command is read from a payload and never written as one.");

        sealed class Description
        {
            public required string Name { get; init; }

            public required string ContentType { get; init; }

            public long? Length { get; init; }
        }
    }

    sealed class ExactEnumConverter<T> :
        JsonConverter<T>
        where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String &&
                TryName(reader.GetString()!, out var value))
            {
                return value;
            }

            // Rewritten by the binder into a message naming the payload path alone, so what is said
            // here is for a log and never for the client.
            throw new JsonException($"A value of enum '{typeToConvert.Name}' is one of its names, spelled as it is declared.");
        }

        // Enum.TryParse alone would also take a number in a string, padding, and any join — each a
        // second spelling of one value.
        static bool TryName(string name, out T value)
        {
            if (Enum.IsDefined(typeof(T), name))
            {
                value = Enum.Parse<T>(name);
                return true;
            }

            value = default;
            if (!typeof(T).IsDefined(typeof(FlagsAttribute), false))
            {
                return false;
            }

            foreach (var part in name.Split(", "))
            {
                if (!Enum.IsDefined(typeof(T), part))
                {
                    return false;
                }
            }

            return Enum.TryParse(name, ignoreCase: false, out value);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
