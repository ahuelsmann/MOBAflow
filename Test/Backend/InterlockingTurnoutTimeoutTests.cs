// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using global::Moba.Backend.Events;
using global::Moba.Backend.Interface;
using global::Moba.Backend.Service.Interlocking;
using global::Moba.Common.Events;
using global::Moba.Domain;
using global::Moba.Test.Helpers;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Moq;

/// <summary>
/// A turnout command whose confirmation never arrives must end as Failed at its deadline (#590).
/// All timing runs on a fake clock; nothing sleeps.
/// </summary>
[TestFixture]
internal sealed class InterlockingTurnoutTimeoutTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Test]
    public async Task NoReply_FailsAtDeadlineAndPublishesOnce_ThenAcceptsNextCommand()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);

        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.TimeoutSnapshots, Is.Empty);

        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync();
        var next = await fixture.CommandAsync(fixture.TurnoutA);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(1));
        Assert.That(fixture.TimeoutSnapshots[0].Snapshot.Turnouts[fixture.TurnoutA].Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(next.Code, Is.Not.EqualTo("turnout.command.busy"));
        Assert.That(next.Status, Is.EqualTo(TurnoutCoordinatorStatus.Pending));
    }

    [Test]
    public async Task ReplyBeforeDeadline_Confirms_AndTimerLaterChangesAndPublishesNothing()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        fixture.Reply(499, true);
        await fixture.Runtime.WhenIdleAsync();
        var published = fixture.Snapshots.Count;
        var revision = fixture.Runtime.Current.Revision;

        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        fixture.Clock.FireDisposedTimers();
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.Snapshots, Has.Count.EqualTo(published));
        Assert.That(fixture.Runtime.Current.Revision, Is.EqualTo(revision));
    }

    [TestCase(true, TurnoutPosition.Straight, TestName = "{m}(same position)")]
    [TestCase(false, TurnoutPosition.DivergingLeft, TestName = "{m}(other position)")]
    public async Task ReplyAfterExpiry_ConfirmsTheReportedPosition(bool outputPosition, TurnoutPosition expected)
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));

        fixture.Reply(499, outputPosition);
        await fixture.Runtime.WhenIdleAsync();

        var state = fixture.Runtime.Current.Turnouts[fixture.TurnoutA];
        using var scope = Assert.EnterMultipleScope();
        Assert.That(state.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(state.ConfirmedPosition, Is.EqualTo(expected));
    }

    [Test]
    public async Task NotSwitchedReplyWhilePending_KeepsTheOriginalDeadline()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        fixture.EventBus.Publish(new TurnoutInfoChangedEvent(499, false, Guid.NewGuid(), IsSwitched: false));
        await fixture.Runtime.WhenIdleAsync();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Pending));

        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync();

        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
    }

    [Test]
    public async Task TwoPendingTurnouts_ExpireEachAtItsOwnDeadline()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.CommandAsync(fixture.TurnoutB);

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        await fixture.Runtime.WhenIdleAsync();
        var afterFirst = (fixture.LifecycleOf(fixture.TurnoutA), fixture.LifecycleOf(fixture.TurnoutB));
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterFirst, Is.EqualTo((TurnoutLifecycle.Failed, TurnoutLifecycle.Pending)));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutB), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(2));
    }

    [TestCase(true, TestName = "{m}(after confirmation)")]
    [TestCase(false, TestName = "{m}(after expiry)")]
    public async Task NewCommand_IsNotExpiredByTheOldTimer(bool confirmFirst)
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        if (confirmFirst)
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            fixture.Reply(499, true);
            await fixture.Runtime.WhenIdleAsync();
        }
        else
        {
            fixture.Clock.Advance(Deadline);
            await fixture.Runtime.WhenIdleAsync();
        }
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var timeoutsBefore = fixture.TimeoutSnapshots.Count;
        await fixture.CommandAsync(fixture.TurnoutA);

        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        fixture.Clock.FireDisposedTimers();
        await fixture.Runtime.WhenIdleAsync();
        var stillPending = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(stillPending, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(timeoutsBefore + 1));
    }

    [Test]
    public async Task SlowDispatch_DoesNotExpireWhileRequested_AndTheDeadlineStartsAfterDispatch()
    {
        await using var fixture = await CreateFixtureAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(100, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(async (int _, int _, bool _, bool _, CancellationToken token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            });
        var command = fixture.CommandAsync(fixture.TurnoutA);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        fixture.Clock.Advance(TimeSpan.FromSeconds(8));
        await fixture.Runtime.WhenIdleAsync();
        var whileRequested = fixture.LifecycleOf(fixture.TurnoutA);
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync();
        var justBefore = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(whileRequested, Is.EqualTo(TurnoutLifecycle.Requested));
        Assert.That(justBefore, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
    }

    [Test]
    public async Task DeferredReplyForPendingTurnout_StillConfirmsAfterItsDeadlinePassedDuringAnotherDispatch()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(101, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(async (int _, int _, bool _, bool _, CancellationToken token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            });
        var commandB = fixture.CommandAsync(fixture.TurnoutB);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Reply(499, true);
        await fixture.Runtime.WhenIdleAsync();

        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync();
        release.TrySetResult();
        await commandB.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Runtime.WhenIdleAsync();

        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Confirmed));
    }

    [TestCase(Interruption.ConnectionLost, TestName = "{m}(connection lost)")]
    [TestCase(Interruption.ProjectSwitch, TestName = "{m}(project switch)")]
    [TestCase(Interruption.Dispose, TestName = "{m}(dispose)")]
    public async Task LateTimerCallback_AfterInterruption_ChangesNothingAndLogsNoError(Interruption interruption)
    {
        var fixture = await CreateFixtureAsync();
        try
        {
            await fixture.CommandAsync(fixture.TurnoutA);
            switch (interruption)
            {
                case Interruption.ConnectionLost:
                    fixture.EventBus.Publish(new Z21ConnectionLostEvent());
                    await fixture.Runtime.WhenIdleAsync();
                    break;
                case Interruption.ProjectSwitch:
                    await fixture.Runtime.ActivateAsync(fixture.Definition);
                    break;
                default:
                    await fixture.Runtime.DisposeAsync();
                    break;
            }
            var published = fixture.Snapshots.Count;
            var revision = fixture.Runtime.Current.Revision;
            var armedAfterInterruption = fixture.Clock.ActiveTimerCount;

            fixture.Clock.Advance(TimeSpan.FromSeconds(30));
            fixture.Clock.FireDisposedTimers();
            if (interruption != Interruption.Dispose)
                await fixture.Runtime.WhenIdleAsync();

            using var scope = Assert.EnterMultipleScope();
            Assert.That(fixture.Snapshots, Has.Count.EqualTo(published));
            Assert.That(fixture.Runtime.Current.Revision, Is.EqualTo(revision));
            Assert.That(fixture.TimeoutSnapshots, Is.Empty);
            Assert.That(armedAfterInterruption, Is.Zero);
            Assert.That(fixture.Logger.ErrorsAndWarnings, Is.Empty);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Test]
    public async Task TimerFiringBeforeTheWallClockReachesTheDeadline_ReArmsInsteadOfForgettingTheCommand()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);
        fixture.Clock.Skew = TimeSpan.FromSeconds(-1);

        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync();
        var early = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(early, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Expiry_NeverSendsAnotherCommand()
    {
        await using var fixture = await CreateFixtureAsync();
        await fixture.CommandAsync(fixture.TurnoutA);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.Runtime.WhenIdleAsync();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        fixture.Z21.Verify(z21 => z21.SetTurnoutAsync(
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    public enum Interruption
    {
        ConnectionLost,
        ProjectSwitch,
        Dispose
    }

    private static async Task<Fixture> CreateFixtureAsync()
    {
        var turnoutA = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var turnoutB = Guid.Parse("20000000-0000-0000-0000-000000000002");
        var definition = new InterlockingDefinition
        {
            Turnouts =
            [
                CreateTurnout(turnoutA, "W1", 100, 500, withDivergingConfirmation: true),
                CreateTurnout(turnoutB, "W2", 101, 501, withDivergingConfirmation: false)
            ]
        };
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(item => item.IsConnected).Returns(true);
        z21.Setup(item => item.SetTurnoutAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var clock = new TimerProbeTimeProvider(new DateTimeOffset(2026, 7, 20, 10, 0, 0, TimeSpan.Zero));
        var logger = new CapturingLogger();
        var runtime = new InterlockingRuntimeService(z21.Object, eventBus, clock, logger);
        var fixture = new Fixture(runtime, eventBus, z21, clock, logger, definition, turnoutA, turnoutB);
        eventBus.Subscribe<InterlockingRuntimeSnapshotChangedEvent>(fixture.Snapshots.Add);
        await runtime.ActivateAsync(definition);
        return fixture;
    }

    private static TurnoutDefinition CreateTurnout(
        Guid id, string name, int decoderAddress, int feedbackAddress, bool withDivergingConfirmation)
    {
        var confirmations = new List<TurnoutConfirmationMapping>
        {
            new()
            {
                Position = TurnoutPosition.Straight,
                Conditions = [new TurnoutFeedbackCondition { FunctionAddress = feedbackAddress, OutputPosition = true }]
            }
        };
        if (withDivergingConfirmation)
            confirmations.Add(new TurnoutConfirmationMapping
            {
                Position = TurnoutPosition.DivergingLeft,
                Conditions = [new TurnoutFeedbackCondition { FunctionAddress = feedbackAddress, OutputPosition = false }]
            });
        return new TurnoutDefinition
        {
            Id = id,
            Name = name,
            DecoderAddress = decoderAddress,
            Commands =
            [
                new TurnoutCommandMapping
                {
                    Position = TurnoutPosition.Straight,
                    Commands = [new TurnoutAccessoryCommand { Output = 0 }]
                }
            ],
            Confirmations = confirmations
        };
    }

    private sealed class Fixture(
        InterlockingRuntimeService runtime,
        EventBus eventBus,
        Mock<IZ21> z21,
        TimerProbeTimeProvider clock,
        CapturingLogger logger,
        InterlockingDefinition definition,
        Guid turnoutA,
        Guid turnoutB) : IAsyncDisposable
    {
        public InterlockingRuntimeService Runtime { get; } = runtime;
        public EventBus EventBus { get; } = eventBus;
        public Mock<IZ21> Z21 { get; } = z21;
        public TimerProbeTimeProvider Clock { get; } = clock;
        public CapturingLogger Logger { get; } = logger;
        public InterlockingDefinition Definition { get; } = definition;
        public Guid TurnoutA { get; } = turnoutA;
        public Guid TurnoutB { get; } = turnoutB;

        public List<InterlockingRuntimeSnapshotChangedEvent> Snapshots { get; } = [];

        public List<InterlockingRuntimeSnapshotChangedEvent> TimeoutSnapshots =>
            Snapshots.Where(item => item.Code == "turnout.confirmation.timeout").ToList();

        public TurnoutLifecycle LifecycleOf(Guid turnoutId) => Runtime.Current.Turnouts[turnoutId].Lifecycle;

        public Task<TurnoutCoordinatorResult> CommandAsync(Guid turnoutId) =>
            Runtime.SetTurnoutAsync(turnoutId, TurnoutPosition.Straight, Guid.NewGuid());

        // The Z21 reports the zero-based address; the project configures it one-based.
        public void Reply(int zeroBasedAddress, bool outputPosition) =>
            EventBus.Publish(new TurnoutInfoChangedEvent(zeroBasedAddress, outputPosition, Guid.NewGuid()));

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

    }

    /// <summary>A fake clock that also records timers, so late callbacks of disposed timers can be replayed.</summary>
    private sealed class TimerProbeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly ManualTimeProvider _inner = new(start);
        private readonly List<ProbeTimer> _timers = [];

        /// <summary>Gets or sets how far the wall clock lags behind the timer clock.</summary>
        public TimeSpan Skew { get; set; }

        public int ActiveTimerCount => _inner.PendingTimerCount;

        public override DateTimeOffset GetUtcNow() => _inner.GetUtcNow() + Skew;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ProbeTimer(_inner.CreateTimer(callback, state, dueTime, period), callback, state);
            lock (_timers)
                _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan duration) => _inner.Advance(duration);

        /// <summary>Invokes the callback of every disposed timer once, like a timer that fired while being disposed.</summary>
        public void FireDisposedTimers()
        {
            ProbeTimer[] disposed;
            lock (_timers)
                disposed = _timers.Where(timer => timer.IsDisposed).ToArray();
            foreach (var timer in disposed)
                timer.FireLate();
        }

        private sealed class ProbeTimer(ITimer inner, TimerCallback callback, object? state) : ITimer
        {
            public bool IsDisposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

            public void FireLate() => callback(state);

            public void Dispose()
            {
                IsDisposed = true;
                inner.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class CapturingLogger : ILogger<InterlockingRuntimeService>
    {
        private readonly List<string> _entries = [];

        public IReadOnlyList<string> ErrorsAndWarnings
        {
            get
            {
                lock (_entries)
                    return _entries.ToList();
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Warning)
                return;
            lock (_entries)
                _entries.Add($"{logLevel}: {formatter(state, exception)}");
        }
    }
}
