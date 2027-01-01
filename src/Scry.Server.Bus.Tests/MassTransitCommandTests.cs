using MassTransit;

/// <summary>
/// Commands over MassTransit's in-memory transport, the server and its consumers on one bus: the
/// command published with its headers, consumed by an ordinary consumer, and finished on the server by
/// the completion the filter publishes.
/// </summary>
public class MassTransitCommandTests
{
    // One host for each window rather than one a test: a bus a test, all starting at once, is what a
    // starved runner spent its time on, until a command outlasted the 60 seconds Send waits.
    static IHost host = null!;
    static IHost pendingHost = null!;

    [Before(Class)]
    public static async Task StartHosts()
    {
        host = await Start();
        pendingHost = await Start(window: TimeSpan.Zero);
    }

    [After(Class)]
    public static async Task StopHosts()
    {
        await pendingHost.StopAsync();
        await host.StopAsync();
        pendingHost.Dispose();
        host.Dispose();
    }
    [Test]
    public async Task SendsThroughTheBusAndCompletesWithinTheWindow()
    {
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "mt-within"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARemoteWorkerCompletesTheCommand()
    {
        var receipts = await ScryServer.Send(pendingHost.Services, "ShipParcel", new {label = "mt-pending"});

        await Assert.That(receipts.Select(_ => _.Status)).IsEquivalentTo([CommandStatus.Pending, CommandStatus.Completed], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CarriesTheHeaders()
    {
        var id = Guid.NewGuid();

        await ScryServer.Send(host.Services, "ShipParcel", new {label = "mt-headers"}, id, caller: "alice");

        await Assert.That(Seen.For("mt-headers")).IsEqualTo((id.ToString("D"), "alice"));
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
        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label = "mt-failing", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // A failed attempt is the retry's to decide, so it is not reported: an attempt that fails and a
    // retry that succeeds is a completed command. The filter runs inside the retry whichever order the
    // two are configured in, which is why a failure is told by the fault MassTransit publishes once
    // nothing more will be tried, and not by the filter.
    [Test]
    public async Task AFailureARetryRecoversFromIsNotReported()
    {
        using var retrying = await Start(retry: true);

        var receipts = await ScryServer.Send(retrying.Services, "ShipParcel", new {label = "mt-flaky"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts("mt-flaky")).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // Configured the other way round, the same.
    [Test]
    public async Task AFailureARetryRecoversFromIsNotReportedWhicheverOrder()
    {
        using var retrying = await Start(retry: true, retryFirst: true);

        var receipts = await ScryServer.Send(retrying.Services, "ShipParcel", new {label = "mt-flaky-first"});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts("mt-flaky-first")).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // Every attempt failing is a failed command, told once the retries are spent.
    [Test]
    public async Task AFailureNoRetryRecoversFromIsReportedOnceTheyAreSpent()
    {
        using var retrying = await Start(retry: true);

        var receipts = await ScryServer.Send(retrying.Services, "ShipParcel", new {label = "mt-failing-retried", fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts("mt-failing-retried")).IsEqualTo(3);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // MassTransit copies a message's headers onto whatever its consumer publishes, the command's id
    // among them. The completion is the first thing that reaches: on a bus that both serves and works,
    // it came back as a command of its own, whose completion did too, without end.
    [Test]
    public async Task ACommandIsCompletedOnce()
    {
        var id = Guid.NewGuid();
        using var counting = await Start();
        var completions = Completions.On(counting);

        var receipts = await ScryServer.Send(counting.Services, "ShipParcel", new {label = "mt-once"}, id);
        await counting.StopAsync();

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(completions.Of(id)).IsEqualTo(1);
        }
    }

    // What a consumer publishes is not the command, for all that it carries its header: its being
    // consumed says nothing about a command whose own consumer is still at work, and here goes on to fail.
    [Test]
    public async Task AFollowUpIsNotTheCommand()
    {
        var id = Guid.NewGuid();
        using var following = await Start(consumers: _ => _.AddConsumer<ParcelShippedConsumer>());
        var completions = Completions.On(following);

        var receipts = await ScryServer.Send(following.Services, "ShipParcel", new {label = "mt-follow-up", fail = true}, id);
        await following.StopAsync();

        using (Assert.Multiple())
        {
            await Assert.That(ParcelShippedConsumer.CommandId).IsEqualTo(id.ToString("D"));
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(completions.Of(id)).IsEqualTo(0);
        }
    }

    // Nor is the fault published for a command that failed, which a worker may consume for reasons of
    // its own: it would be a completion of the very command that failed.
    [Test]
    public async Task AFaultConsumedByTheWorkerIsNotTheCommand()
    {
        var id = Guid.NewGuid();
        using var faulting = await Start(consumers: _ => _.AddConsumer<ShipParcelFaultConsumer>());
        var completions = Completions.On(faulting);

        var receipts = await ScryServer.Send(faulting.Services, "ShipParcel", new {label = "mt-fault-consumed", fail = true}, id);
        await ShipParcelFaultConsumer.Consumed;
        await faulting.StopAsync();

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(completions.Of(id)).IsEqualTo(0);
        }
    }

    // A redelivery is the command still, and where it is set to replace the message's id, which a broker
    // that drops duplicates needs, the one it had goes with it.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ARedeliveredCommandIsStillTheCommand(bool replaceMessageId)
    {
        var label = $"mt-flaky-redelivered-{replaceMessageId}";
        using var redelivering = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            redelivery: _ =>
            {
                _.ReplaceMessageId = replaceMessageId;
                _.Interval(1, TimeSpan.FromMilliseconds(20));
            });

        var receipts = await ScryServer.Send(redelivering.Services, "ShipParcel", new {label});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    // And where no redelivery recovers it, the fault is for the last of them: a message whose id, where
    // it was replaced, is not the command's.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AFailureNoRedeliveryRecoversFromIsReportedOnceTheyAreSpent(bool replaceMessageId)
    {
        var label = $"mt-failing-redelivered-{replaceMessageId}";
        using var redelivering = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            redelivery: _ =>
            {
                _.ReplaceMessageId = replaceMessageId;
                _.Interval(2, TimeSpan.FromMilliseconds(20));
            });

        var receipts = await ScryServer.Send(redelivering.Services, "ShipParcel", new {label, fail = true});

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(3);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(receipts.Last().Error).IsEqualTo("Command execution failed.");
        }
    }

    // The fault of what a consumer published carries the command's id as well, copied with the rest,
    // and says nothing about the command: here its consumer hears of it, and goes on to succeed.
    [Test]
    public async Task AFollowUpThatFailsIsNotTheCommandFailing()
    {
        using var following = await Start(consumers: _ => _.AddConsumer<FailingParcelShippedConsumer>());
        following.Services.GetRequiredService<IBus>().ConnectConsumeObserver(new FollowUpFaults());

        var receipts = await ScryServer.Send(following.Services, "ShipParcel", new {label = "mt-follow-up-failing"});

        using (Assert.Multiple())
        {
            await Assert.That(await FollowUpFaults.Heard).IsNotNull();
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
        }
    }

    [Test]
    public async Task TheAdapterClaimsOnlyWhatItWasTold()
    {
        var dispatcher = host.Services.GetRequiredService<MassTransitDispatcher>();

        using (Assert.Multiple())
        {
            await Assert.That(dispatcher.CanDispatch(typeof(ShipParcel))).IsTrue();
            await Assert.That(dispatcher.CanDispatch(typeof(LocalChore))).IsFalse();
        }
        var receipts = await ScryServer.Send(host.Services, "LocalChore", new { });
        await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
    }

    [Test]
    public async Task TwoAdaptersClaimingOneCommandRefuseStartup()
    {
        using var second = await Start(second: true);

        var exception = Assert.ThrowsExactly<Exception>(() => ScryServer.EnsureDispatchable(second.Services));

        await Assert.That(exception.Message).Contains("claimed by");
    }

    static async Task<IHost> Start(
        TimeSpan? window = null,
        bool second = false,
        bool retry = false,
        bool retryFirst = false,
        Action<IBusRegistrationConfigurator>? consumers = null,
        Action<IRedeliveryConfigurator>? redelivery = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        ScryServer.Add(builder.Services, window, _ => _.UseMassTransitCommands(_ => _.For<ShipParcel>().For<WeighParcel>()), second);
        builder.Services.AddMassTransit(
            _ =>
            {
                _.AddScryCommandCompletions();
                _.AddConsumer<ShipParcelConsumer>();
                _.AddConsumer<WeighParcelConsumer>();
                consumers?.Invoke(_);
                _.UsingInMemory(
                    (context, bus) =>
                    {
                        if (redelivery is not null)
                        {
                            bus.UseDelayedMessageScheduler();
                            bus.UseDelayedRedelivery(redelivery);
                        }

                        if (retryFirst)
                        {
                            bus.UseMessageRetry(_ => _.Immediate(2));
                        }

                        bus.UseScryCommands(context);
                        if (retry && !retryFirst)
                        {
                            bus.UseMessageRetry(_ => _.Immediate(2));
                        }

                        bus.ConfigureEndpoints(context);
                    });
            });
        var host = builder.Build();
        await host.StartAsync();
        return host;
    }
}

public sealed class ShipParcelConsumer :
    IConsumer<ShipParcel>
{
    static ConcurrentDictionary<string, int> attempts = new();

    public static int Attempts(string label) =>
        attempts.GetValueOrDefault(label);

    public async Task Consume(ConsumeContext<ShipParcel> context)
    {
        Seen.Add(
            context.Message.Label,
            context.Headers.Get<string>(ScryCommandHeaders.CommandId),
            context.Headers.Get<string>(ScryCommandHeaders.Caller));
        var attempt = attempts.AddOrUpdate(context.Message.Label, 1, (_, count) => count + 1);

        // At work still when what it published has been consumed.
        if (context.Message.Label == "mt-follow-up")
        {
            await context.Publish(new ParcelShipped());
            await ParcelShippedConsumer.Consumed;
        }

        // And still when the server has heard that what it published failed.
        if (context.Message.Label == "mt-follow-up-failing")
        {
            await context.Publish(new ParcelShipped());
            await FollowUpFaults.Heard;
        }

        if (context.Message.Fail)
        {
            throw new InvalidOperationException("The parcel could not be shipped.");
        }

        // Fails its first attempt only, for a retry to recover from.
        if (context.Message.Label.StartsWith("mt-flaky", StringComparison.Ordinal) &&
            attempt == 1)
        {
            throw new InvalidOperationException("The parcel was not ready.");
        }
    }
}

public sealed class ParcelShippedConsumer :
    IConsumer<ParcelShipped>
{
    static TaskCompletionSource<string?> consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task Consumed => consumed.Task.WaitAsync(TimeSpan.FromSeconds(60));

    /// <summary>The command id on the message, which its publisher never set.</summary>
    public static string? CommandId => consumed.Task.Result;

    public Task Consume(ConsumeContext<ParcelShipped> context)
    {
        consumed.TrySetResult(context.Headers.Get<string>(ScryCommandHeaders.CommandId));
        return Task.CompletedTask;
    }
}

public sealed class ShipParcelFaultConsumer :
    IConsumer<Fault<ShipParcel>>
{
    static TaskCompletionSource consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static Task Consumed => consumed.Task.WaitAsync(TimeSpan.FromSeconds(60));

    public Task Consume(ConsumeContext<Fault<ShipParcel>> context)
    {
        consumed.TrySetResult();
        return Task.CompletedTask;
    }
}

public sealed class FailingParcelShippedConsumer :
    IConsumer<ParcelShipped>
{
    public Task Consume(ConsumeContext<ParcelShipped> context) =>
        throw new InvalidOperationException("Nobody could be told of the parcel.");
}

/// <summary>When the server's own consumer of faults has heard that a follow-up failed.</summary>
sealed class FollowUpFaults :
    IConsumeObserver
{
    static TaskCompletionSource<string?> heard = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The command id on the fault, which nothing set there.</summary>
    public static Task<string?> Heard => heard.Task.WaitAsync(TimeSpan.FromSeconds(60));

    public Task PreConsume<T>(ConsumeContext<T> context)
        where T : class =>
        Task.CompletedTask;

    public Task PostConsume<T>(ConsumeContext<T> context)
        where T : class
    {
        if (context.Message is Fault fault &&
            fault.FaultMessageTypes.Any(_ => _.EndsWith(nameof(ParcelShipped), StringComparison.Ordinal)))
        {
            heard.TrySetResult(context.Headers.Get<string>(ScryCommandHeaders.CommandId));
        }

        return Task.CompletedTask;
    }

    public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception)
        where T : class =>
        Task.CompletedTask;
}

/// <summary>How many times a bus published that each command succeeded.</summary>
sealed class Completions :
    IPublishObserver
{
    ConcurrentDictionary<Guid, int> counts = new();

    public static Completions On(IHost host)
    {
        var completions = new Completions();
        host.Services.GetRequiredService<IBus>().ConnectPublishObserver(completions);
        return completions;
    }

    public int Of(Guid command) =>
        counts.GetValueOrDefault(command);

    public Task PrePublish<T>(PublishContext<T> context)
        where T : class
    {
        if (context.Message is MassTransitCommandCompleted completion)
        {
            counts.AddOrUpdate(completion.Id, 1, (_, count) => count + 1);
        }

        return Task.CompletedTask;
    }

    public Task PostPublish<T>(PublishContext<T> context)
        where T : class =>
        Task.CompletedTask;

    public Task PublishFault<T>(PublishContext<T> context, Exception exception)
        where T : class =>
        Task.CompletedTask;
}

// begin-snippet: massTransitResult
public sealed class WeighParcelConsumer :
    IConsumer<WeighParcel>
{
    public Task Consume(ConsumeContext<WeighParcel> context)
    {
        context.SetScryResult(
            new Weighed
            {
                Grams = context.Message.Grams * 2
            },
            new ScryDisclosureRow("Parcel", [context.Message.Grams]));
        return Task.CompletedTask;
    }
}
// end-snippet
