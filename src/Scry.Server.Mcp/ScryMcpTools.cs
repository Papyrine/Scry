// The tools an agent is served. Each is a thin transport over ScryProcessor, as ScryHub's methods are:
// everything a query or command is subject to — validation, the allow-list, policies, limits, audit — is
// the processor's, so it applies here unchanged. Requests are read by ScryJson and nothing else, so the
// wire's strictness holds for an agent exactly as for a generated client.
static class ScryMcpTools
{
    public static IEnumerable<McpServerTool> For(ScryMcpAccess access, bool mailbox)
    {
        if (access == ScryMcpAccess.Off)
        {
            yield break;
        }

        yield return Create(nameof(DescribeSchema), "describe_schema", ScryMcpGrammar.DescribeSchema, readOnly: true);
        yield return Create(nameof(Query), "query", ScryMcpGrammar.Query, readOnly: true);
        // A capability sends nothing, so an agent that may only read is told which it has, as
        // describe_schema lists them; the commands are left out of the answer with the rest of writing.
        yield return Create(nameof(Capabilities), "capabilities", ScryMcpGrammar.Capabilities(access), readOnly: true);
        if (access != ScryMcpAccess.ReadWrite)
        {
            yield break;
        }

        yield return Create(nameof(SendCommand), "send_command", ScryMcpGrammar.SendCommand, readOnly: false);
        yield return Create(nameof(CommandReceipt), "command_receipt", ScryMcpGrammar.CommandReceipt, readOnly: true);

        // Only where the host keeps a mailbox, as its routes are mapped only there.
        if (!mailbox)
        {
            yield break;
        }

        yield return Create(nameof(CommandMailbox), "command_mailbox", ScryMcpGrammar.CommandMailbox, readOnly: true);

        // Changes what the server will tell this caller again, and nothing else: not a write to the
        // host's data, but not a read either.
        yield return Create(nameof(AcknowledgeCommands), "acknowledge_commands", ScryMcpGrammar.AcknowledgeCommands, readOnly: false);
    }

    static McpServerTool Create(string method, string name, string description, bool readOnly) =>
        McpServerTool.Create(
            typeof(ScryMcpTools).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!,
            target: null,
            new()
            {
                Name = name,
                Description = description,
                ReadOnly = readOnly,
                Destructive = !readOnly,
                Idempotent = readOnly,
                OpenWorld = false
            });

    static CallToolResult DescribeSchema(IServiceProvider services)
    {
        var request = Request.From(services);
        var introspection = request.Processor.Describe(request.Services, request.Recorded, comments: false);
        // An agent that may not write is not told what writing would look like.
        var commands = request.Options.Mcp == ScryMcpAccess.ReadWrite
            ? WithoutFiles(introspection.Commands)
            : [];
        return Answer(
            ScryJson.Serialize(
                introspection with
                {
                    Commands = commands
                }));
    }

    // A tool call is JSON, with nowhere for a file to follow it: a command that has to have one is left
    // out, and one that may go without is described as having none.
    static IReadOnlyList<ScryCommandInfo> WithoutFiles(IReadOnlyList<ScryCommandInfo> commands) =>
    [
        .. commands
            .Where(_ => _.Properties.All(property => property.File is null or {IsOptional: true}))
            .Select(_ => _ with
            {
                Properties = [.. _.Properties.Where(property => property.File is null)]
            })
    ];

    static async Task<CallToolResult> Query(
        IServiceProvider services,
        [Description("The source the query starts from, as describe_schema names it.")]
        string root,
        [Description("The operators to apply, in order: an array of objects each with a $type.")]
        JsonElement pipeline,
        Cancel cancel)
    {
        var request = Request.From(services);
        var started = Stopwatch.GetTimestamp();
        QueryRequest parsed;
        try
        {
            parsed = ScryJson.DeserializeRequest(QueryJson(root, pipeline));
        }
        catch (ScryWireException exception)
        {
            // Never reaches the processor, so it is metered here, as the HTTP endpoint meters it.
            QueryRecorder.Malformed(Stopwatch.GetElapsedTime(started));
            return Refuse(exception.Message, ScryErrorCode.WireFormat);
        }

        try
        {
            using var output = new PooledBufferWriter();
            var limited = ResponseBudget.For(request.Options)?.Charging(output) ?? output;
            await request.Processor.TryExecuteBufferedAsync(
                parsed,
                request.Data,
                request.Services,
                request.Headers,
                new HeaderDictionary(),
                limited,
                cancel: cancel,
                caller: request.Recorded);

            return Answer(Encoding.UTF8.GetString(output.WrittenMemory.Span));
        }
        catch (Exception exception)
            when (!cancel.IsCancellationRequested)
        {
            return QueryFailure(exception);
        }
    }

