using Microsoft.EntityFrameworkCore;

// RenameShift is deprecated in the test model, to exercise a deprecated command; its handler still
// has to name it.
#pragma warning disable CS0618

/// <summary>
/// A processor with commands on, over a database of its own, with the test model's commands
/// handled in the request by handlers a <see cref="CommandScript"/> steers: hold one open, make one throw,
/// make one skip saving or write in bulk. The context handlers write through carries the change
/// interceptor, so a live query on the same processor hears what a command saved.
/// </summary>
sealed class CommandHost :
    IAsyncDisposable
{
    CommandHost(SqlDatabase<TestContext> database, ScryProcessor processor, ServiceProvider services, CommandScript script)
    {
        Database = database;
        Processor = processor;
        Services = services;
        Script = script;
    }

    public SqlDatabase<TestContext> Database { get; }

    public ScryProcessor Processor { get; }

    public ServiceProvider Services { get; }

    public CommandScript Script { get; }

    public List<ScryAuditEntry> Audited => Services.GetRequiredService<RecordingAuditor>().Entries;

    public static async Task<CommandHost> Start(
        string name,
        Action<ScryOptions>? configure = null,
        Action<IServiceCollection>? register = null)
    {
        var database = await TestContext.CreateIsolated(name);
        await using (var seeding = database.NewDbContext())
        {
            seeding.Shifts.Add(
                new()
                {
                    Name = "Early",
                    Day = new(2026, 3, 4)
                });
            seeding.Contracts.AddRange(
                new()
                {
                    Id = 1,
                    Name = "Lease"
                },
                new()
                {
                    Id = UnsealedContractsPolicy.SealedId,
                    Name = "Sealed"
                });
            await seeding.SaveChangesAsync();
        }

        var processor = ScryProcessor.Create<TestContext>(options =>
        {
            options.AddPocoSource<Holiday>(_ => Holiday.Seed());
            options.MaxPendingCommands = 100;
            options.AllowIgnoringQueryFilters();
            options.CommandSyncWindow = TimeSpan.FromSeconds(5);
            options.MaxSubscriptions = 10;
            options.SubscriptionThrottle = TimeSpan.Zero;
            options.SubscriptionPollInterval = null;
            configure?.Invoke(options);
        });

        var contextOptions = new DbContextOptionsBuilder<TestContext>()
            .UseSqlServer(database.ConnectionString)
            .AddInterceptors(new ScryChangeInterceptor(processor.Changes))
            .Options;

        // What EnsureReady does on a host: without a model a reported type cannot be traced to the
        // entity its rows are read through, and is reported as anything having changed.
        await using (var modelled = database.NewDbContext())
        {
            processor.Changes.Attach(modelled.Model);
        }
        var script = new CommandScript();
        var collection = new ServiceCollection()
            .AddSingleton(script)
            .AddSingleton<RecordingAuditor>()
            .AddSingleton(new Archivist {Allowed = true})
            .AddSingleton<IScryAuditor>(_ => _.GetRequiredService<RecordingAuditor>())
            .AddScoped(_ =>
            {
                script.Steps.Enqueue("context");
                return new TestContext(contextOptions);
            })
            .AddScoped<ICommandHandler<Seal>, SealHandler>()
            .AddScoped<ICommandHandler<ScanContract>, ScanContractHandler>()
            .AddScoped<ICommandHandler<RenameShift>, RenameShiftHandler>()
            .AddScoped<ICommandHandler<CloseShift>, CloseShiftHandler>()
            .AddScoped<ICommandHandler<RestoreNotice>, RestoreNoticeHandler>()
            .AddScoped<ICommandHandler<ThawRota>, ThawRotaHandler>()
            .AddScoped<ICommandHandler<SubmitReport>, SubmitReportHandler>()
            .AddScoped<ICommandHandler<CreateShift, ShiftCreated>, CreateShiftHandler>();
        register?.Invoke(collection);
        return new(database, processor, collection.BuildServiceProvider(), script);
    }

    /// <summary>
    /// The same host, with every command that can be carried by a <see cref="Worker"/> instead of handled
    /// here: the only way a command is pending, since a handler here runs in the request that sent it.
    /// </summary>
    public static Task<CommandHost> StartCarried(
        string name,
        Action<ScryOptions>? configure = null,
        Action<IServiceCollection>? register = null) =>
        Start(
            name,
            _ =>
            {
                _.AddDispatcher<Worker>();
                configure?.Invoke(_);
            },
            _ =>
            {
                _.AddSingleton<Worker>();
                register?.Invoke(_);
            });

    /// <summary>What carries the commands of a host started with <see cref="StartCarried"/>.</summary>
    public Worker Worker => Services.GetRequiredService<Worker>();

    /// <summary>Reports every command the worker is holding as completed, as its bus would.</summary>
    public void Finish()
    {
        while (Worker.Carried.TryDequeue(out var envelope))
        {
            Processor.CompleteCommand(envelope.Id);
        }
    }

    /// <summary>Sends a command as <paramref name="caller"/>, reading every receipt it is answered with.</summary>
    public async Task<List<CommandReceipt>> Send(
        string command,
        object payload,
        string? caller = null,
        Guid? id = null,
        IServiceProvider? services = null,
        Cancel cancel = default)
    {
        await using var scope = Services.CreateAsyncScope();
        var provider = services ?? scope.ServiceProvider;
        await using var reading = Database.NewDbContext();
        List<CommandReceipt> receipts = [];
        await foreach (var receipt in Processor.SendCommand(Request(command, payload, id), reading, provider, new HeaderDictionary(), caller, cancel))
        {
            receipts.Add(receipt);
        }

        return receipts;
    }

    /// <summary>
    /// The same, leaving the context to the processor, as the transports do: resolved from
    /// <paramref name="services"/> once a transaction commands are handled in has begun.
    /// </summary>
    public async Task<List<CommandReceipt>> SendThroughServices(
        string command,
        object payload,
        IServiceProvider services,
        Guid? id = null,
        Cancel cancel = default)
    {
        List<CommandReceipt> receipts = [];
        await foreach (var receipt in Processor.SendCommand(Request(command, payload, id), services, new HeaderDictionary(), caller: null, cancel))
        {
            receipts.Add(receipt);
        }

        return receipts;
    }

    public int ShiftCount()
    {
        using var context = Database.NewDbContext();
        return context.Shifts.Count();
    }

    public static CommandRequest Request(string command, object payload, Guid? id = null) =>
        CommandRequest.Create(command, id ?? Guid.NewGuid(), JsonSerializer.SerializeToElement(payload, ScryJson.Options));

    public string ShiftName()
    {
        using var context = Database.NewDbContext();
        return context.Shifts.Single().Name;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await Database.DisposeAsync();
    }
}

