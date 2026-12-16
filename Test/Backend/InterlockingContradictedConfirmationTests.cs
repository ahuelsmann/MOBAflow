// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using global::Moba.Backend.Events;
using global::Moba.Backend.Interface;
using global::Moba.Backend.Service.Interlocking;
using global::Moba.Common.Events;
using global::Moba.Domain;
using global::Moba.Test.Helpers;

using Microsoft.Extensions.Logging.Abstractions;

using Moq;

/// <summary>
/// A confirmed turnout whose feedback is contradicted must not keep showing the old position, and feedback that was
/// received in time must survive the expiry of a command (#591). Replies and the deadline run through the operational
/// runtime service on a fake clock; nothing sleeps and no real Z21 exists.
/// </summary>
[TestFixture]
internal static class InterlockingContradictedConfirmationTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Test]
    public static async Task ContradictedConfirmation_BecomesUnknown_AndTheNextMatchingCombinationConfirmsAgain()
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);

        await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        var afterContradiction = fixture.StateOf(turnout);
        await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        var afterMatch = fixture.StateOf(turnout);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterContradiction.Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(afterContradiction.ConfirmedPosition, Is.Null);
        Assert.That(afterMatch.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(afterMatch.ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingRight));
        fixture.AssertCommandsSent(1);
    }

    [TestCase(true, TestName = "{m}(10 first)")]
    [TestCase(false, TestName = "{m}(11 first)")]
    public static async Task ThreeWayTurnoutMoving_IsUnknownInBetween_AndNeverShowsAFalsePosition(bool firstAddressFirst)
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);

        // From (10=1, 11=0) to (10=0, 11=1): the two replies of the decoder arrive one after the other.
        if (firstAddressFirst)
            await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        else
            await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        var inBetween = fixture.StateOf(turnout);
        if (firstAddressFirst)
            await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        else
            await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        var arrived = fixture.StateOf(turnout);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(inBetween.Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(inBetween.ConfirmedPosition, Is.Null);
        Assert.That(arrived.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(arrived.ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingRight));
        fixture.AssertCommandsSent(1);
    }

    [Test]
    public static async Task TwoWayTurnoutOnOneAddress_ChangesDirectlyFromOneConfirmedPositionToTheOther()
    {
        var turnout = TwoWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(turnout, TurnoutPosition.Straight).ConfigureAwait(false);
        await fixture.ReplyAsync(10, true).ConfigureAwait(false);
        Assert.That(fixture.StateOf(turnout).ConfirmedPosition, Is.EqualTo(TurnoutPosition.Straight));
        var snapshotsBefore = fixture.Snapshots.Count;

        await fixture.ReplyAsync(10, false).ConfigureAwait(false);

        var state = fixture.StateOf(turnout);
        using var scope = Assert.EnterMultipleScope();
        Assert.That(state.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(state.ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
        Assert.That(
            fixture.Snapshots.Skip(snapshotsBefore).Select(item => item.Snapshot.Turnouts[turnout.Id].Lifecycle),
            Has.None.EqualTo(TurnoutLifecycle.Unknown));
        fixture.AssertCommandsSent(1);
    }

    [Test]
    public static async Task OnlyAnAddressOutsideTheConfirmedMapping_KeepsTheTurnoutConfirmed()
    {
        // B confirms Straight on 10 alone; its other position needs 10=0 and 12=1. A shares address 10.
        var a = Turnout(100, Map(TurnoutPosition.Straight, (10, true)));
        var b = Turnout(101, Map(TurnoutPosition.Straight, (10, true)), Map(TurnoutPosition.DivergingLeft, (10, false), (12, true)));
        var fixture = await CreateFixtureAsync(a, b).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ReplyAsync(10, true).ConfigureAwait(false);
        Assert.That(fixture.StateOf(b).ConfirmedPosition, Is.EqualTo(TurnoutPosition.Straight));
        // The request of A clears the shared address; B keeps its confirmation but has no feedback on it any more.
        await fixture.CommandAsync(a, TurnoutPosition.Straight).ConfigureAwait(false);

        await fixture.ReplyAsync(12, false).ConfigureAwait(false);

        var state = fixture.StateOf(b);
        using var scope = Assert.EnterMultipleScope();
        Assert.That(state.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(state.ConfirmedPosition, Is.EqualTo(TurnoutPosition.Straight));
        Assert.That(fixture.StateOf(a).Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        fixture.AssertCommandsSent(1);
    }

    [TestCase(false, TestName = "{m}(pending)")]
    [TestCase(true, TestName = "{m}(requested)")]
    public static async Task ContradictingFeedbackWhileRequestedOrPending_KeepsTheCommandAndItsDeadline(bool whileRequested)
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (whileRequested)
        {
            fixture.Z21.Setup(z21 => z21.SetTurnoutAsync(
                    It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    started.TrySetResult();
                    return release.Task;
                });
        }

        var command = fixture.CommandAsync(turnout, TurnoutPosition.DivergingRight);
        if (whileRequested)
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        else
            await command.ConfigureAwait(false);
        // 11=0 contradicts the requested position (DivergingRight needs 11=1) and the position confirmed before.
        await fixture.ReplyAsync(11, false).ConfigureAwait(false);
        var duringCommand = fixture.StateOf(turnout);
        release.TrySetResult();
        var result = await command.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        await fixture.AdvanceAsync(Deadline - TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);
        var justBefore = fixture.StateOf(turnout);
        await fixture.AdvanceAsync(TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(duringCommand.Lifecycle, Is.EqualTo(whileRequested ? TurnoutLifecycle.Requested : TurnoutLifecycle.Pending));
        Assert.That(duringCommand.RequestedPosition, Is.EqualTo(TurnoutPosition.DivergingRight));
        Assert.That(result.State.Turnouts[turnout.Id].Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(justBefore.Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        fixture.AssertCommandsSent(2);
    }

    [Test]
    public static async Task ContradictingFeedbackAfterFailed_StaysFailedUntilAMappingMatches()
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(turnout, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
        await fixture.AdvanceAsync(Deadline).ConfigureAwait(false);
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));

        await fixture.ReplyAsync(10, true).ConfigureAwait(false);
        await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        var whileContradicting = fixture.StateOf(turnout);
        await fixture.ReplyAsync(11, false).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(whileContradicting.Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.StateOf(turnout).ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
        fixture.AssertCommandsSent(1);
    }

    [Test]
    public static async Task FirstReplyBeforeTheDeadlineAndSecondAfterIt_FailsThenConfirms()
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(turnout, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        await fixture.ReplyAsync(10, true).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        var afterDeadline = fixture.StateOf(turnout);

        await fixture.ReplyAsync(11, false).ConfigureAwait(false);

        var state = fixture.StateOf(turnout);
        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterDeadline.Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(state.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(state.ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
        fixture.AssertCommandsSent(1);
    }

    [Test]
    public static async Task ExpiryOfOneTurnout_KeepsThePartialFeedbackOfAnotherTurnoutOnTheSameAddress()
    {
        var a = ThreeWay(100);
        var b = Turnout(101, Map(TurnoutPosition.Straight, (11, true), (12, true)));
        var fixture = await CreateFixtureAsync(a, b).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(a, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        await fixture.CommandAsync(b, TurnoutPosition.Straight).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        var afterExpiryOfA = (fixture.StateOf(a).Lifecycle, fixture.StateOf(b).Lifecycle);

        await fixture.ReplyAsync(12, true).ConfigureAwait(false);
        var afterSecondReply = fixture.StateOf(b);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterExpiryOfA, Is.EqualTo((TurnoutLifecycle.Failed, TurnoutLifecycle.Pending)));
        Assert.That(afterSecondReply.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.StateOf(b).Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.Snapshots.Count(item => item.Code == "turnout.confirmation.timeout"), Is.EqualTo(1));
        fixture.AssertCommandsSent(2);
    }

    [TestCase(true, TestName = "{m}(after expiry)")]
    [TestCase(false, TestName = "{m}(after a contradicted confirmation)")]
    public static async Task NewCommand_IsNeverConfirmedByFeedbackFromBeforeTheCommand(bool afterExpiry)
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        if (afterExpiry)
        {
            await fixture.CommandAsync(turnout, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
            await fixture.AdvanceAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            await fixture.ReplyAsync(10, true).ConfigureAwait(false);
            await fixture.AdvanceAsync(Deadline).ConfigureAwait(false);
            Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        }
        else
        {
            await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);
            await fixture.ReplyAsync(11, true).ConfigureAwait(false);
            Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        }

        // 10=1 was received before this command; only 11=0 is new, so the command must stay unconfirmed.
        await fixture.CommandAsync(turnout, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
        await fixture.ReplyAsync(11, false).ConfigureAwait(false);
        var withOldFeedbackOnly = fixture.StateOf(turnout);
        await fixture.ReplyAsync(10, true).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(withOldFeedbackOnly.Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(fixture.StateOf(turnout).ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
        fixture.AssertCommandsSent(2);
    }

    [Test]
    public static async Task NotSwitchedReplyAfterAContradiction_FollowsTheRulesOfTheWithdrawnFeedback()
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);
        await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));

        await fixture.NotSwitchedAsync(11).ConfigureAwait(false);
        var afterWithdrawal = fixture.StateOf(turnout);
        await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        var withoutTheWithdrawnAddress = fixture.StateOf(turnout);
        await fixture.ReplyAsync(11, true).ConfigureAwait(false);
        var confirmed = fixture.StateOf(turnout);
        await fixture.NotSwitchedAsync(10).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterWithdrawal.Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(withoutTheWithdrawnAddress.Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(confirmed.Lifecycle, Is.EqualTo(TurnoutLifecycle.Confirmed));
        Assert.That(confirmed.ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingRight));
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        fixture.AssertCommandsSent(1);
    }

    [Test]
    public static async Task ConnectionLostAfterAContradiction_ClearsTheFeedbackToo()
    {
        var turnout = ThreeWay(100);
        var fixture = await CreateFixtureAsync(turnout).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ConfirmLeftAsync(turnout).ConfigureAwait(false);
        await fixture.ReplyAsync(11, true).ConfigureAwait(false);

        fixture.EventBus.Publish(new Z21ConnectionLostEvent());
        await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
        var afterLoss = fixture.StateOf(turnout);
        // 11=1 is gone with the connection; 10=0 alone matches nothing.
        await fixture.ReplyAsync(10, false).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterLoss.Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(fixture.StateOf(turnout).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(fixture.StateOf(turnout).ConfirmedPosition, Is.Null);
        fixture.AssertCommandsSent(1);
    }

    /// <summary>Id pairs from a fixed seed, so that both turnout orders of the coordinator (which follow the ids) occur.</summary>
    private static IEnumerable<TestCaseData> IdPairs()
    {
        var random = new Seeded(591);
        for (var index = 1; index <= 16; index++)
        {
            var first = new byte[16];
            var second = new byte[16];
            random.NextBytes(first);
            random.NextBytes(second);
            yield return new TestCaseData(new Guid(first), new Guid(second)).SetArgDisplayNames($"pair {index}");
        }
    }

    [TestCaseSource(nameof(IdPairs))]
    public static async Task ReportForAnotherPositionOfAPendingTurnout_StillContradictsAConfirmedTurnoutOnTheSameAddress(Guid idA, Guid idB)
    {
        // A is pending for Straight; 10=0 only matches its other position. B confirmed Straight on 10 and 12.
        var a = TurnoutWithId(idA, 100, Map(TurnoutPosition.Straight, (10, true)), Map(TurnoutPosition.DivergingLeft, (10, false)));
        var b = TurnoutWithId(idB, 101, Map(TurnoutPosition.Straight, (10, true), (12, true)), Map(TurnoutPosition.DivergingLeft, (10, false), (12, false)));
        var fixture = await CreateFixtureAsync(a, b).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ReplyAsync(12, true).ConfigureAwait(false);
        await fixture.ReplyAsync(10, true).ConfigureAwait(false);
        Assert.That(fixture.StateOf(b).ConfirmedPosition, Is.EqualTo(TurnoutPosition.Straight));
        await fixture.CommandAsync(a, TurnoutPosition.Straight).ConfigureAwait(false);
        Assert.That(fixture.StateOf(a).Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));

        await fixture.ReplyAsync(10, false).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.StateOf(b).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        Assert.That(fixture.StateOf(a).Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(fixture.StateOf(a).RequestedPosition, Is.EqualTo(TurnoutPosition.Straight));
        fixture.AssertCommandsSent(1);
    }

    [TestCase(true, TestName = "{m}(own report confirms)")]
    [TestCase(false, TestName = "{m}(deadline unchanged)")]
    public static async Task PendingTurnoutAfterAReportForAnotherPosition_KeepsItsCommandAndDeadline(bool ownReportConfirms)
    {
        var a = Turnout(100, Map(TurnoutPosition.Straight, (10, true), (13, true)), Map(TurnoutPosition.DivergingLeft, (10, false)));
        var fixture = await CreateFixtureAsync(a).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.CommandAsync(a, TurnoutPosition.Straight).ConfigureAwait(false);
        await fixture.AdvanceAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        var afterOtherPosition = fixture.StateOf(a);
        if (ownReportConfirms)
        {
            await fixture.ReplyAsync(10, true).ConfigureAwait(false);
            await fixture.ReplyAsync(13, true).ConfigureAwait(false);
        }
        else
        {
            await fixture.AdvanceAsync(Deadline - TimeSpan.FromSeconds(2) - TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);
        }
        var before = fixture.StateOf(a);
        await fixture.AdvanceAsync(TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterOtherPosition.Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        Assert.That(
            fixture.StateOf(a).Lifecycle,
            Is.EqualTo(ownReportConfirms ? TurnoutLifecycle.Confirmed : TurnoutLifecycle.Failed));
        if (!ownReportConfirms)
            Assert.That(before.Lifecycle, Is.EqualTo(TurnoutLifecycle.Pending));
        fixture.AssertCommandsSent(1);
    }

    [TestCaseSource(nameof(IdPairs))]
    public static async Task AmbiguousReportForOneTurnout_StillContradictsAConfirmedTurnoutOnTheSameAddress(Guid idA, Guid idB)
    {
        // 10=1 with 11=0 matches both positions of A (an overlapping definition the validator accepts).
        var a = TurnoutWithId(idA, 100, Map(TurnoutPosition.Straight, (10, true)), Map(TurnoutPosition.DivergingLeft, (10, true), (11, false)));
        var b = TurnoutWithId(idB, 101, Map(TurnoutPosition.Straight, (10, true), (12, true)), Map(TurnoutPosition.DivergingLeft, (10, false), (12, false)));
        var fixture = await CreateFixtureAsync(a, b).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        await fixture.ReplyAsync(11, false).ConfigureAwait(false);
        await fixture.ReplyAsync(12, false).ConfigureAwait(false);
        await fixture.ReplyAsync(10, false).ConfigureAwait(false);
        Assert.That(fixture.StateOf(b).ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));

        await fixture.ReplyAsync(10, true).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.StateOf(a).Lifecycle, Is.EqualTo(TurnoutLifecycle.Failed));
        Assert.That(fixture.StateOf(b).Lifecycle, Is.EqualTo(TurnoutLifecycle.Unknown));
        fixture.AssertCommandsSent(0);
    }

    [TestCase(1, TestName = "{m}(seed 1)")]
    [TestCase(2, TestName = "{m}(seed 2)")]
    [TestCase(3, TestName = "{m}(seed 3)")]
    [TestCase(4, TestName = "{m}(seed 4)")]
    [TestCase(5, TestName = "{m}(seed 5)")]
    [TestCase(6, TestName = "{m}(seed 6)")]
    [TestCase(7, TestName = "{m}(seed 7)")]
    [TestCase(8, TestName = "{m}(seed 8)")]
    [TestCase(9, TestName = "{m}(seed 9)")]
    [TestCase(10, TestName = "{m}(seed 10)")]
    [TestCase(11, TestName = "{m}(seed 11)")]
    [TestCase(12, TestName = "{m}(seed 12)")]
    public static async Task RandomSequences_NeverLeaveAConfirmedPositionThatContradictsTheLatestReports(int seed)
    {
        var random = new Seeded(seed);
        var turnouts = new[]
        {
            TurnoutWithId(RandomId(random), 100, Map(TurnoutPosition.Straight, (10, true), (11, false)), Map(TurnoutPosition.DivergingLeft, (10, false), (11, true))),
            TurnoutWithId(RandomId(random), 101, Map(TurnoutPosition.Straight, (10, true)), Map(TurnoutPosition.DivergingLeft, (10, false))),
            TurnoutWithId(RandomId(random), 102, Map(TurnoutPosition.Straight, (11, true), (12, true)), Map(TurnoutPosition.DivergingRight, (11, false), (12, false))),
            TurnoutWithId(RandomId(random), 103, Map(TurnoutPosition.Straight, (12, true)), Map(TurnoutPosition.DivergingLeft, (12, true), (13, false)))
        };
        var fixture = await CreateFixtureAsync(turnouts).ConfigureAwait(false);
        await using var fixtureLifetime = fixture.ConfigureAwait(false);
        // The reports received since the last command on the turnout, withdrawal or connection loss.
        var known = new Dictionary<int, bool>();
        var addresses = new[] { 10, 11, 12, 13 };
        var positions = new[] { TurnoutPosition.Straight, TurnoutPosition.DivergingLeft, TurnoutPosition.DivergingRight };

        for (var step = 0; step < 250; step++)
        {
            var turnout = turnouts[random.Next(turnouts.Length)];
            switch (random.Next(10))
            {
                case < 5:
                    var address = addresses[random.Next(addresses.Length)];
                    var value = random.Next(2) == 0;
                    known[address] = value;
                    await fixture.ReplyAsync(address, value).ConfigureAwait(false);
                    break;
                case 5:
                    var withdrawn = addresses[random.Next(addresses.Length)];
                    known.Remove(withdrawn);
                    await fixture.NotSwitchedAsync(withdrawn).ConfigureAwait(false);
                    break;
                case < 8:
                    foreach (var condition in turnout.Confirmations.SelectMany(mapping => mapping.Conditions))
                        known.Remove(condition.FunctionAddress);
                    await fixture.CommandAsync(turnout, positions[random.Next(positions.Length)]).ConfigureAwait(false);
                    break;
                case 8:
                    await fixture.AdvanceAsync(TimeSpan.FromMilliseconds(random.Next(1, 3000))).ConfigureAwait(false);
                    break;
                default:
                    known.Clear();
                    fixture.EventBus.Publish(new Z21ConnectionLostEvent());
                    await fixture.Runtime.WhenIdleAsync().ConfigureAwait(false);
                    break;
            }

            foreach (var item in turnouts)
            {
                var state = fixture.StateOf(item);
                if (state.Lifecycle != TurnoutLifecycle.Confirmed)
                    continue;
                var contradicted = item.Confirmations
                    .Single(mapping => mapping.Position == state.ConfirmedPosition)
                    .Conditions
                    .Where(condition => known.TryGetValue(condition.FunctionAddress, out var reported)
                                        && reported != condition.OutputPosition)
                    .ToArray();
                Assert.That(contradicted, Is.Empty, $"seed {seed}, step {step}: {item.Name} is confirmed as {state.ConfirmedPosition}.");
            }
        }
    }

    private static Guid RandomId(Seeded random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    /// <summary>A tiny deterministic generator (xorshift), so that a seed always plays the same sequence.</summary>
    private sealed class Seeded(int seed)
    {
        private ulong _state = ((ulong)(uint)seed + 1) * 0x9E3779B97F4A7C15UL;

        public int Next(int maxExclusive) => Next(0, maxExclusive);

        public int Next(int minInclusive, int maxExclusive) =>
            minInclusive + (int)(NextValue() % (ulong)(maxExclusive - minInclusive));

        public void NextBytes(byte[] buffer)
        {
            for (var index = 0; index < buffer.Length; index++)
                buffer[index] = (byte)(NextValue() >> 24);
        }

        private ulong NextValue()
        {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return _state;
        }
    }

    private static TurnoutConfirmationMapping Map(TurnoutPosition position, params (int Address, bool Output)[] conditions) => new()
    {
        Position = position,
        Conditions = [.. conditions.Select(condition => new TurnoutFeedbackCondition
        {
            FunctionAddress = condition.Address,
            OutputPosition = condition.Output
        })]
    };

    private static TurnoutDefinition Turnout(int decoderAddress, params TurnoutConfirmationMapping[] confirmations) =>
        TurnoutWithId(Guid.NewGuid(), decoderAddress, confirmations);

    private static TurnoutDefinition TurnoutWithId(Guid id, int decoderAddress, params TurnoutConfirmationMapping[] confirmations) => new()
    {
        Id = id,
        Name = $"W{decoderAddress}",
        DecoderAddress = decoderAddress,
        Commands =
        [
            new TurnoutCommandMapping { Position = TurnoutPosition.Straight, Commands = [new TurnoutAccessoryCommand { Output = 0 }] },
            new TurnoutCommandMapping { Position = TurnoutPosition.DivergingLeft, Commands = [new TurnoutAccessoryCommand { Output = 1 }] },
            new TurnoutCommandMapping { Position = TurnoutPosition.DivergingRight, Commands = [new TurnoutAccessoryCommand { Output = 1 }] }
        ],
        Confirmations = [.. confirmations]
    };

    /// <summary>Three positions on two addresses: left is (10=1, 11=0), right is (10=0, 11=1).</summary>
    private static TurnoutDefinition ThreeWay(int decoderAddress) => Turnout(
        decoderAddress,
        Map(TurnoutPosition.DivergingLeft, (10, true), (11, false)),
        Map(TurnoutPosition.DivergingRight, (10, false), (11, true)));

    private static TurnoutDefinition TwoWay(int decoderAddress) => Turnout(
        decoderAddress,
        Map(TurnoutPosition.Straight, (10, true)),
        Map(TurnoutPosition.DivergingLeft, (10, false)));

    private static async Task<Fixture> CreateFixtureAsync(params TurnoutDefinition[] turnouts)
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(item => item.IsConnected).Returns(true);
        z21.Setup(item => item.SetTurnoutAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 7, 20, 10, 0, 0, TimeSpan.Zero));
        var fixture = new Fixture(eventBus, z21, clock);
        eventBus.Subscribe<InterlockingRuntimeSnapshotChangedEvent>(fixture.Snapshots.Add);
        await fixture.Runtime.ActivateAsync(new InterlockingDefinition { Turnouts = [.. turnouts] }).ConfigureAwait(false);
        return fixture;
    }

    private sealed class Fixture(EventBus eventBus, Mock<IZ21> z21, ManualTimeProvider clock) : IAsyncDisposable
    {
        public InterlockingRuntimeService Runtime { get; } =
            new(z21.Object, eventBus, clock, NullLogger<InterlockingRuntimeService>.Instance);

        public EventBus EventBus { get; } = eventBus;

        public Mock<IZ21> Z21 { get; } = z21;

        public List<InterlockingRuntimeSnapshotChangedEvent> Snapshots { get; } = [];

        public TurnoutRuntimeState StateOf(TurnoutDefinition turnout) => Runtime.Current.Turnouts[turnout.Id];

        public Task<TurnoutCoordinatorResult> CommandAsync(TurnoutDefinition turnout, TurnoutPosition position) =>
            Runtime.SetTurnoutAsync(turnout.Id, position, Guid.NewGuid());

        /// <summary>Commands the left position and answers with its two feedback values.</summary>
        public async Task ConfirmLeftAsync(TurnoutDefinition turnout)
        {
            await CommandAsync(turnout, TurnoutPosition.DivergingLeft).ConfigureAwait(false);
            await ReplyAsync(10, true).ConfigureAwait(false);
            await ReplyAsync(11, false).ConfigureAwait(false);
            Assert.That(StateOf(turnout).ConfirmedPosition, Is.EqualTo(TurnoutPosition.DivergingLeft));
        }

        // The Z21 reports the zero-based address; the project configures it one-based.
        public async Task ReplyAsync(int address, bool outputPosition)
        {
            EventBus.Publish(new TurnoutInfoChangedEvent(address - 1, outputPosition, Guid.NewGuid()));
            await Runtime.WhenIdleAsync().ConfigureAwait(false);
        }

        public async Task NotSwitchedAsync(int address)
        {
            EventBus.Publish(new TurnoutInfoChangedEvent(address - 1, false, Guid.NewGuid(), IsSwitched: false));
            await Runtime.WhenIdleAsync().ConfigureAwait(false);
        }

        public async Task AdvanceAsync(TimeSpan duration)
        {
            clock.Advance(duration);
            await Runtime.WhenIdleAsync().ConfigureAwait(false);
        }

        /// <summary>No reply, expiry or contradiction ever sends a command of its own.</summary>
        public void AssertCommandsSent(int expected) =>
            Z21.Verify(item => item.SetTurnoutAsync(
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Exactly(expected));

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}