    static async Task<CallToolResult> SendCommand(
        IServiceProvider services,
        [Description("The command's name, as describe_schema lists it under commands.")]
        string command,
        [Description("The command's properties, camel-cased, as an object.")]
        JsonElement payload,
        Cancel cancel)
    {
        var request = Request.From(services);
        var json = ScryJson.Serialize(CommandRequest.Create(command, Guid.NewGuid(), payload));
        if (Encoding.UTF8.GetByteCount(json) > request.Options.MaxCommandBytes)
        {
            return Refuse($"A command may be at most {request.Options.MaxCommandBytes} bytes.", ScryErrorCode.PayloadTooLarge);
        }

        CommandRequest parsed;
        try
        {
            parsed = ScryJson.DeserializeCommandRequest(json);
        }
        catch (ScryWireException exception)
        {
            return Refuse(exception.Message, ScryErrorCode.WireFormat);
        }

        return await FirstReceipt(
            request.Processor.SendCommand(parsed, request.Services, request.Headers, request.Caller, cancel),
            cancel);
    }

    static async Task<CallToolResult> CommandReceipt(
        IServiceProvider services,
        [Description("The id the command's first receipt carried.")]
        string id,
        Cancel cancel)
    {
        if (!Guid.TryParse(id, out var parsed))
        {
            return Refuse("A command is asked for by the id its first receipt carried.", ScryErrorCode.WireFormat);
        }

        var request = Request.From(services);
        return await FirstReceipt(request.Processor.Receipt(parsed, request.Services, request.Caller, cancel), cancel);
    }

    // The mailbox as it stands, read once: a tool call is one request, with no stream to hold open.
    static async Task<CallToolResult> CommandMailbox(IServiceProvider services, Cancel cancel)
    {
        var request = Request.From(services);
        try
        {
            return Answer(ScryJson.Serialize(await request.Processor.ReadMailbox(request.Services, request.Caller, cancel)));
        }
        catch (Exception exception)
            when (!cancel.IsCancellationRequested)
        {
            return CommandFailure(exception);
        }
    }

    static async Task<CallToolResult> AcknowledgeCommands(
        IServiceProvider services,
        [Description("The ids of the commands whose outcomes were read, as command_mailbox listed them.")]
        string[] ids,
        Cancel cancel)
    {
        List<Guid> parsed = [];
        foreach (var id in ids)
        {
            if (!Guid.TryParse(id, out var one))
            {
                return Refuse("A command is acknowledged by the id command_mailbox listed it under.", ScryErrorCode.WireFormat);
            }

            parsed.Add(one);
        }

        var request = Request.From(services);
        try
        {
            var marked = await request.Processor.AcknowledgeCommands(CommandAcknowledgement.Create(parsed), request.Services, request.Caller, cancel);
            return Answer($$"""{"acknowledged":{{marked.ToString(CultureInfo.InvariantCulture)}}}""");
        }
        catch (Exception exception)
            when (!cancel.IsCancellationRequested)
        {
            return CommandFailure(exception);
        }
    }

    static CallToolResult Capabilities(IServiceProvider services)
    {
        var request = Request.From(services);
        var withCommands = request.Options.Mcp == ScryMcpAccess.ReadWrite;
        return Answer(ScryJson.Serialize(request.Processor.Capabilities(request.Data, request.Services, request.Headers, request.Caller, withCommands)));
    }

