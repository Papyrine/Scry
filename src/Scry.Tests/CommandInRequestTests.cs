// RenameShift is deprecated in the test model, to exercise a deprecated command; these tests still
// send it, as the other command tests do.
#pragma warning disable CS0618

/// <summary>
/// Commands handled in the request that sent them: on its services and its context, answered with
/// their outcome however long they take, and run inside the host's transaction where it has one —
/// begun before the context is first resolved, committed before the command is answered, and rolled
/// back where anything failed.
/// </summary>
public class CommandInRequestTests
{
    [Test]
    public async Task AHandlerRunsOnTheRequestsServicesAndContext()
    {
        await using var host = await CommandHost.Start("InRequestScope");
        ScryCommandContext? seen = null;
        host.Script.During = _ => seen = _;
        await using var scope = host.Services.CreateAsyncScope();

        var receipts = await host.SendThroughServices("RenameShift", Rename, scope.ServiceProvider);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(seen!.Services).IsSameReferenceAs(scope.ServiceProvider);
            await Assert.That(seen.Db).IsSameReferenceAs(scope.ServiceProvider.GetRequiredService<TestContext>());
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    // The sync window is for the commands a dispatcher carries: one handled in its request is
    // answered when it has finished, however long that takes.
    [Test]
    public async Task ASlowCommandIsAnsweredWithItsOutcomeNotPending()
    {
        await using var host = await CommandHost.Start("InRequestSlow", _ => _.CommandSyncWindow = TimeSpan.FromMilliseconds(10));
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var sending = host.Send("RenameShift", Rename);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        await Task.Delay(100);
        await Assert.That(sending.IsCompleted).IsFalse();

        host.Script.Gate.SetResult();
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    [Test]
    public async Task TheTransactionBeginsBeforeTheContextAndCommitsAfterTheHandler()
    {
        await using var host = await CommandHost.Start("InRequestOrder", _ => _.UseCommandTransaction<RecordingTransaction>());
        await using var scope = host.Services.CreateAsyncScope();

        var receipts = await host.SendThroughServices("RenameShift", Rename, scope.ServiceProvider);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "handle", "commit", "dispose"], CollectionOrdering.Matching);
        }
    }

    // Over HTTP too: the endpoint leaves the context to the processor, so nothing resolves it before
    // the transaction has begun — which a session the context is built on depends on.
    [Test]
    public async Task OverHttpTheTransactionBeginsBeforeTheContext()
    {
        await using var host = await CommandHost.Start("InRequestHttp");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services
            .AddSingleton(host.Script)
            .AddSingleton(new Archivist {Allowed = true})
            .AddSingleton<ClaimsAllButRename>()
            .AddScoped(_ =>
            {
                host.Script.Steps.Enqueue("context");
                return host.Database.NewDbContext();
            })
            .AddScoped<ICommandHandler<ScanContract>, ScanContractHandler>()
            .AddScoped<ICommandHandler<RenameShift>, RenameShiftHandler>();
        builder.Services.AddScry<TestContext>(_ =>
        {
            _.AddPocoSource<Holiday>(_ => Holiday.Seed());
            _.AllowUnmappedSources = true;
            // The test model's Announcement carries a policy Post does not, to pin that a policy
            // inherits downwards only.
            _.AllowUnpolicedBaseSources = true;
            _.AllowIgnoringQueryFilters();
            _.MaxPendingCommands = 10;
            _.AddDispatcher<ClaimsAllButRename>();
            _.UseCommandTransaction<RecordingTransaction>();
        });
        await using var app = builder.Build();
        app.MapScry("/api/query");
        await app.StartAsync();
        // Starting reads the model from a context of its own, in a scope of its own: not the request's.
        host.Script.Steps.Clear();
        using var http = app.GetTestClient();

        using var response = await http.PostAsync(
            "/api/query/command",
            new StringContent(ScryJson.Serialize(CommandHost.Request("RenameShift", Rename)), Encoding.UTF8, "application/json"));
        var receipt = JsonSerializer.Deserialize<CommandReceipt>(await response.Content.ReadAsStringAsync(), ScryJson.Options);

        using (Assert.Multiple())
        {
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("application/json");
            await Assert.That(receipt!.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "handle", "commit", "dispose"], CollectionOrdering.Matching);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    [Test]
    public async Task ARefusedCommandIsRolledBackWithoutACommit()
    {
        await using var host = await CommandHost.Start("InRequestRefused", _ => _.UseCommandTransaction<RecordingTransaction>());
        await using var scope = host.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<ScryCommandNotFoundException>(() => host.SendThroughServices(
            "RenameShift",
            new
            {
                id = 99,
                name = "Night"
            },
            scope.ServiceProvider));

        await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "dispose"], CollectionOrdering.Matching);
    }

    // A command is reported completed only once what it did is kept: a commit that fails is the
    // command failing, with the message a client may read and the real one kept for the audit trail.
    [Test]
    public async Task ACommitThatFailsFailsTheCommand()
    {
        await using var host = await CommandHost.Start("InRequestCommitFails", _ => _.UseCommandTransaction<RecordingTransaction>());
        host.Script.FailCommit = new InvalidOperationException("Chosen as the deadlock victim.");
        await using var scope = host.Services.CreateAsyncScope();

        var receipt = (await host.SendThroughServices("RenameShift", Rename, scope.ServiceProvider)).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("Command execution failed.");
            await Assert.That(host.Audited.Single().Error).Contains("deadlock victim");
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "handle", "commit", "dispose"], CollectionOrdering.Matching);
        }
    }

    // The caller leaving is the request ending, and the handler with it: rolled back, and failed
    // for anyone asking after it by its id.
    [Test]
    public async Task TheCallerLeavingStopsTheHandler()
    {
        await using var host = await CommandHost.Start("InRequestLeft", _ => _.UseCommandTransaction<RecordingTransaction>());
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scope = host.Services.CreateAsyncScope();
        using var leaving = new CancelSource();
        var id = Guid.NewGuid();

        var sending = host.SendThroughServices("RenameShift", Rename, scope.ServiceProvider, id, leaving.Token);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        await leaving.CancelAsync();
        // Not leaving's token: it is already cancelled, so the wait would throw whatever sending did.
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));

        var receipt = (await Receipts(host.Processor.Receipt(id, host.Services, cancel: Cancel.None))).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("The caller left before the command finished.");
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "handle", "dispose"], CollectionOrdering.Matching);
            await Assert.That(host.ShiftName()).IsEqualTo("Early");
        }
    }

    // Once the handler has finished, the caller leaving stops nothing: a commit cancelled as it lands
    // may have landed, and the command would be reported failed over changes that were kept.
    [Test]
    public async Task TheCallerLeavingDuringTheCommitDoesNotStopIt()
    {
        await using var host = await CommandHost.Start("InRequestLeftAtCommit", _ => _.UseCommandTransaction<RecordingTransaction>());
        await using var scope = host.Services.CreateAsyncScope();
        using var leaving = new CancelSource();
        host.Script.AtCommit = leaving.Cancel;
        var id = Guid.NewGuid();

        var sending = host.SendThroughServices("RenameShift", Rename, scope.ServiceProvider, id, leaving.Token);
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));

        var receipt = (await Receipts(host.Processor.Receipt(id, host.Services, cancel: Cancel.None))).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "handle", "commit", "dispose"], CollectionOrdering.Matching);
            await Assert.That(host.ShiftName()).IsNotEqualTo("Early");
        }
    }

    // A command being handled is a command in flight: it counts against the limits for as long as its
    // request runs.
    [Test]
    public async Task ACommandBeingHandledCountsAgainstTheLimit()
    {
        await using var host = await CommandHost.Start("InRequestLimit", _ => _.MaxPendingCommands = 1);
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var sending = host.Send("RenameShift", Rename);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        var refused = await Assert.ThrowsExactlyAsync<ScryCommandLimitException>(() => host.Send("RenameShift", Rename));

        host.Script.Gate.SetResult();
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(refused!.PerCaller).IsFalse();
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.Processor.PendingCommands).IsEqualTo(0);
        }
    }

    // The application stopping ends no command: a request in flight is drained as any other is, so a
    // deployment does not fail whatever was being handled when it began.
    [Test]
    public async Task TheApplicationStoppingDoesNotStopAHandler()
    {
        var lifetime = new Lifetime();
        await using var host = await CommandHost.Start("InRequestStopping", register: _ => _.AddSingleton<IHostApplicationLifetime>(lifetime));
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var sending = host.Send("RenameShift", Rename);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        lifetime.StopApplication();
        await Task.Delay(100);
        await Assert.That(sending.IsCompleted).IsFalse();

        host.Script.Gate.SetResult();
        var receipts = await sending.WaitAsync(patience);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Single().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftName()).IsEqualTo("Night");
        }
    }

    // A host that has waited as long as it will ends the request, and the command says which of the
    // two ended it.
    [Test]
    public async Task ARequestEndedAsTheApplicationStopsSaysSo()
    {
        var lifetime = new Lifetime();
        await using var host = await CommandHost.Start("InRequestStopped", register: _ => _.AddSingleton<IHostApplicationLifetime>(lifetime));
        host.Script.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ending = new CancelSource();
        var id = Guid.NewGuid();

        var sending = host.Send("RenameShift", Rename, id: id, cancel: ending.Token);
        await WaitFor(() => !host.Script.Seen.IsEmpty);
        lifetime.StopApplication();
        await ending.CancelAsync();
        // Not ending's token: it is already cancelled, so the wait would throw whatever sending did.
        await Assert.ThrowsAsync<OperationCanceledException>(() => sending.WaitAsync(patience, Cancel.None));

        var receipt = (await Receipts(host.Processor.Receipt(id, host.Services, cancel: Cancel.None))).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("The server stopped before the command finished.");
            await Assert.That(host.ShiftName()).IsEqualTo("Early");
        }
    }

    sealed class Lifetime :
        IHostApplicationLifetime
    {
        CancelSource stopping = new();

        public Cancel ApplicationStarted => Cancel.None;

        public Cancel ApplicationStopping => stopping.Token;

        public Cancel ApplicationStopped => Cancel.None;

        public void StopApplication() =>
            stopping.Cancel();
    }

    [Test]
    public async Task ACompletedCommandIsCommitted()
    {
        await using var host = await CommandHost.Start(
            "InRequestCommits",
            _ =>
            {
                // begin-snippet: useCommandTransaction
                _.UseCommandTransaction<ContextTransaction>();
                // end-snippet
            });

        var receipt = (await host.Send("CreateShift", Late)).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(host.ShiftCount()).IsEqualTo(2);
        }
    }

    // The handler saved and then failed: inside the transaction, its save goes with it.
    [Test]
    public async Task AHandlerThatFailsAfterSavingKeepsNothing()
    {
        await using var host = await CommandHost.Start("InRequestRollsBack", _ => _.UseCommandTransaction<ContextTransaction>());
        host.Script.ThrowAfterSaving = new ScryCommandException("The rota changed while this was being made.");

        var receipt = (await host.Send("CreateShift", Late)).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipt.Error).IsEqualTo("The rota changed while this was being made.");
            await Assert.That(host.ShiftCount()).IsEqualTo(1);
        }
    }

    // Without one, a save is its own transaction, and what the handler saved before it failed stays.
    [Test]
    public async Task WithoutATransactionWhatWasSavedStays()
    {
        await using var host = await CommandHost.Start("InRequestNoTransaction");
        host.Script.ThrowAfterSaving = new ScryCommandException("The rota changed while this was being made.");

        var receipt = (await host.Send("CreateShift", Late)).Single();

        using (Assert.Multiple())
        {
            await Assert.That(receipt.Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(host.ShiftCount()).IsEqualTo(2);
        }
    }

    // A command a dispatcher carries is still the dispatcher's: committed once it has been handed on,
    // and answered as it would be anywhere else — pending until its outcome is reported.
    [Test]
    public async Task ACommandADispatcherCarriesIsCommittedOnceHandedOn()
    {
        await using var host = await CommandHost.Start(
            "InRequestDispatched",
            _ =>
            {
                _.CommandSyncWindow = TimeSpan.Zero;
                _.AddDispatcher<HandsOn>();
                _.UseCommandTransaction<RecordingTransaction>();
            },
            _ => _.AddSingleton<HandsOn>());
        await using var scope = host.Services.CreateAsyncScope();
        var id = Guid.NewGuid();

        await using var receipts = host.Processor
            .SendCommand(CommandHost.Request("RenameShift", Rename, id), scope.ServiceProvider, new HeaderDictionary())
            .GetAsyncEnumerator();

        await Assert.That(await receipts.MoveNextAsync()).IsTrue();
        using (Assert.Multiple())
        {
            await Assert.That(receipts.Current.Status).IsEqualTo(CommandStatus.Pending);
            await Assert.That(host.Script.Steps).IsEquivalentTo(["begin", "context", "dispatch", "commit", "dispose"], CollectionOrdering.Matching);
        }

        host.Processor.CompleteCommand(id);

        await Assert.That(await receipts.MoveNextAsync().AsTask().WaitAsync(patience)).IsTrue();
        await Assert.That(receipts.Current.Status).IsEqualTo(CommandStatus.Completed);
    }

    static object Rename { get; } = new
    {
        id = 1,
        name = "Night"
    };

    static object Late { get; } = new
    {
        name = "Late",
        day = "2026-03-05",
        perks = new[]
        {
            "Gym"
        }
    };

    static TimeSpan patience = TimeSpan.FromSeconds(20);

    static async Task<List<CommandReceipt>> Receipts(IAsyncEnumerable<CommandReceipt> receipts)
    {
        List<CommandReceipt> read = [];
        await foreach (var receipt in receipts)
        {
            read.Add(receipt);
        }

        return read;
    }

    static async Task WaitFor(Func<bool> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            await Assert.That(Stopwatch.GetElapsedTime(started)).IsLessThan(patience);
            await Task.Delay(10);
        }
    }

    sealed class HandsOn(CommandScript script) :
        ICommandDispatcher
    {
        public bool CanDispatch(Type commandType) =>
            commandType != typeof(ScanContract);

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel)
        {
            script.Steps.Enqueue("dispatch");
            return Task.CompletedTask;
        }
    }

    // Every command of the test model but the one the test sends, and the one carrying files, which no
    // dispatcher may claim: a host with commands on must route each somewhere to start.
    sealed class ClaimsAllButRename :
        ICommandDispatcher
    {
        public bool CanDispatch(Type commandType) =>
            commandType != typeof(RenameShift) &&
            commandType != typeof(ScanContract);

        public Task Dispatch(CommandEnvelope envelope, Cancel cancel) =>
            Task.CompletedTask;
    }
}

