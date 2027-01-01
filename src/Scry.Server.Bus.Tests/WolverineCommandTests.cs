using Wolverine;
using Wolverine.ErrorHandling;

/// <summary>
/// Commands over Wolverine's local queues, the server and its handlers in one application: the command
/// sent with its headers, handled by an ordinary handler, and finished on the server by the response
/// the middleware sends — or, where the error policy sends the message to the error queue, by the
/// failure it adds.
/// </summary>
// A group of its own, so nothing else in the assembly runs beside it: Wolverine compiles its handler
// chains with Roslyn on a host's first message, and on a starved runner that compile took the pool the
// other buses' commands were waiting on.
[ParallelGroup("Wolverine")]
public class WolverineCommandTests
{
    // One host for each window rather than one a test: Wolverine compiles a host's handler chains on its
    // first message, one host at a time, so five hosts sending at once each waited out all five compiles.
    static IHost host = null!;
    static IHost pendingHost = null!;
    static IHost noReplyHost = null!;

    [Before(Class)]
    public static async Task StartHosts()
    {
        host = await Start();
        pendingHost = await Start(window: TimeSpan.Zero);
        noReplyHost = await Start(noReply: true);
    }

    [After(Class)]
    public static async Task StopHosts()
    {
        await noReplyHost.StopAsync();
        await pendingHost.StopAsync();
        await host.StopAsync();
        noReplyHost.Dispose();
        pendingHost.Dispose();
        host.Dispose();
    }