    // The receipt as it stands: final where the command was handled here or finished within the sync
    // window, otherwise the pending one. A pending command is one a dispatcher has handed on, so leaving
    // the rest unread stops the waiting and nothing else, and it is asked for again by its id.
    static async Task<CallToolResult> FirstReceipt(IAsyncEnumerable<CommandReceipt> receipts, Cancel cancel)
    {
        try
        {
            await using var enumerator = receipts.GetAsyncEnumerator(cancel);
            if (!await enumerator.MoveNextAsync())
            {
                return Refuse("Command dispatch failed.", ScryErrorCode.ExecutionFailed);
            }

            return Answer(ScryJson.Serialize(enumerator.Current));
        }
        catch (Exception exception)
            when (!cancel.IsCancellationRequested)
        {
            return CommandFailure(exception);
        }
    }

    // The request as the wire spells it. The agent supplies only what it chose; the version is this
    // server's, since an agent writes against the vocabulary it was just told, not a generated model.
    static string QueryJson(string root, JsonElement pipeline)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", WireFormat.Version);
            writer.WriteString("root", root);
            writer.WritePropertyName("pipeline");
            pipeline.WriteTo(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length);
    }

    // The same answers the endpoints give, coded the same way: what the agent did is repeated to it, so it
    // can correct itself, and anything else is the fixed text and nothing more.
    static CallToolResult QueryFailure(Exception exception) =>
        exception switch
        {
            ScryWireException wire => Refuse(wire.Message, ScryErrorCode.WireFormat),
            ScryValidationException validation => Refuse(validation.Message, ErrorCodes.Classify(validation)),
            ScryPermissionException permission => Refuse(permission.Message, ScryErrorCode.Forbidden),
            _ => Refuse("Query execution failed.", ScryErrorCode.ExecutionFailed)
        };

    static CallToolResult CommandFailure(Exception exception) =>
        exception switch
        {
            ScryWireException wire => Refuse(wire.Message, ScryErrorCode.WireFormat),
            ScryValidationException validation => Refuse(validation.Message, ErrorCodes.Classify(validation), validation.Errors),
            ScryPermissionException permission => Refuse(permission.Message, ScryErrorCode.Forbidden),
            ScryCommandNotFoundException notFound => Refuse(notFound.Message, ScryErrorCode.NotFound),
            ScryCommandRefusedException refused => Refuse(refused.Message, ScryErrorCode.Refused),
            ScryReadOnlyException readOnly => Refuse(readOnly.Message, ScryErrorCode.ReadOnly),
            ScryCommandLimitException limit => Refuse(limit.Message, ScryErrorCode.CommandLimit),
            _ => Refuse("Command dispatch failed.", ScryErrorCode.ExecutionFailed)
        };

    static CallToolResult Answer(string json) =>
        new()
        {
            Content = [new TextContentBlock { Text = json }]
        };

    static CallToolResult Refuse(string message, ScryErrorCode code, IReadOnlyList<CommandError>? errors = null) =>
        new()
        {
            IsError = true,
            Content =
            [
                new TextContentBlock
                {
                    Text = ScryJson.Serialize(
                        new ScryError(message)
                        {
                            Code = code,
                            Errors = errors
                        })
                }
            ]
        };

    // What one tool call runs against: the HTTP request it arrived on, as MapScry's endpoints run against
    // theirs. Its scope is the one row policies read the caller from, its headers are the ones they are
    // given, and its user is who a command is sent as.
    sealed class Request(HttpContext http)
    {
        public static Request From(IServiceProvider services)
        {
            var http = services.GetRequiredService<IHttpContextAccessor>().HttpContext ??
                       throw new InvalidOperationException("Scry's MCP tools are served over HTTP, by MapScryMcp.");
            return new(http);
        }

        public IServiceProvider Services => http.RequestServices;

        public ScryProcessor Processor => Services.GetRequiredService<ScryProcessor>();

        public ScryOptions Options => Services.GetRequiredService<ScryOptions>();

        public DbContext Data => (DbContext)Services.GetRequiredService(Options.ContextType);

        public IHeaderDictionary Headers => http.Request.Headers;

        public string? Caller => Options.Caller(http);

        // Who an answer is recorded under, where the disclosure audit is on; null where it is off.
        public string? Recorded => Options.DisclosureCaller(http);
    }
}
