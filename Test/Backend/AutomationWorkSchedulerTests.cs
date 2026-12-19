// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Backend.Service.AutomationScheduling;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;

using Moq;

[TestFixture]
internal static class AutomationWorkSchedulerTests
{
    private static readonly string[] ExpectedSequenceOrder = ["j1-step1", "j2-step1", "j1-step2", "j2-step2"];
    private static readonly string[] ExpectedFullSequenceOrder = ["j1-step1", "j2-step1", "j1-step2", "J1-Second", "j2-step2"];
    private static readonly string[] ExpectedSameTimeDescendants = ["parent", "child-1", "child-2", "grandchild-1"];
    private static readonly (int Address, int FunctionIndex, bool IsOn)[] ExpectedWhistleOn = [(7, 2, true)];
    private static readonly (int Address, int FunctionIndex, bool IsOn)[] ExpectedWhistleOnOff = [(7, 2, true), (7, 2, false)];
    private static readonly byte[] RBusFeedbackInPort1 = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x01];

    [Test]
    public static void VirtualClock_CreateTimer_Throws()
    {
        var clock = new VirtualAutomationClock();

        var exception = Assert.Throws<InvalidOperationException>(
            () => clock.CreateTimer(static _ => { }, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan));

        Assert.That(exception!.Message, Does.Contain("CreateTimer"));
    }

    [Test]
    public static void VirtualClock_UsesUtc2000EpochUtcTimeZoneAndCheckedArithmetic()
    {
        var clock = new VirtualAutomationClock();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(clock.GetUtcNow(), Is.EqualTo(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(clock.LocalTimeZone, Is.EqualTo(TimeZoneInfo.Utc));
            Assert.That(clock.GetTimestamp(), Is.Zero);
        }

        clock.AdvanceBy(TimeSpan.FromMilliseconds(250));
        Assert.That(clock.GetUtcNow(), Is.EqualTo(new DateTimeOffset(2000, 1, 1, 0, 0, 0, 250, TimeSpan.Zero)));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceBy(TimeSpan.FromTicks(-1)));
        Assert.Throws<OverflowException>(() => clock.AdvanceBy(TimeSpan.MaxValue));
    }

    [Test]
    public static async Task DeterministicScheduler_DrainsSameTimeDescendantsBeforeFutureTimers()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var log = new List<string>();
        var owner = Guid.NewGuid();

        scheduler.StartOwned("root", owner, async (_, ct) =>
        {
            log.Add("parent");
            var child1 = scheduler.StartOwned("child-1", owner, async (_, childCt) =>
            {
                log.Add("child-1");
                var grandChild = scheduler.StartOwned("grandchild-1", owner, async (_, gcCt) =>
                {
                    await scheduler.DeferTurnAsync(gcCt);
                    log.Add("grandchild-1");
                }, childCt);
                await scheduler.JoinAsync(grandChild, childCt);
            }, ct);

            var child2 = scheduler.StartOwned("child-2", owner, async (_, childCt) =>
            {
                await scheduler.DeferTurnAsync(childCt);
                log.Add("child-2");
            }, ct);

            await scheduler.WhenAllAsync(new[] { child1, child2 }, ct);
            await scheduler.DelayAsync(TimeSpan.FromMilliseconds(500), ct);
            log.Add("after-500ms");
        }, CancellationToken.None);

        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log, Is.EqualTo(ExpectedSameTimeDescendants));
            Assert.That(clock.GetUtcNow(), Is.EqualTo(VirtualAutomationClock.EpochUtc));
            Assert.That(scheduler.NextTimerDeadlineUtc, Is.EqualTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(500)));
        }

        await scheduler.AdvanceToNextInstantAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(clock.GetUtcNow(), Is.EqualTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(500)));
            Assert.That(log[^1], Is.EqualTo("after-500ms"));
            Assert.That(scheduler.HasPendingWork, Is.False);
        }
    }

    [Test]
    public static async Task DeterministicScheduler_CancellableWhenAllOverMultipleTargets_ResumesWaiterOnce()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        using var cts = new CancellationTokenSource();
        var owner = Guid.NewGuid();
        var resumes = 0;

        scheduler.StartOwned("parent", owner, async (_, _) =>
        {
            var child1 = scheduler.StartOwned("child-1", owner, async (_, ct) => await scheduler.DelayAsync(TimeSpan.FromSeconds(10), ct), CancellationToken.None);
            var child2 = scheduler.StartOwned("child-2", owner, async (_, ct) => await scheduler.DelayAsync(TimeSpan.FromSeconds(10), ct), CancellationToken.None);
            try
            {
                await scheduler.WhenAllAsync(new[] { child1, child2 }, cts.Token);
            }
            catch (OperationCanceledException)
            {
                resumes++;
            }

            // A stale second resume would re-enter the state machine while it waits here.
            await scheduler.DelayAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            resumes += 10;
        }, CancellationToken.None);

        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        Assert.That(resumes, Is.EqualTo(1));
        await scheduler.AdvanceToNextInstantAsync().ConfigureAwait(false);
        Assert.That(resumes, Is.EqualTo(11));
    }

    [Test]
    public static async Task DeterministicScheduler_SupportsNestedResultContinuationsWithoutLockCallbacks()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var gate = new object();
        var lockHeldDuringCallback = false;

        AutomationWorkHandle<int> child;
        lock (gate)
        {
            child = scheduler.StartOwned("nested-value", Guid.NewGuid(), async (_, ct) =>
            {
                if (Monitor.IsEntered(gate))
                {
                    lockHeldDuringCallback = true;
                }

                await scheduler.DelayAsync(TimeSpan.FromMilliseconds(50), ct);
                return 42;
            }, CancellationToken.None);
        }

        var parent = scheduler.StartOwned("parent-reader", Guid.NewGuid(), async (_, ct) =>
        {
            var value = await scheduler.JoinAsync(child, ct);
            return value * 2;
        }, CancellationToken.None);

        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lockHeldDuringCallback, Is.False, "StartOwned must never invoke callbacks synchronously under caller locks.");
            Assert.That(parent.State, Is.EqualTo(AutomationWorkState.WaitingChildren));
        }

        await scheduler.AdvanceToNextInstantAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(child.State, Is.EqualTo(AutomationWorkState.Terminal));
            Assert.That(parent.State, Is.EqualTo(AutomationWorkState.Terminal));
            Assert.That(await scheduler.JoinAsync(parent, CancellationToken.None), Is.EqualTo(84));
        }
    }

    [Test]
    public static async Task DeterministicScheduler_DetectsWaitingChildCyclesWithoutFutureDeadline()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        AutomationWorkHandle? handleA = null;
        AutomationWorkHandle? handleB = null;

        handleA = scheduler.StartOwned("cycle-a", Guid.NewGuid(), async (_, ct) =>
        {
            await scheduler.DeferTurnAsync(ct);
            await scheduler.JoinAsync(handleB!, ct);
        }, CancellationToken.None);

        handleB = scheduler.StartOwned("cycle-b", Guid.NewGuid(), async (_, ct) =>
        {
            await scheduler.DeferTurnAsync(ct);
            await scheduler.JoinAsync(handleA!, ct);
        }, CancellationToken.None);

        await Assert.ThatAsync(
            async () => await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false),
            Throws.InvalidOperationException).ConfigureAwait(false);
    }

    [Test]
    public static async Task DeterministicScheduler_RejectsOrdinaryTaskConfigureAwaitEscape()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var escapedGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        scheduler.StartOwned(
            "escaping-task",
            Guid.NewGuid(),
            async (_, _) => await escapedGate.Task.ConfigureAwait(false),
            CancellationToken.None);

        try
        {
            await Assert.ThatAsync(
                async () => await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false),
                Throws.InvalidOperationException).ConfigureAwait(false);
        }
        finally
        {
            escapedGate.TrySetResult();
        }
    }

    [Test]
    public static async Task DeterministicScheduler_SurfacesOwnedWorkFaultsAndJoinsCancellationCleanly()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var cleanupDone = false;

        var faulted = scheduler.StartOwned("faulted", Guid.NewGuid(), (_, _) =>
            throw new InvalidOperationException("Subscriber fault"), CancellationToken.None);

        await Assert.ThatAsync(
            async () => await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false),
            Throws.InvalidOperationException).ConfigureAwait(false);
        Assert.That(faulted.Fault, Is.TypeOf<InvalidOperationException>());

        var cleanScheduler = new DeterministicAutomationWorkScheduler(clock);
        using var cts = new CancellationTokenSource();
        var waiter = cleanScheduler.StartOwned("cancellable", Guid.NewGuid(), async (_, ct) =>
        {
            try
            {
                await cleanScheduler.DelayAsync(TimeSpan.FromSeconds(10), ct);
            }
            finally
            {
                cleanupDone = true;
            }
        }, cts.Token);

        await cleanScheduler.DrainCurrentInstantAsync().ConfigureAwait(false);
        Assert.That(waiter.State, Is.EqualTo(AutomationWorkState.WaitingTimer));

        await cts.CancelAsync().ConfigureAwait(false);
        await cleanScheduler.CancelAndDrainAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cleanupDone, Is.True);
            Assert.That(waiter.State, Is.EqualTo(AutomationWorkState.Terminal));
            Assert.That(cleanScheduler.HasPendingWork, Is.False);
        }
    }

    [Test]
    public static async Task IntegratedAutomationConsumers_PreserveIndependentJourneysDelayedPredecessorAndWhistleCleanup()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var log = new List<string>();
        var whistleCommands = new List<(int Address, int FunctionIndex, bool IsOn)>();

        var gateway = new Mock<ILocomotiveFunctionCommandGateway>();
        gateway.SetupGet(x => x.IsConnected).Returns(true);
        gateway.Setup(x => x.SetFunctionAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns<int, int, bool, CancellationToken>((addr, fn, isOn, _) =>
            {
                whistleCommands.Add((addr, fn, isOn));
                return Task.CompletedTask;
            });

        var workflowService = new Mock<IWorkflowService>();
        workflowService.Setup(x => x.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Returns<WorkflowExecutionRequest, CancellationToken>(async (req, ct) =>
            {
                if (req.Workflow.Name == "J1-First")
                {
                    log.Add("j1-step1");
                    await scheduler.DelayAsync(TimeSpan.FromMilliseconds(100), ct);
                    log.Add("j1-step2");
                }
                else if (req.Workflow.Name == "J2-First")
                {
                    log.Add("j2-step1");
                    await scheduler.DelayAsync(TimeSpan.FromMilliseconds(200), ct);
                    log.Add("j2-step2");
                }
                else
                {
                    log.Add(req.Workflow.Name);
                }

                return new WorkflowExecutionResult
                {
                    ExecutionId = Guid.NewGuid(),
                    WorkflowId = req.Workflow.Id,
                    SourceCorrelationId = req.SourceCorrelationId,
                    Status = WorkflowExecutionStatus.Succeeded
                };
            });

        var wfJ1First = new Workflow { Name = "J1-First" };
        var wfJ1Second = new Workflow { Name = "J1-Second" };
        var wfJ2First = new Workflow { Name = "J2-First" };
        var loco = new Locomotive { DigitalAddress = 7 };
        var journey1 = new Journey
        {
            Name = "J1",
            IsActive = true,
            EventPlan = new JourneyEventPlan
            {
                Events =
                [
                    new JourneyEvent { InPort = 1, Count = 1, WorkflowId = wfJ1First.Id },
                    new JourneyEvent { InPort = 1, Count = 1, WorkflowId = wfJ1Second.Id }
                ]
            }
        };
        var journey2 = new Journey
        {
            Name = "J2",
            IsActive = true,
            EventPlan = new JourneyEventPlan
            {
                Events = [new JourneyEvent { InPort = 1, Count = 1, WorkflowId = wfJ2First.Id }]
            }
        };
        var project = new Project
        {
            Locomotives = [loco],
            Workflows = [wfJ1First, wfJ1Second, wfJ2First],
            Journeys = [journey1, journey2],
            LocomotiveWhistleRules =
            [
                new LocomotiveWhistleRule
                {
                    LocomotiveId = loco.Id,
                    InPort = 1,
                    FunctionIndex = 2,
                    DelayMilliseconds = 0,
                    ActiveDurationMilliseconds = 150
                }
            ]
        };

        FeedbackReceivedHandler? receivedHandler = null;
        var z21 = new Mock<IZ21>();
        z21.SetupAdd(x => x.Received += It.IsAny<FeedbackReceivedHandler>()).Callback<FeedbackReceivedHandler>(handler => receivedHandler += handler);
        z21.SetupRemove(x => x.Received -= It.IsAny<FeedbackReceivedHandler>()).Callback<FeedbackReceivedHandler>(handler => receivedHandler -= handler);
        using var counters = new InPortCounterService(
            z21.Object,
            new AppSettings { Counter = { CountOfFeedbackPoints = 5, UseTimerFilter = false } },
            clock,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InMemory);
        using var coordinator = new WorkflowExecutionCoordinator(workflowService.Object, clock, scheduler);
        using var journeyManager = new JourneyManager(
            project,
            new ActionExecutionContext { Z21 = z21.Object },
            new JourneyManagerDependencies
            {
                StopTransitionService = new JourneyStopTransitionService(),
                RuntimeStateStore = new NullJourneyRuntimeStateStore(),
                EventBus = bus,
                ExecutionCoordinator = coordinator,
                InPortCounterService = counters,
                WorkScheduler = scheduler
            },
            NullLogger<JourneyManager>.Instance);
        using var whistles = new LocomotiveWhistleAutomationService(
            bus,
            gateway.Object,
            NullLogger<LocomotiveWhistleAutomationService>.Instance,
            clock,
            scheduler);
        whistles.Activate(project);

        // Trigger feedback on InPort 1 at t=0, then coalesce whistle at t=50ms.
        var correlationId = Guid.NewGuid();
        receivedHandler?.Invoke(new FeedbackResult(RBusFeedbackInPort1, correlationId));
        bus.Publish(new FeedbackReceivedEvent(1, correlationId));
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log, Is.EqualTo(ExpectedSequenceOrder[..2]), "J1-Second waits for delayed J1-First; J2 runs independently.");
            Assert.That(whistleCommands, Is.EqualTo(ExpectedWhistleOn));
        }

        // Advance to t=50ms and fire a second raw feedback pulse to extend the whistle until t=200ms.
        clock.AdvanceBy(TimeSpan.FromMilliseconds(50));
        bus.Publish(new FeedbackReceivedEvent(1, Guid.NewGuid()));
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        // Advance through t=100ms (J1-First finishes & J1-Second executes) and t=200ms (J2-First finishes & whistle turns off).
        while (scheduler.HasPendingWork)
        {
            await scheduler.AdvanceToNextInstantAsync().ConfigureAwait(false);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log, Is.EqualTo(ExpectedFullSequenceOrder));
            Assert.That(whistleCommands, Is.EqualTo(ExpectedWhistleOnOff));
        }
    }
}