    [Test]
    public async Task SendsThroughTheBusAndCompletesWithinTheWindow()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-within"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARemoteWorkerCompletesTheCommand()
    {
        var receipts = await ScryServer.Send(pendingHost.Services, "ShipParcel", new {label = "wolverine-pending"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CarriesTheHeaders()
    {
        var id = Guid.NewGuid();

        await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-headers"}, id, caller: "alice");

        await Assert.That(Seen.For("wolverine-headers")).IsEqualTo((id.ToString("D"), "alice"));
    }

    [Test]
    public async Task ATypedResultTravelsBack()
    {
        var id = Guid.NewGuid();
        var receipts = await ScryServer.Send(host.Services, "WeighParcel", new {grams = 21}, id);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Result!.Value.GetProperty("grams").GetInt32()).IsEqualTo(42);
            await Assert.That(await ScryServer.ResultRows(host.Services, id)).IsEquivalentTo(["Parcel[21] via result"]);
        }
    }

    [Test]
    public async Task AHandlerThatExhaustsRetriesIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-failing", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // A transport that carries no reply address: the completion is published, for the application's
    // routing to carry back, rather than sent to a sender Wolverine cannot name.
    [Test]
    public async Task WithoutAReplyAddressTheCompletionIsPublished()
    {
        var receipts = await ScryServer.Send(noReplyHost.Services, "ShipParcel", new {label = "wolverine-no-reply"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.ReplyUriOf("wolverine-no-reply")).IsNull();
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task WithoutAReplyAddressTheFailureIsPublished()
    {
        var receipts = await ScryServer.Send(noReplyHost.Services, "ShipParcel", new {label = "wolverine-no-reply-failing", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.ReplyUriOf("wolverine-no-reply-failing")).IsNull();
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // Middleware that stops a message ends it without its handler having run, and with nothing thrown
    // for an error policy to act on. Unanswered, the command was pending until the server gave up on it.
    [Test]
    public async Task ACommandMiddlewareStopsIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-stopped"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-stopped")).IsEqualTo(0);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // The same from the handler's own class, where Wolverine stops for the messages it returns.
    [Test]
    public async Task ACommandTheHandlersValidationStopsIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-invalid"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-invalid")).IsEqualTo(0);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    [Test]
    public async Task WithoutAReplyAddressAStopIsPublished()
    {
        var receipts = await ScryServer.Send(noReplyHost.Services, "ShipParcel", new {label = "wolverine-stopped-no-reply"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
    }

    // An exception the handler's class takes for its own never reaches an error policy, so there too
    // nothing but the end of the chain says the handler did not finish.
    [Test]
    public async Task ACommandWhoseExceptionIsSwallowedIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-lost"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-lost")).IsEqualTo(1);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
        }
    }

    // A throw is the error policy's to decide, so an attempt that fails and a retry that succeeds is a
    // completed command.
    [Test]
    public async Task AFailureARetryRecoversFromIsNotReported()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-flaky"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-flaky")).IsEqualTo(2);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
        }
    }

    // Nor is every stop an end: middleware that puts a message off until later stops this attempt at it,
    // and how the command ends is for the later one to say.
    [Test]
    public async Task ACommandMiddlewarePutsOffIsReportedOnceItIsDone()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-put-off"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-put-off")).IsEqualTo(1);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
        }
    }

    // A handler that puts its own message off returns as any other does, having done none of the work.
    [Test]
    public async Task ACommandItsHandlerPutsOffIsReportedOnceItIsDone()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-later"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-later")).IsEqualTo(2);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
        }
    }

    // Put off until a time already past, the message is being handled again before this attempt at it has
    // returned. Nothing is left waiting by then that could be asked about: only Wolverine's own word for
    // what the attempt did still says it, which is what fails here on a Wolverine that no longer has it.
    [Test]
    public async Task ACommandPutOffUntilNowIsReportedByTheLaterAttempt()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-again"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Again.IsCompletedSuccessfully).IsTrue();
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
            await Assert.That(receipts.Last().Result!.Value.GetProperty("grams").GetInt32()).IsEqualTo(2);
        }
    }

    // Wolverine counts the attempt that put the message off, and the error policy here speaks of a first
    // failure alone. What becomes of a second is Wolverine's default, which is the error queue too.
    [Test]
    public async Task ACommandThatFailsAfterBeingPutOffIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-later-failing"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-later-failing")).IsEqualTo(2);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // The same with nothing put off: a retry one policy asked for, that fails as another has the say of.
    [Test]
    public async Task ARetryThatFailsAnotherWayIsReportedAsFailed()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "wolverine-worse"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelWolverineHandler.Attempts("wolverine-worse")).IsEqualTo(2);
            await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Failed], CollectionOrdering.Matching);
        }
    }

    // What a policy says of every attempt stands, and so does what Wolverine does with a message that is
    // not a command.
    [Test]
    public async Task OnlyAPolicyThatLeavesLaterAttemptsUnsaidIsAddedTo()
    {
        var unsaid = new WolverineOptions();
        unsaid.Policies.OnAnyException().RetryOnce().Then.MoveToErrorQueue().AndScryFailure();
        var said = new WolverineOptions();
        said.Policies.OnAnyException().ScheduleRetryIndefinitely(TimeSpan.FromMinutes(1)).AndScryFailure();

        using (Assert.Multiple())
        {
            await Assert.That(AfterFive(unsaid, command: true)).IsEqualTo("CompositeContinuation");
            await Assert.That(AfterFive(unsaid, command: false)).IsEqualTo("MoveToErrorQueue");
            await Assert.That(said.Policies.Failures.Last().ToString()).Contains("repeat: Schedule");
        }

        static string AfterFive(WolverineOptions options, bool command)
        {
            var envelope = new Envelope
            {
                Attempts = 5
            };
            if (command)
            {
                envelope.Headers[ScryCommandHeaders.CommandId] = Guid.NewGuid().ToString("D");
            }

            options.Policies.Failures.Last().TryCreateContinuation(new InvalidOperationException(), envelope, out var continuation);
            return continuation.GetType().Name;
        }
    }

    // Asked for twice, as by a shared configuration and a host's own, it is added once: a second would
    // take a command the first had answered for one that was stopped.
    [Test]
    public async Task UsingCommandsTwiceIsUsingThemOnce()
    {
        var options = new WolverineOptions();
        options.UseScryCommands();
        var policies = options.Policies.Count();

        options.UseScryCommands();

        await Assert.That(options.Policies.Count()).IsEqualTo(policies);
    }

    [Test]
    public async Task TheAdapterClaimsOnlyWhatItWasTold()
    {
        var dispatcher = host.Services.GetRequiredService<WolverineDispatcher>();

        using (Assert.Multiple())
        {
            await Assert.That(dispatcher.CanDispatch(typeof(ShipParcel))).IsTrue();
            await Assert.That(dispatcher.CanDispatch(typeof(LocalChore))).IsFalse();
        }
    }

    [Test]
    public async Task TwoAdaptersClaimingOneCommandRefuseStartup()
    {
        using var second = await Start(second: true);

        var exception = Assert.ThrowsExactly<Exception>(() => ScryServer.EnsureDispatchable(second.Services));

        await Assert.That(exception.Message).Contains("claimed by");
    }

    static async Task<IHost> Start(TimeSpan? window = null, bool second = false, bool noReply = false)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        ScryServer.Add(builder.Services, window, _ => _.UseWolverineCommands(_ => _.For<ShipParcel>().For<WeighParcel>()), second);
        builder.UseWolverine(
            _ =>
            {
                // Only these: the test assembly also holds the other buses' handlers and consumers.
                _.Discovery.DisableConventionalDiscovery();
                _.Discovery.IncludeType(typeof(ShipParcelWolverineHandler));
                _.Discovery.IncludeType(typeof(WeighParcelWolverineHandler));
                _.AddScryCommandCompletions();
                if (noReply)
                {
                    // Wolverine fills in the reply address after any outgoing rule, so it is taken off
                    // on arrival instead: a transport that carries none, as the handler sees it.
                    _.Policies.AddMiddleware(typeof(DropReplyAddress), chain => chain.MessageType == typeof(ShipParcel));
                }

                // Before UseScryCommands, which has to hear of a stop whichever was added first.
                _.Policies.AddMiddleware(typeof(StopParcel), chain => chain.MessageType == typeof(ShipParcel));
                _.UseScryCommands();
                _.Policies.OnException<TimeoutException>().RetryTimes(2);
                _.Policies.OnAnyException().MoveToErrorQueue().AndScryFailure();
            });
        var host = builder.Build();
        await host.StartAsync();
        return host;
    }
}

