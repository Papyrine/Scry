using MassTransit;
using MassTransit.Context;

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

    // A redelivery set on the consumer itself runs inside the filter, unlike one set on the bus or an
    // endpoint: it takes the failure, asks for the message again, and returns as if all were well.
    [Test]
    [Arguments("mt-flaky-consumer")]
    [Arguments("mt-flaky-consumer-scoped")]
    [Arguments("mt-flaky-consumer-scheduled")]
    public async Task AFailureTheConsumersOwnRedeliveryRecoversFromIsNotReported(string label)
    {
        var id = Guid.NewGuid();
        using var redelivering = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            consumer: (context, configurator) =>
            {
                if (label == "mt-flaky-consumer-scheduled")
                {
                    configurator.UseScheduledRedelivery(_ => _.Interval(1, ShipParcelConsumer.Later));
                }
                else
                {
                    RedeliverLater(context, configurator);
                }
            },
            before: (_, bus) => bus.UseDelayedMessageScheduler(),
            after: (context, bus) =>
            {
                if (label == "mt-flaky-consumer-scoped")
                {
                    bus.UseConsumeFilter(typeof(InAScopeOfItsOwn<>), context);
                }
            });
        var completions = Completions.On(redelivering);

        var receipts = await ScryServer.Send(redelivering.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(completions.Of(id)).IsEqualTo(1);
        }
    }

    // A consumer that asks for its own message again later returns as any other does, having done none
    // of the work. How it is asked for differs with what is configured, and where: by the redelivery of
    // the bus, an endpoint or the consumer, or by the scheduler alone; and an outbox holds it back, the
    // transactional one being the same whether what keeps it is memory or a database.
    [Test]
    [Arguments("scheduler")]
    [Arguments("bus")]
    [Arguments("endpoint")]
    [Arguments("consumer")]
    [Arguments("consumer-scoped")]
    [Arguments("consumer-outbox")]
    [Arguments("outbox-around")]
    [Arguments("outbox-around-consumer")]
    [Arguments("outbox-within")]
    [Arguments("transactional")]
    [Arguments("transactional-consumer")]
    public async Task ACommandItsConsumerPutsOffIsReportedOnceItIsDone(string where)
    {
        var id = Guid.NewGuid();
        var label = $"mt-put-off-{where}";
        using var host = await Start(
            consumers: _ =>
            {
                _.AddDelayedMessageScheduler();
                _.AddInMemoryInboxOutbox();
                if (where == "endpoint")
                {
                    _.AddConfigureEndpointsCallback((_, endpoint) => endpoint.UseDelayedRedelivery(_ => _.Interval(1, ShipParcelConsumer.Later)));
                }

                if (where.StartsWith("transactional", StringComparison.Ordinal))
                {
                    _.AddConfigureEndpointsCallback((context, _, endpoint) => endpoint.UseInMemoryInboxOutbox(context));
                }
            },
            consumer: (context, configurator) =>
            {
                if (where.Contains("consumer", StringComparison.Ordinal))
                {
                    // The transactional outbox drops a message with the id of one it has had already.
                    RedeliverLater(context, configurator, replaceMessageId: where == "transactional-consumer");
                }

                if (where is "consumer-outbox" or "outbox-within")
                {
                    configurator.UseInMemoryOutbox(context);
                }
            },
            before: (context, bus) =>
            {
                bus.UseDelayedMessageScheduler();
                if (where == "bus")
                {
                    bus.UseDelayedRedelivery(_ => _.Interval(1, ShipParcelConsumer.Later));
                }

                if (where.StartsWith("outbox-around", StringComparison.Ordinal))
                {
                    bus.UseInMemoryOutbox(context);
                }
            },
            after: (context, bus) =>
            {
                if (where == "consumer-scoped")
                {
                    bus.UseConsumeFilter(typeof(InAScopeOfItsOwn<>), context);
                }
            });
        var completions = Completions.On(host);

        var receipts = await ScryServer.Send(host.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(completions.Of(id)).IsEqualTo(1);

            // What the consumer has done to the message it asks for is done to it once.
            await Assert.That(ShipParcelConsumer.Asked(label)).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ACommandThatFailsAfterBeingPutOffIsReportedAsFailed()
    {
        var id = Guid.NewGuid();
        using var failing = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            before: (_, bus) => bus.UseDelayedMessageScheduler());
        var completions = Completions.On(failing);

        var receipts = await ScryServer.Send(failing.Services, "ShipParcel", new {label = "mt-put-off-failing", fail = true}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts("mt-put-off-failing")).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(completions.Of(id)).IsEqualTo(0);
        }
    }

    // Asking can fail, and then nothing is to come. MassTransit fails a message whose consumer could not
    // send something, whether or not the consumer let that go, so that is how the command ended.
    [Test]
    [Arguments("mt-in-vain-scheduler")]
    [Arguments("mt-in-vain-bus")]
    public async Task ACommandThatCouldNotBePutOffIsReportedAsFailed(string label)
    {
        var id = Guid.NewGuid();
        using var failing = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            before: (_, bus) =>
            {
                bus.UseDelayedMessageScheduler();
                if (label == "mt-in-vain-bus")
                {
                    bus.UseDelayedRedelivery(_ => _.Interval(1, ShipParcelConsumer.Later));
                }
            });
        var completions = Completions.On(failing);

        var receipts = await ScryServer.Send(failing.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);

            // Or which of the two the server heard of first would be the answer.
            await Assert.That(completions.Of(id)).IsEqualTo(0);
        }
    }

    // The same of anything else it could not send: where a retry then did without it, and where the
    // message was given another id on the way.
    [Test]
    [Arguments("mt-unsent")]
    [Arguments("mt-unsent-retried")]
    [Arguments("mt-unsent-redelivered")]
    public async Task ACommandWhoseConsumerCouldNotSendIsReportedAsFailed(string label)
    {
        var id = Guid.NewGuid();
        using var failing = await Start(
            retry: label == "mt-unsent-retried",
            consumers: _ => _.AddDelayedMessageScheduler(),
            redelivery: _ =>
            {
                _.ReplaceMessageId = true;
                _.Interval(1, TimeSpan.FromMilliseconds(20));
            });
        var completions = Completions.On(failing);

        var receipts = await ScryServer.Send(failing.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(label == "mt-unsent" ? 1 : 2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Failed);
            await Assert.That(completions.Of(id)).IsEqualTo(0);
        }
    }

    // An outbox within takes what could not be sent as the attempt failing, and a retry can recover.
    [Test]
    public async Task ACommandWhoseConsumerCouldSendInTheEndIsCompleted()
    {
        const string label = "mt-unsent-recovered";
        var id = Guid.NewGuid();
        using var recovering = await Start(
            consumer: (context, configurator) =>
            {
                configurator.UseMessageRetry(_ => _.Immediate(1));
                configurator.UseInMemoryOutbox(context);
            });
        var completions = Completions.On(recovering);

        var receipts = await ScryServer.Send(recovering.Services, "ShipParcel", new {label}, id);

        using (Assert.Multiple())
        {
            await Assert.That(ShipParcelConsumer.Attempts(label)).IsEqualTo(2);
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(completions.Of(id)).IsEqualTo(1);
        }
    }

    // The same message sent again, or scheduled, is one of its own: it has an id of its own, and nothing
    // that becomes of it will answer for the command.
    [Test]
    [Arguments("mt-sent-again")]
    [Arguments("mt-scheduled-again")]
    public async Task AMessageSentAgainIsNotTheCommandPutOff(string label)
    {
        using var again = await Start(
            consumers: _ => _.AddDelayedMessageScheduler(),
            before: (_, bus) => bus.UseDelayedMessageScheduler());

        var receipts = await ScryServer.Send(again.Services, "ShipParcel", new {label});

        await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
    }

    // A saga can ask for a message again until there is an instance to take it, which no consumer sees.
    [Test]
    [Arguments(true, false)]
    [Arguments(true, true)]
    [Arguments(false, false)]
    [Arguments(false, true)]
    public async Task ACommandPutOffUntilItsSagaBeginsIsReportedOnceItIsDone(bool scheduler, bool outbox)
    {
        var id = Guid.NewGuid();
        var label = $"mt-saga-{scheduler}-{outbox}";
        using var host = await Start(
            consumers: _ =>
            {
                _.AddDelayedMessageScheduler();
                if (scheduler)
                {
                    _.AddSagaStateMachine<ScheduledParcelMachine, ParcelSaga>().InMemoryRepository();
                }
                else
                {
                    _.AddSagaStateMachine<DelayedParcelMachine, ParcelSaga>().InMemoryRepository();
                }
            },
            before: (context, bus) =>
            {
                bus.UseDelayedMessageScheduler();
                if (outbox)
                {
                    bus.UseInMemoryOutbox(context);
                }
            },
            consumed: false);
        var completions = Completions.On(host);
        var bus = host.Services.GetRequiredService<IBus>();
        var put = new FirstConsumed();
        bus.ConnectConsumeObserver(put);

        // Packed once the command has been put off, there being no such parcel until then.
        var sending = ScryServer.Send(host.Services, "ShipParcel", new {label}, id);
        await put.Done;
        await bus.Publish(new ParcelPacked {Label = label});
        var receipts = await sending;

        using (Assert.Multiple())
        {
            await Assert.That(ParcelMachine.Shipped.ContainsKey(label)).IsTrue();
            await Assert.That(receipts.Last().Status).IsEqualTo(CommandStatus.Completed);
            await Assert.That(completions.Of(id)).IsEqualTo(1);
        }
    }

    static void RedeliverLater(IRegistrationContext context, IConsumerConfigurator<ShipParcelConsumer> configurator, bool replaceMessageId = false) =>
        configurator.UseDelayedRedelivery(
            _ =>
            {
                _.ReplaceMessageId = replaceMessageId;
                _.Interval(1, ShipParcelConsumer.Later);
            });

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
        Action<IRedeliveryConfigurator>? redelivery = null,
        Action<IRegistrationContext, IConsumerConfigurator<ShipParcelConsumer>>? consumer = null,
        // What is done to the bus before and after the filter is added.
        Action<IBusRegistrationContext, IInMemoryBusFactoryConfigurator>? before = null,
        Action<IBusRegistrationContext, IInMemoryBusFactoryConfigurator>? after = null,
        bool consumed = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        ScryServer.Add(builder.Services, window, _ => _.UseMassTransitCommands(_ => _.For<ShipParcel>().For<WeighParcel>()), second);
        builder.Services.AddMassTransit(
            _ =>
            {
                _.AddScryCommandCompletions();
                if (consumed)
                {
                    _.AddConsumer<ShipParcelConsumer>((context, configurator) => consumer?.Invoke(context, configurator));
                }

                _.AddConsumer<WeighParcelConsumer>();
                consumers?.Invoke(_);
                _.UsingInMemory(
                    (context, bus) =>
                    {
                        before?.Invoke(context, bus);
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
                        after?.Invoke(context, bus);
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
    /// <summary>
    /// When a message put off is handled again: long enough that the attempt before has been answered
    /// for, where it is going to be.
    /// </summary>
    public static readonly TimeSpan Later = TimeSpan.FromMilliseconds(500);

    static ConcurrentDictionary<string, int> attempts = new();
    static ConcurrentDictionary<string, int> asked = new();

    public static int Attempts(string label) =>
        attempts.GetValueOrDefault(label);

    /// <summary>How many messages were made for the one the consumer asked to have again.</summary>
    public static int Asked(string label) =>
        asked.GetValueOrDefault(label);

    public async Task Consume(ConsumeContext<ShipParcel> context)
    {
        var label = context.Message.Label;
        Seen.Add(
            label,
            context.Headers.Get<string>(ScryCommandHeaders.CommandId),
            context.Headers.Get<string>(ScryCommandHeaders.Caller));
        var attempt = attempts.AddOrUpdate(label, 1, (_, count) => count + 1);

        if (attempt == 1)
        {
            switch (label)
            {
                case "mt-sent-again":
                    var endpoint = await context.GetSendEndpoint(context.ReceiveContext.InputAddress);
                    await endpoint.Send(context.Message);
                    return;
                case "mt-scheduled-again":
                    await context.ScheduleSend(Later, context.Message);
                    return;
                case "mt-in-vain-scheduler":
                case "mt-in-vain-bus":
                    try
                    {
                        await context.Redeliver(Later, (_, _) => throw new NotSupportedException());
                    }
                    catch (NotSupportedException)
                    {
                    }

                    return;
                case "mt-unsent-redelivered":
                    throw new InvalidOperationException("The van is out.");
            }

            if (label.StartsWith("mt-put-off", StringComparison.Ordinal))
            {
                await context.Redeliver(Later, (_, _) => asked.AddOrUpdate(label, 1, (_, count) => count + 1));
                return;
            }
        }

        if (attempt == (label == "mt-unsent-redelivered" ? 2 : 1) &&
            label.StartsWith("mt-unsent", StringComparison.Ordinal))
        {
            try
            {
                await context.Publish(new ParcelPacked {Label = label}, _ => throw new NotSupportedException());
            }
            catch (NotSupportedException) when (label != "mt-unsent-retried")
            {
            }

            return;
        }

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

/// <summary>A filter of the application's, which gives what is beneath it a scope of its own.</summary>
public sealed class InAScopeOfItsOwn<TMessage> :
    IFilter<ConsumeContext<TMessage>>
    where TMessage : class
{
    public Task Send(ConsumeContext<TMessage> context, IPipe<ConsumeContext<TMessage>> next) =>
        next.Send(new ConsumeContextScope<TMessage>(context));

    public void Probe(ProbeContext context)
    {
    }
}

/// <summary>A parcel that has been packed, which has to be before it can be shipped.</summary>
public sealed class ParcelSaga :
    SagaStateMachineInstance
{
    public Guid CorrelationId { get; set; }
    public string CurrentState { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class ScheduledParcelMachine() :
    ParcelMachine(true);

public sealed class DelayedParcelMachine() :
    ParcelMachine(false);

public abstract class ParcelMachine :
    MassTransitStateMachine<ParcelSaga>
{
    public static ConcurrentDictionary<string, bool> Shipped { get; } = new();

    public Event<ParcelPacked> Packed { get; private set; } = null!;
    public Event<ShipParcel> Ship { get; private set; } = null!;
    public State Ready { get; private set; } = null!;

    // Whether a command for a parcel not packed yet is put off with the scheduler, which is the default,
    // or by the transport.
    protected ParcelMachine(bool scheduler)
    {
        InstanceState(_ => _.CurrentState);
        State(() => Ready);
        Event(
            () => Packed,
            _ =>
            {
                _.CorrelateBy((saga, context) => saga.Label == context.Message.Label);
                _.SelectId(_ => Guid.NewGuid());
            });
        Event(
            () => Ship,
            _ =>
            {
                _.CorrelateBy((saga, context) => saga.Label == context.Message.Label);
                _.OnMissingInstance(
                    missing => missing.Redeliver(
                        _ =>
                        {
                            _.UseMessageScheduler = scheduler;
                            _.Interval(20, ShipParcelConsumer.Later);
                        }));
            });
        Initially(
            When(Packed)
                .Then(_ => _.Saga.Label = _.Message.Label)
                .TransitionTo(Ready));
        During(
            Ready,
            When(Ship)
                .Then(_ => Shipped[_.Message.Label] = true)
                .Finalize());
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

/// <summary>When a bus has first finished with a <see cref="ShipParcel"/>, whatever was done about it.</summary>
sealed class FirstConsumed :
    IConsumeObserver
{
    TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Done => done.Task.WaitAsync(TimeSpan.FromSeconds(60));

    public Task PreConsume<T>(ConsumeContext<T> context)
        where T : class =>
        Task.CompletedTask;

    public Task PostConsume<T>(ConsumeContext<T> context)
        where T : class
    {
        if (context.Message is ShipParcel)
        {
            done.TrySetResult();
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
