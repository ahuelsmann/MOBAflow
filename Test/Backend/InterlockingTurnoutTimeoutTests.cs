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
internal static partial class InterlockingTurnoutTimeoutTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Test]
    public static async Task NoReply_FailsAtDeadlineAndPublishesOnce_ThenAcceptsNextCommand()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);

        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var justBefore = fixture.LifecycleOf(fixture.TurnoutA);
        var timeoutsJustBefore = fixture.TimeoutSnapshots.Count;

        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var next = await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(justBefore, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(timeoutsJustBefore, Is.Zero);
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(1));
        Assert.That(fixture.TimeoutSnapshots[0].Snapshot.Turnouts[fixture.TurnoutA].Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(next.Code, Is.Not.EqualTo("turnout.command.busy"));
        Assert.That(next.Status, Is.EqualTo(TurnoutCoordinatorStatus.Pending));
    }

    [Test]
    public static async Task ReplyBeforeDeadline_Confirms_AndTimerLaterChangesAndPublishesNothing()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        fixture.Reply(499, true);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var published = fixture.Snapshots.Count;
        var revision = fixture.Runtime.Current.Revision;

        fixture.Clock.Advance(TimeSpan.FromSeconds(10));
        fixture.Clock.FireDisposedTimers();
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.Snapshots, Has.Count.EqualTo(published));
        Assert.That(fixture.Runtime.Current.Revision, Is.EqualTo(revision));
    }

    [TestCase(true, TurnoutPosition.Straight, TestName = "{m}(same position)")]
    [TestCase(false, TurnoutPosition.DivergingLeft, TestName = "{m}(other position)")]
    public static async Task ReplyAfterExpiry_ConfirmsTheReportedPosition(bool outputPosition, TurnoutPosition expected)
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));

        fixture.Reply(499, outputPosition);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        var state = fixture.Runtime.Current.Turnouts[fixture.TurnoutA];
        using var scope = Assert.EnterMultipleScope();
        Assert.That(state.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(state.ConfirmedPosition, Is.EqualTo(expected));
    }

    [Test]
    public static async Task NotSwitchedReplyWhilePending_KeepsTheOriginalDeadline()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        fixture.EventBus.Publish(new TurnoutInfoChangedEvent(499, false, Guid.NewGuid(), IsSwitched: false));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Pending));

        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
    }

    [Test]
    public static async Task TwoPendingTurnouts_ExpireEachAtItsOwnDeadline()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.CommandAsync(fixture.TurnoutB).ConfigureAwait(false);

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var afterFirst = (fixture.LifecycleOf(fixture.TurnoutA), fixture.LifecycleOf(fixture.TurnoutB));
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterFirst, Is.EqualTo((TurnoutLifecycle.Failed, TurnoutLifecycle.Pending)));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutB), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(2));
    }

    [TestCase(true, TestName = "{m}(after confirmation)")]
    [TestCase(false, TestName = "{m}(after expiry)")]
    public static async Task NewCommand_IsNotExpiredByTheOldTimer(bool confirmFirst)
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        if (confirmFirst)
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(1));
            fixture.Reply(499, true);
            await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        }
        else
        {
            fixture.Clock.Advance(Deadline);
            await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        }
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var timeoutsBefore = fixture.TimeoutSnapshots.Count;
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);

        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        fixture.Clock.FireDisposedTimers();
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var stillPending = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(stillPending, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(timeoutsBefore + 1));
    }

    [Test]
    public static async Task SlowDispatch_DoesNotExpireWhileRequested_AndTheDeadlineStartsAfterDispatch()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(100, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(async (int _, int _, bool _, bool _, CancellationToken token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token).ConfigureAwait(false);
            });
        var command = fixture.CommandAsync(fixture.TurnoutA);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        fixture.Clock.Advance(TimeSpan.FromSeconds(8));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var whileRequested = fixture.LifecycleOf(fixture.TurnoutA);
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        fixture.Clock.Advance(Deadline - TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var justBefore = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(whileRequested, Is.EqualTo(TurnoutLifecycle.Requested));
        Assert.That(justBefore, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
    }

    [Test]
    public static async Task DeferredReplyForPendingTurnout_StillConfirmsAfterItsDeadlinePassedDuringAnotherDispatch()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(101, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(async (int _, int _, bool _, bool _, CancellationToken token) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token).ConfigureAwait(false);
            });
        var commandB = fixture.CommandAsync(fixture.TurnoutB);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        fixture.Reply(499, true);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var aWhileBIsDispatched = fixture.LifecycleOf(fixture.TurnoutA);
        var bWhileBIsDispatched = fixture.LifecycleOf(fixture.TurnoutB);
        var timeoutsWhileBIsDispatched = fixture.TimeoutSnapshots.Count;
        release.TrySetResult();
        var resultB = await commandB.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(aWhileBIsDispatched, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(bWhileBIsDispatched, Is.EqualTo(TurnoutLifecycle.Requested));
        Assert.That(timeoutsWhileBIsDispatched, Is.EqualTo(1));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(resultB.Status, Is.EqualTo(TurnoutCoordinatorStatus.Pending));
        Assert.That(resultB.State.Turnouts[fixture.TurnoutB].Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
    }

    [Test]
    public static async Task OldExpiryPass_DoesNotFailANewerCommandWhoseReplyIsAlreadyQueued()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.CommandAsync(fixture.TurnoutB).ConfigureAwait(false);
        await fixture.HoldReaderAsync().ConfigureAwait(false);

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        fixture.Reply(500, true);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        fixture.ReleaseReader();
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutB), Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(
            fixture.Snapshots.Any(item => item.Snapshot.Turnouts[fixture.TurnoutB].Lifecycle == TurnoutLifecycle.Failed),
            Is.False);
    }

    [Test]
    public static async Task ExpiryQueuedAheadOfACommandCompletion_KeepsResultEventAndSnapshotInAgreement()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Completes inline, so the dispatch finishes on the thread that releases it.
        var release = new TaskCompletionSource();
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(101, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                started.TrySetResult();
                return release.Task;
            });
        var commandB = fixture.CommandAsync(fixture.TurnoutB);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await fixture.HoldReaderAsync().ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(4));
        release.SetResult();
        fixture.Clock.Advance(Deadline);
        fixture.ReleaseReader();
        var resultB = await commandB.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var completion = fixture.Snapshots.Last(item => item.CorrelationId == resultB.CorrelationId);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(resultB.Status, Is.EqualTo(TurnoutCoordinatorStatus.Pending));
        Assert.That(resultB.Code, Is.EqualTo("turnout.command.pending"));
        Assert.That(resultB.State.Turnouts[fixture.TurnoutB].Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(completion.Code, Is.EqualTo(resultB.Code));
        Assert.That(completion.Snapshot.Turnouts[fixture.TurnoutB].Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
    }

    [Test]
    public static async Task DisconnectProcessedBeforeTheCompletion_ReturnsAndPublishesTheLiveState()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Completes inline: the effect is sent and the coordinator is Pending when this returns.
        var release = new TaskCompletionSource();
        fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(100, 0, true, false, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                started.TrySetResult();
                return release.Task;
            });
        var command = fixture.CommandAsync(fixture.TurnoutA);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await fixture.HoldReaderAsync().ConfigureAwait(false);
        fixture.EventBus.Publish(new Z21ConnectionLostEvent());
        release.SetResult();
        fixture.ReleaseReader();
        var result = await command.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var completion = fixture.Snapshots.Last(item => item.CorrelationId == result.CorrelationId);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(result.Status, Is.EqualTo(TurnoutCoordinatorStatus.Rejected));
        Assert.That(result.Code, Is.EqualTo("turnout.disconnected"));
        Assert.That(result.Message, Is.EqualTo("The connection was lost before the turnout confirmed the command."));
        Assert.That(result.State.Turnouts[fixture.TurnoutA].Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(completion.Code, Is.EqualTo(result.Code));
        Assert.That(completion.Snapshot.Turnouts[fixture.TurnoutA].Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
    }

    [Test]
    public static async Task WorkQueuedBeforeDispose_ChangesAndPublishesNothing()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        await fixture.HoldReaderAsync().ConfigureAwait(false);
        fixture.Clock.Advance(Deadline);
        var published = fixture.Snapshots.Count;

        var disposal = fixture.Runtime.DisposeAsync().AsTask();
        fixture.ReleaseReader();
        await disposal.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.Snapshots, Has.Count.EqualTo(published));
        Assert.That(fixture.TimeoutSnapshots, Is.Empty);
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.Logger.ErrorsAndWarnings, Is.Empty);
    }

    [Test]
    public static async Task ExpiryPass_CreatesOneTimerAtMost_AndRoundsARemainderUpToWholeMilliseconds()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.CommandAsync(fixture.TurnoutB).ConfigureAwait(false);
        var createdBefore = fixture.Clock.CreatedTimerCount;

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var createdByThePass = fixture.Clock.CreatedTimerCount - createdBefore;
        var dueAfterPass = fixture.Clock.LastDueTime;
        fixture.Clock.TimestampLag = TimeSpan.FromTicks(15_001);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(createdByThePass, Is.EqualTo(1));
        Assert.That(dueAfterPass, Is.EqualTo(TimeSpan.FromSeconds(2)));
        Assert.That(fixture.Clock.LastDueTime, Is.EqualTo(TimeSpan.FromMilliseconds(2)));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutB), Is.EqualTo(TurnoutLifecycle.Pending));
    }

    [TestCase(Interruption.ConnectionLost, TestName = "{m}(connection lost)")]
    [TestCase(Interruption.ProjectSwitch, TestName = "{m}(project switch)")]
    [TestCase(Interruption.Dispose, TestName = "{m}(dispose)")]
    public static async Task LateTimerCallback_AfterInterruption_ChangesNothingAndLogsNoError(Interruption interruption)
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        try
        {
            await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
            switch (interruption)
            {
                case Interruption.ConnectionLost:
                    fixture.EventBus.Publish(new Z21ConnectionLostEvent());
                    await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
                    break;
                case Interruption.ProjectSwitch:
                    await fixture.Runtime.ActivateAsync(fixture.Definition).ConfigureAwait(false);
                    break;
                default:
                    await fixture.Runtime.DisposeAsync().ConfigureAwait(false);
                    break;
            }
            var published = fixture.Snapshots.Count;
            var revision = fixture.Runtime.Current.Revision;
            var armedAfterInterruption = fixture.Clock.ActiveTimerCount;

            fixture.Clock.Advance(TimeSpan.FromSeconds(30));
            fixture.Clock.FireDisposedTimers();
            if (interruption != Interruption.Dispose)
                await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

            using var scope = Assert.EnterMultipleScope();
            Assert.That(fixture.Snapshots, Has.Count.EqualTo(published));
            Assert.That(fixture.Runtime.Current.Revision, Is.EqualTo(revision));
            Assert.That(fixture.TimeoutSnapshots, Is.Empty);
            Assert.That(armedAfterInterruption, Is.Zero);
            Assert.That(fixture.Logger.ErrorsAndWarnings, Is.Empty);
        }
        finally
        {
            await fixture.DisposeAsync().ConfigureAwait(false);
        }
    }

    [TestCase(0, TestName = "{m}(last jump +1 h)")]
    [TestCase(1, TestName = "{m}(last jump -1 h)")]
    [TestCase(2, TestName = "{m}(last jump -60 days)")]
    public static async Task WallClockJumps_DoNotChangeAnyDeadlineOrBlockFeedback(int rotation)
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.CommandAsync(fixture.TurnoutB).ConfigureAwait(false);

        var observed = new List<int>();
        var jumps = new[] { TimeSpan.FromHours(-1), TimeSpan.FromDays(-60), TimeSpan.FromHours(1) };
        foreach (var jump in jumps.Skip(rotation).Concat(jumps.Take(rotation)))
        {
            fixture.Clock.Skew = jump;
            fixture.Feedback(10, observed.Count % 2 == 0);
            await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
            observed.Add(fixture.Snapshots.Count(item => item.Code == "block.observed"));
        }
        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var afterFirstDeadline = (fixture.LifecycleOf(fixture.TurnoutA), fixture.LifecycleOf(fixture.TurnoutB));
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(observed, Is.EqualTo(Enumerable.Range(1, 3)));
        Assert.That(afterFirstDeadline, Is.EqualTo((TurnoutLifecycle.Failed, TurnoutLifecycle.Pending)));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutB), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(2));
        Assert.That(fixture.Logger.ErrorsAndWarnings, Is.Empty);
    }

    [Test]
    public static async Task TimerFiringBeforeTheDeadlineIsReached_ReArmsInsteadOfForgettingTheCommand()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);
        fixture.Clock.TimestampLag = TimeSpan.FromSeconds(1);

        fixture.Clock.Advance(Deadline);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var early = fixture.LifecycleOf(fixture.TurnoutA);
        fixture.Clock.Advance(TimeSpan.FromSeconds(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(early, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.TimeoutSnapshots, Has.Count.EqualTo(1));
    }

    [Test]
    public static async Task Expiry_NeverSendsAnotherCommand()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(fixture.TurnoutA).ConfigureAwait(false);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.LifecycleOf(fixture.TurnoutA), Is.EqualTo(TurnoutLifecycle.Failed));
        fixture.Z21.Verify(z21 => z21.SetTurnoutAsync(
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    internal enum Interruption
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
            ],
            Blocks =
            [
                new BlockDefinition
                {
                    Id = Guid.Parse("20000000-0000-0000-0000-000000000003"),
                    Name = "B1",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 10, Role = BlockFeedbackRole.Clear },
                        new BlockFeedbackInput { InPort = 11, Role = BlockFeedbackRole.Occupied }
                    ]
                }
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
        var fixture = new Fixture(eventBus, z21, clock, logger, definition, turnoutA, turnoutB);
        eventBus.Subscribe<InterlockingRuntimeSnapshotChangedEvent>(fixture.Snapshots.Add);
        z21.Setup(item => item.GetStatusAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            fixture.ReaderEntered.TrySetResult();
            return fixture.StatusGate.Task;
        });
        await fixture.Runtime.ActivateAsync(definition).ConfigureAwait(false);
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

    private sealed partial class Fixture(
        EventBus eventBus,
        Mock<IZ21> z21,
        TimerProbeTimeProvider clock,
        CapturingLogger logger,
        InterlockingDefinition definition,
        Guid turnoutA,
        Guid turnoutB) : IAsyncDisposable
    {
        public InterlockingRuntimeService Runtime { get; } = new(z21.Object, eventBus, clock, logger);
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

        public TaskCompletionSource StatusGate { get; private set; } = CompletedGate();

        public TaskCompletionSource ReaderEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Feedback(int inPort, bool active) =>
            EventBus.Publish(new FeedbackStateChangedEvent(inPort, active, Guid.NewGuid()));

        /// <summary>Blocks the single queue reader inside a synchronization query that ignores cancellation.</summary>
        public async Task HoldReaderAsync()
        {
            StatusGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ReaderEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventBus.Publish(new Z21ConnectionEstablishedEvent());
            await ReaderEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        public void ReleaseReader() => StatusGate.TrySetResult();

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        private static TaskCompletionSource CompletedGate()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.SetResult();
            return gate;
        }
    }

    /// <summary>A fake clock that also records timers, so late callbacks of disposed timers can be replayed.</summary>
    private sealed partial class TimerProbeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly ManualTimeProvider _inner = new(start);
        private readonly List<ProbeTimer> _timers = [];

        /// <summary>Gets or sets how far the wall clock lags behind the timer clock.</summary>
        public TimeSpan Skew { get; set; }

        /// <summary>Gets or sets how far the monotonic timestamp lags behind the timer clock.</summary>
        public TimeSpan TimestampLag { get; set; }

        public int CreatedTimerCount
        {
            get
            {
                lock (_timers)
                    return _timers.Count;
            }
        }

        public TimeSpan LastDueTime { get; private set; }

        public override long TimestampFrequency => _inner.TimestampFrequency;

        public override long GetTimestamp() => _inner.GetTimestamp() - TimestampLag.Ticks;

        public int ActiveTimerCount => _inner.PendingTimerCount;

        public override DateTimeOffset GetUtcNow() => _inner.GetUtcNow() + Skew;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            LastDueTime = dueTime;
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

        private sealed partial class ProbeTimer(ITimer inner, TimerCallback callback, object? state) : ITimer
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

    private sealed partial class CapturingLogger : ILogger<InterlockingRuntimeService>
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