public static class DropReplyAddress
{
    public static void Before(Envelope envelope) =>
        envelope.ReplyUri = null;
}

public static class StopParcel
{
    static ConcurrentDictionary<string, bool> putOff = new();

    public static async Task<HandlerContinuation> BeforeAsync(ShipParcel message, IMessageContext context)
    {
        if (message.Label.StartsWith("wolverine-stopped", StringComparison.Ordinal))
        {
            return HandlerContinuation.Stop;
        }

        if (message.Label == "wolverine-put-off" &&
            putOff.TryAdd(message.Label, true))
        {
            // Long enough that this attempt has ended before the next one begins.
            await context.ReScheduleCurrentAsync(TimeProvider.System.GetUtcNow().AddSeconds(2));
            return HandlerContinuation.Stop;
        }

        return HandlerContinuation.Continue;
    }
}

public static class ShipParcelWolverineHandler
{
    static ConcurrentDictionary<string, Uri?> replies = new();
    static ConcurrentDictionary<string, int> attempts = new();

    // Where each message said its response was to go, by its label.
    public static Uri? ReplyUriOf(string label) =>
        replies[label];

    // How many times the handler itself ran for each.
    public static int Attempts(string label) =>
        attempts.GetValueOrDefault(label);

    public static IEnumerable<string> Validate(ShipParcel message)
    {
        if (message.Label == "wolverine-invalid")
        {
            yield return "The parcel has no address.";
        }
    }

    // For the message put off until now: that its second attempt has begun, and that it is done.
    static TaskCompletionSource began = new(TaskCreationOptions.RunContinuationsAsynchronously);
    static TaskCompletionSource again = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task Again => again.Task;

    public static async Task Handle(ShipParcel message, Envelope envelope, IMessageContext context)
    {
        Seen.Add(message.Label, envelope.Headers.GetValueOrDefault(ScryCommandHeaders.CommandId), envelope.Headers.GetValueOrDefault(ScryCommandHeaders.Caller));
        replies[message.Label] = envelope.ReplyUri;
        var attempt = attempts.AddOrUpdate(message.Label, 1, (_, count) => count + 1);
        if (message.Fail)
        {
            throw new InvalidOperationException("The parcel could not be shipped.");
        }

        switch (message.Label)
        {
            case "wolverine-lost":
                throw new KeyNotFoundException("The parcel was lost.");
            case "wolverine-flaky" or "wolverine-worse" when attempt == 1:
                throw new TimeoutException("The parcel was not ready.");
            case "wolverine-worse":
                throw new InvalidOperationException("The parcel was not fit to ship.");
            case "wolverine-later" or "wolverine-later-failing" when attempt == 1:
                await context.ReScheduleCurrentAsync(TimeProvider.System.GetUtcNow().AddSeconds(2));
                break;
            case "wolverine-later-failing":
                throw new InvalidOperationException("The parcel was still not ready.");
            case "wolverine-again" when attempt == 1:
                await context.ReScheduleCurrentAsync(TimeProvider.System.GetUtcNow().AddSeconds(-1));
                await began.Task.WaitAsync(TimeSpan.FromSeconds(30));
                break;
            case "wolverine-again":
                // The attempt before ends while this one holds its result.
                context.SetScryResult(new Weighed {Grams = attempt});
                began.SetResult();

                // Long enough for it to have ended.
                await Task.Delay(TimeSpan.FromSeconds(1));
                again.SetResult();
                break;
        }
    }

    // Returning is what tells Wolverine the exception has been dealt with.
    public static void OnException(KeyNotFoundException exception)
    {
    }
}

// begin-snippet: wolverineResult
public static class WeighParcelWolverineHandler
{
    public static void Handle(WeighParcel message, IMessageContext context) =>
        context.SetScryResult(
            new Weighed
            {
                Grams = message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [message.Grams]));
}
// end-snippet