/// <summary>
/// Stands in for a bus and the worker at the other end of it: claims every command but the one carrying
/// files, and holds each one it is handed until the test reports how it ended.
/// </summary>
sealed class Worker :
    ICommandDispatcher
{
    public ConcurrentQueue<CommandEnvelope> Carried { get; } = new();

    public bool CanDispatch(Type commandType) =>
        commandType != typeof(ScanContract);

    public Task Dispatch(CommandEnvelope envelope, Cancel cancel)
    {
        Carried.Enqueue(envelope);
        return Task.CompletedTask;
    }
}

/// <summary>What the test handlers do, set by a test before it sends.</summary>
sealed class CommandScript
{
    /// <summary>Held open until a test completes it, which holds the request that sent the command.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public Exception? Throw { get; set; }

    public bool SkipSaving { get; set; }

    /// <summary>Renames with ExecuteUpdate, which no interceptor sees.</summary>
    public bool Bulk { get; set; }

    /// <summary>Thrown by the create handler once it has saved, so a test can see whether the save stays.</summary>
    public Exception? ThrowAfterSaving { get; set; }

    /// <summary>Thrown by <see cref="RecordingTransaction.Commit"/>.</summary>
    public Exception? FailCommit { get; set; }

    /// <summary>Run as <see cref="RecordingTransaction.Commit"/> begins, before it looks at its token.</summary>
    public Action? AtCommit { get; set; }

    public ConcurrentQueue<(string Command, string? Caller, IReadOnlyList<object> Keys)> Seen { get; } = new();

    /// <summary>
    /// What happened, in order: the context resolved, a handler run, and what a
    /// <see cref="RecordingTransaction"/> or a dispatcher was asked to do.
    /// </summary>
    public ConcurrentQueue<string> Steps { get; } = new();

    /// <summary>Run inside every handler, with its context: what a test has a handler say.</summary>
    public Action<ScryCommandContext>? During { get; set; }