/// <summary>Records what it is asked to do in the script's steps, and fails its commit where the script says to.</summary>
sealed class RecordingTransaction(CommandScript script) :
    ICommandTransaction
{
    public Task Begin(Cancel cancel)
    {
        script.Steps.Enqueue("begin");
        return Task.CompletedTask;
    }

    public Task Commit(Cancel cancel)
    {
        script.Steps.Enqueue("commit");
        script.AtCommit?.Invoke();
        cancel.ThrowIfCancellationRequested();
        if (script.FailCommit is { } failure)
        {
            throw failure;
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        script.Steps.Enqueue("dispose");
        return ValueTask.CompletedTask;
    }
}

// begin-snippet: contextTransaction
/// <summary>
/// Runs each command in a transaction on the request's context: what the handler saves, and anything
/// else it does on the context's connection, commits together or not at all.
/// </summary>
sealed class ContextTransaction(TestContext data) :
    ICommandTransaction
{
    IDbContextTransaction? transaction;

    public async Task Begin(Cancel cancel) =>
        transaction = await data.Database.BeginTransactionAsync(cancel);

    public Task Commit(Cancel cancel) =>
        transaction!.CommitAsync(cancel);

    public ValueTask DisposeAsync()
    {
        if (transaction is not null)
        {
            return transaction.DisposeAsync();
        }

        return ValueTask.CompletedTask;
    }
}
// end-snippet