    /// <summary>What the scan handler does with the command's files, in place of keeping the scan.</summary>
    public Func<ScanContract, ScryCommandContext, Cancel, Task>? Reading { get; set; }

    public async Task Run(string command, ScryCommandContext context, Cancel cancel)
    {
        Seen.Enqueue((command, context.Caller, context.TargetKeys));
        Steps.Enqueue("handle");
        During?.Invoke(context);
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancel);
        }

        if (Throw is { } exception)
        {
            throw exception;
        }

        if (SkipSaving)
        {
            context.SaveChanges = false;
        }
    }
}

sealed class SealHandler(CommandScript script) :
    ICommandHandler<Seal>
{
    public Task Handle(Seal command, ScryCommandContext context, Cancel cancel) =>
        script.Run("SealContract", context, cancel);
}

// Keeps the scan as the contract's document, unless the test says what to do with the files.
sealed class ScanContractHandler(CommandScript script, TestContext data) :
    ICommandHandler<ScanContract>
{
    public async Task Handle(ScanContract command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("ScanContract", context, cancel);
        if (script.Reading is { } reading)
        {
            await reading(command, context, cancel);
            return;
        }

        await using var scan = await command.Scan.OpenAsync(cancel);
        using var document = new MemoryStream();
        await scan.CopyToAsync(document, cancel);
        data.Contracts.Single(_ => _.Id == command.ContractId).Document = document.ToArray();
    }
}

sealed class RenameShiftHandler(CommandScript script, TestContext data) :
    ICommandHandler<RenameShift>
{
    public async Task Handle(RenameShift command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("RenameShift", context, cancel);
        if (script.Bulk)
        {
            await data.Shifts
                .Where(_ => _.Id == command.Id)
                .ExecuteUpdateAsync(_ => _.SetProperty(shift => shift.Name, command.Name), cancel);
            return;
        }

        data.Shifts.Single(_ => _.Id == command.Id).Name = command.Name;
    }
}

sealed class CloseShiftHandler(CommandScript script) :
    ICommandHandler<CloseShift>
{
    public Task Handle(CloseShift command, ScryCommandContext context, Cancel cancel) =>
        script.Run("CloseShift", context, cancel);
}

// Brings the notice back, finding it past the filter that hides it, as the command's row was found.
sealed class RestoreNoticeHandler(CommandScript script, TestContext data) :
    ICommandHandler<RestoreNotice>
{
    public async Task Handle(RestoreNotice command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("RestoreNotice", context, cancel);
        // begin-snippet: restoreNoticeHandler
        // Named in full: Scry's IgnoreQueryFilters, for a query a client writes, has the same name.
        EntityFrameworkQueryableExtensions
            .IgnoreQueryFilters(data.Notices)
            .Single(_ => _.Id == command.Id)
            .Deleted = false;
        // end-snippet
    }
}

sealed class SubmitReportHandler(CommandScript script, TestContext data) :
    ICommandHandler<SubmitReport>
{
    public async Task Handle(SubmitReport command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("SubmitReport", context, cancel);
        data.Reports.Single(_ => _.Id == command.Id).Submitted = true;
    }
}

// Thaws the rota, where the call's services hold one to thaw.
sealed class ThawRotaHandler(CommandScript script, IServiceProvider services) :
    ICommandHandler<ThawRota>
{
    public async Task Handle(ThawRota command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("ThawRota", context, cancel);
        if (services.GetService<RotaFreeze>() is { } freeze)
        {
            freeze.Reason = null;
        }
    }
}

sealed class CreateShiftHandler(CommandScript script, TestContext data) :
    ICommandHandler<CreateShift, ShiftCreated>
{
    public async Task<ShiftCreated> Handle(CreateShift command, ScryCommandContext context, Cancel cancel)
    {
        await script.Run("CreateShift", context, cancel);
        var shift = new Shift
        {
            Name = command.Name,
            Day = command.Day
        };
        data.Shifts.Add(shift);
        await data.SaveChangesAsync(cancel);
        if (script.ThrowAfterSaving is { } late)
        {
            throw late;
        }

        return new()
        {
            Id = shift.Id
        };
    }
}

sealed class RecordingAuditor :
    IScryAuditor
{
    public List<ScryAuditEntry> Entries { get; } = [];

    public void Record(ScryAuditEntry entry)
    {
        lock (Entries)
        {
            Entries.Add(entry);
        }
    }
}
