// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Test.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Events;
using Moba.Backend.Interface;
using Moba.Backend.Service.Interlocking;
using Moba.Common.Events;
using Moba.Domain;
using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;
using Moba.SharedUI.Desktop.ViewModel;
using Moq;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

[TestFixture]
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names use the repository's Method_State_Result convention.")]
internal static partial class InterlockingControlViewModelTests
{
    [Test]
    public static void RuntimeSnapshotChanged_TwoPageViewModels_ProjectSameRevisionAndTurnoutState()
    {
        // Arrange
        var fixture = CreateFixture();
        var trackPage = fixture.CreateViewModel();
        var signalBoxPage = fixture.CreateViewModel();
        trackPage.StartObserving();
        signalBoxPage.StartObserving();
        var correlationId = Guid.NewGuid();
        var projected = fixture.InitialState with
        {
            Revision = 1,
            Turnouts = new Dictionary<Guid, TurnoutRuntimeState>
            {
                [fixture.Turnout.Id] = new(fixture.Turnout.Id, TurnoutLifecycle.Pending, TurnoutPosition.DivergingLeft, null)
            }
        };

        // Act
        fixture.EventBus.Publish(new InterlockingRuntimeSnapshotChangedEvent(
            projected,
            true,
            correlationId,
            "turnout.command.pending"));

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(trackPage.Revision, Is.EqualTo(projected.Revision));
            Assert.That(signalBoxPage.Revision, Is.EqualTo(projected.Revision));
            Assert.That(trackPage.Turnouts.Single().State, Is.EqualTo("Pending"));
            Assert.That(signalBoxPage.Turnouts.Single().State, Is.EqualTo("Pending"));
            Assert.That(trackPage.Turnouts.Single().Detail, Does.Contain("DivergingLeft"));
            Assert.That(signalBoxPage.Turnouts.Single().Detail, Does.Contain("DivergingLeft"));
        }
    }

    [Test]
    public static void RepresentationSelection_PhysicalAndLogicalBindingsResolveSameOperationalTurnout()
    {
        // Arrange
        var fixture = CreateFixture();
        var trackPage = fixture.CreateViewModel();
        var signalBoxPage = fixture.CreateViewModel();

        // Act
        trackPage.SelectTrackRepresentation(fixture.TrackSegmentId);
        signalBoxPage.SelectSignalBoxRepresentation(fixture.SignalBoxElementId);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(trackPage.SelectedTurnout?.Id, Is.EqualTo(fixture.Turnout.Id));
            Assert.That(signalBoxPage.SelectedTurnout?.Id, Is.EqualTo(fixture.Turnout.Id));
            Assert.That(trackPage.GetTrackVisualState(fixture.TrackSegmentId)?.AccessibleState, Does.Contain(fixture.Turnout.Name));
            Assert.That(signalBoxPage.GetSignalBoxVisualState(fixture.SignalBoxElementId)?.AccessibleState, Does.Contain(fixture.Turnout.Name));
        }
    }

    [Test]
    public static void RepresentationSelection_UnboundElement_ClearsStaleOperationalCommands()
    {
        // Arrange
        var fixture = CreateFixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.SelectTrackRepresentation(fixture.TrackSegmentId);

        // Act
        viewModel.SelectTrackRepresentation(Guid.NewGuid());

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SelectedContext, Is.EqualTo(SelectedOperationalContext.Unbound));
            Assert.That(viewModel.SelectedTurnout, Is.Null);
            Assert.That(viewModel.CanOperateTurnout, Is.False);
            Assert.That(viewModel.SelectedObjectDetail, Is.EqualTo("No operational binding"));
        }
    }

    [Test]
    public static void SelectionProjection_Turnout_ExposesContextAndConfiguredPositions()
    {
        // Arrange
        var fixture = CreateFixture();
        fixture.Turnout.Commands =
        [
            new TurnoutCommandMapping { Position = TurnoutPosition.Straight },
            new TurnoutCommandMapping { Position = TurnoutPosition.DivergingLeft }
        ];
        var viewModel = fixture.CreateViewModel();

        // Act
        viewModel.SelectTrackRepresentation(fixture.TrackSegmentId);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SelectedContext, Is.EqualTo(SelectedOperationalContext.Turnout));
            Assert.That(viewModel.SelectedObjectTitle, Is.EqualTo(fixture.Turnout.Name));
            Assert.That(viewModel.IsStraightActionVisible, Is.True);
            Assert.That(viewModel.IsDivergingLeftActionVisible, Is.True);
            Assert.That(viewModel.IsDivergingRightActionVisible, Is.False);
            Assert.That(viewModel.AvailabilityText, Is.EqualTo("Fault"));
            Assert.That(viewModel.DiagnosticsText, Does.Contain("Revision"));
        }
    }

    [Test]
    public static async Task SetTurnoutStraightCommand_TurnoutWithoutCompleteObservations_UsesSemanticRuntimeBoundary()
    {
        // Arrange
        var fixture = CreateFixture();
        fixture.Runtime.SetupGet(runtime => runtime.IsSynchronized).Returns(false);
        var viewModel = fixture.CreateViewModel();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        Assert.That(viewModel.CanOperateTurnout, Is.True);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id,
                TurnoutPosition.Straight,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending,
                "turnout.command.pending",
                "Turnout command is awaiting confirmation.",
                Guid.NewGuid(),
                fixture.InitialState));

        // Act
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            fixture.Runtime.Verify(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id,
                TurnoutPosition.Straight,
                It.Is<Guid>(id => id != Guid.Empty),
                It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(viewModel.StatusCode, Is.EqualTo("turnout.command.pending"));
            Assert.That(viewModel.StatusText, Is.EqualTo("Turnout command is awaiting confirmation."));
        }
    }

    [TestCase(SelectedOperationalContext.Block)]
    [TestCase(SelectedOperationalContext.Signal)]
    public static void ReadOnlyOperationalContext_ShowsNoAuthorizedLiveAction(
        SelectedOperationalContext context)
    {
        // Arrange
        var fixture = CreateFixture();
        var viewModel = fixture.CreateViewModel();

        // Act
        if (context == SelectedOperationalContext.Block)
            viewModel.SelectedBlock = viewModel.Blocks.Single();
        else
            viewModel.SelectedSignal = viewModel.Signals.Single();

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasOperationalSelection, Is.True);
            Assert.That(viewModel.HasLiveActionControls, Is.False);
            Assert.That(viewModel.ShowNoAuthorizedLiveActionMessage, Is.True);
        }
    }

    [Test]
    public static void RuntimeSnapshot_DiagnosticsIncludeCorrelationTimestampAndStructuredState()
    {
        // Arrange
        var fixture = CreateFixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        var correlationId = Guid.NewGuid();
        var runtimeEvent = new InterlockingRuntimeSnapshotChangedEvent(
            fixture.InitialState,
            true,
            correlationId,
            "turnout.observed");

        // Act
        fixture.EventBus.Publish(runtimeEvent);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.DiagnosticsText, Does.Contain(correlationId.ToString("D")));
            Assert.That(viewModel.DiagnosticsText, Does.Contain(runtimeEvent.CreatedUtc.ToString("O")));
            Assert.That(viewModel.DiagnosticsText, Does.Contain("Turnout West turnout"));
            Assert.That(viewModel.DiagnosticsText, Does.Contain("Unknown"));
            Assert.That(viewModel.DiagnosticsText, Does.Contain("synchronized True"));
        }
    }

    [Test]
    public static void StopObserving_RemovesPageSubscriptionWithoutStoppingSharedRuntime()
    {
        var fixture = CreateFixture();
        var firstPage = fixture.CreateViewModel();
        var secondPage = fixture.CreateViewModel();
        firstPage.StartObserving();
        secondPage.StartObserving();
        firstPage.StopObserving();
        var updated = fixture.InitialState with { Revision = 3 };

        fixture.EventBus.Publish(new InterlockingRuntimeSnapshotChangedEvent(
            updated, false, Guid.NewGuid(), "block.observed"));

        using var assertions = Assert.EnterMultipleScope();
        Assert.That(firstPage.Revision, Is.Zero);
        Assert.That(secondPage.Revision, Is.EqualTo(3));
        fixture.Runtime.Verify(runtime => runtime.DisposeAsync(), Times.Never);
    }

    private const string TimeoutText =
        "Turnout West turnout did not confirm the command within 5 seconds. Check the turnout on the layout, then try again.";
    private const string ConfirmedText = "Turnout West turnout confirmed the command.";
    private const string DifferentPositionText = "Turnout West turnout reports a different position than commanded.";
    private const string EndedText =
        "The command for turnout West turnout ended without a confirmation. Its position is unknown.";
    private const string RetryText = "The retry was dispatched and is awaiting confirmation.";
    private const string PendingText = "The semantic turnout command was dispatched and is awaiting confirmation.";

    [Test]
    public static async Task TurnoutCommandTimeout_ShowsTheTimeoutAndLetsTheOperatorCommandAgain()
    {
        // Arrange
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);
        var whilePending = viewModel.CanOperateTurnout;

        // Act
        Publish(fixture, 3, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));
        var stateAfterTimeout = viewModel.Turnouts.Single().State;
        var canOperate = viewModel.CanOperateTurnout;
        var canExecute = viewModel.SetTurnoutStraightCommand.CanExecute(null);
        var textAfterTimeout = viewModel.StatusText;
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(whilePending, Is.False);
            Assert.That(stateAfterTimeout, Is.EqualTo("Failed"));
            Assert.That(textAfterTimeout, Is.EqualTo(TimeoutText));
            Assert.That(canOperate, Is.True);
            Assert.That(canExecute, Is.True);
            fixture.Runtime.Verify(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        }
    }

    [Test]
    public static async Task LateMatchingReplyAfterTheTimeout_CorrectsTheText()
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);
        Publish(fixture, 3, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));
        var afterTimeout = viewModel.StatusText;

        Publish(fixture, 4, "turnout.observed", State(fixture, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterTimeout, Is.EqualTo(TimeoutText));
        Assert.That(viewModel.StatusText, Is.EqualTo(ConfirmedText));
    }

    [TestCase("turnout.observed", TestName = "{m}(turnout.observed)")]
    [TestCase("turnout.confirmed", TestName = "{m}(turnout.confirmed)")]
    [TestCase("block.observed", TestName = "{m}(any other code)")]
    public static async Task ConfirmationInTheCommandedPosition_ShowsConfirmed_WhateverTheEventCode(string code)
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);

        Publish(fixture, 3, code, State(fixture, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));

        Assert.That(viewModel.StatusText, Is.EqualTo(ConfirmedText));
    }

    [Test]
    public static async Task ConfirmationInAnotherPosition_SaysSo()
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);

        Publish(fixture, 3, "turnout.observed",
            State(fixture, TurnoutLifecycle.Confirmed, requested: TurnoutPosition.DivergingLeft, confirmed: TurnoutPosition.DivergingLeft));

        Assert.That(viewModel.StatusText, Is.EqualTo(DifferentPositionText));
    }

    [TestCase("interlocking.disconnected", TestName = "{m}(connection lost)")]
    [TestCase("interlocking.activated", TestName = "{m}(project re-activated)")]
    public static async Task CommandThatEndsUnknown_SaysSo_AndAnOppositeReportLaterDoesNotClaimConfirmation(string code)
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);

        Publish(fixture, 3, code, State(fixture, TurnoutLifecycle.Unknown, requested: null));
        var afterUnknown = viewModel.StatusText;
        Publish(fixture, 4, "turnout.observed",
            State(fixture, TurnoutLifecycle.Confirmed, requested: TurnoutPosition.DivergingLeft, confirmed: TurnoutPosition.DivergingLeft));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterUnknown, Is.EqualTo(EndedText));
        Assert.That(viewModel.StatusText, Is.EqualTo(EndedText));
    }

    [Test]
    public static async Task DisconnectSkippedByTheViewModel_OppositeReportSaysDifferentPosition()
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);

        Publish(fixture, 5, "turnout.observed",
            State(fixture, TurnoutLifecycle.Confirmed, requested: TurnoutPosition.DivergingLeft, confirmed: TurnoutPosition.DivergingLeft));

        Assert.That(viewModel.StatusText, Is.EqualTo(DifferentPositionText));
    }

    [Test]
    public static async Task TurnoutNameThatStartsWithTurnout_IsNotRepeated()
    {
        var fixture = CreateFixture();
        fixture.Turnout.Name = "Turnout 5";
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);

        Publish(fixture, 3, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        Assert.That(viewModel.StatusText, Does.StartWith("Turnout 5 did not confirm").And.Not.Contain("Turnout Turnout"));
    }

    [Test]
    public static void TimeoutWithoutAShownCommand_DoesNotOverwriteAnUnrelatedMessage()
    {
        var fixture = CreateFixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        var before = viewModel.StatusText;

        Publish(fixture, 3, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        Assert.That(viewModel.StatusText, Is.EqualTo(before));
    }

    [Test]
    public static async Task TimeoutOfTurnoutA_DoesNotReplaceTheMessageOfTurnoutB()
    {
        var fixture = CreateFixture();
        var second = new TurnoutDefinition { Name = "East turnout", DecoderAddress = 11 };
        fixture.Project.Interlocking.Turnouts.Add(second);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                It.IsAny<Guid>(), TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                Snapshot(fixture, 1, new TurnoutRuntimeState(id, TurnoutLifecycle.Pending, TurnoutPosition.Straight, null))));
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == fixture.Turnout.Id);
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == second.Id);
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        fixture.EventBus.Publish(new InterlockingRuntimeSnapshotChangedEvent(
            Snapshot(
                fixture,
                3,
                new TurnoutRuntimeState(fixture.Turnout.Id, TurnoutLifecycle.Failed, TurnoutPosition.Straight, null),
                new TurnoutRuntimeState(second.Id, TurnoutLifecycle.Pending, TurnoutPosition.Straight, null)),
            false,
            Guid.NewGuid(),
            "turnout.confirmation.timeout"));

        Assert.That(viewModel.StatusText, Is.EqualTo(PendingText));
    }

    [TestCase("interlocking.current", TestName = "{m}(interlocking.current)")]
    [TestCase("interlocking.project.changed", TestName = "{m}(interlocking.project.changed)")]
    public static async Task ProjectOrCurrentSnapshot_EndsTheTracking(string code)
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);
        Publish(fixture, 3, code, State(fixture, TurnoutLifecycle.Pending));
        var afterReset = viewModel.StatusText;

        Publish(fixture, 4, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(afterReset, Does.StartWith("Layout observations"));
        Assert.That(viewModel.StatusText, Is.EqualTo(afterReset));
    }

    [Test]
    public static async Task AStatusMessageOfItsOwn_EndsTheTracking()
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);
        viewModel.SelectedTurnout = null;
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        var selectMessage = viewModel.StatusText;

        Publish(fixture, 3, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(selectMessage, Is.EqualTo("Select a turnout first."));
        Assert.That(viewModel.StatusText, Is.EqualTo(selectMessage));
    }

    [Test]
    public static async Task ResultOlderThanTheShownState_DoesNotOverwriteIt_AndTheTextFollowsTheNewerState()
    {
        var fixture = CreateFixture();
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) =>
            {
                // The confirmation is shown before the command result reaches the view model.
                Publish(fixture, 3, "turnout.observed", State(fixture, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));
                return Task.FromResult(new TurnoutCoordinatorResult(
                    TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                    State(fixture, TurnoutLifecycle.Pending, revision: 2)));
            });
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();

        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(viewModel.Turnouts.Single().State, Is.EqualTo("Confirmed"));
        Assert.That(viewModel.Revision, Is.EqualTo(3));
        Assert.That(viewModel.StatusText, Is.EqualTo(ConfirmedText));
    }

    [Test]
    public static async Task LateOldSnapshotAfterASecondCommand_ChangesNothing()
    {
        var fixture = CreateFixture();
        var viewModel = await StartWithPendingCommandAsync(fixture).ConfigureAwait(false);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                State(fixture, TurnoutLifecycle.Pending, revision: 6)));
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        Publish(fixture, 4, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        Assert.That(viewModel.StatusText, Is.EqualTo(PendingText));
    }

    [Test]
    public static async Task ResultOfAProjectThatIsNoLongerSelected_ChangesNothing()
    {
        // Every project has its own runtime with its own revisions, so the old result can carry the higher revision.
        var fixture = CreateFixture();
        var other = CreateFixture();
        var context = new TestProjectContext(fixture.Project);
        var otherProject = new ProjectViewModel(other.Project, TestViewModelServices.Default);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) =>
            {
                fixture.Runtime.SetupGet(runtime => runtime.Current).Returns(
                    State(other, TurnoutLifecycle.Confirmed, revision: 1, confirmed: TurnoutPosition.Straight));
                context.SelectedProject = otherProject;
                return Task.FromResult(new TurnoutCoordinatorResult(
                    TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                    State(fixture, TurnoutLifecycle.Pending, revision: 40)));
            });
        var viewModel = fixture.CreateViewModel(context);
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();

        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        var textAfterResult = viewModel.StatusText;
        Publish(fixture, 41, "block.observed", State(other, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textAfterResult, Is.EqualTo("Layout observations synchronized."));
        Assert.That(viewModel.StatusText, Is.EqualTo(textAfterResult));
        Assert.That(viewModel.Turnouts.Single().Id, Is.EqualTo(other.Turnout.Id));
        Assert.That(viewModel.Turnouts.Single().State, Is.EqualTo("Confirmed"));
    }

    [Test]
    public static async Task RuntimeSelectedAfterTheProjectChanged_ReplacesTheStateAndRevisionOfTheOldProject()
    {
        // The session announces the project first and selects its runtime afterwards, so the view first reads the old one.
        var fixture = CreateFixture();
        var other = CreateFixture();
        var context = new TestProjectContext(fixture.Project);
        fixture.Runtime.SetupGet(runtime => runtime.Current).Returns(State(fixture, TurnoutLifecycle.Unknown, revision: 51));
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                other.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                State(other, TurnoutLifecycle.Pending, revision: 3)));
        var viewModel = fixture.CreateViewModel(context);
        viewModel.StartObserving();

        context.SelectedProject = new ProjectViewModel(other.Project, TestViewModelServices.Default);
        fixture.Runtime.SetupGet(runtime => runtime.Current).Returns(
            State(other, TurnoutLifecycle.Confirmed, revision: 1, confirmed: TurnoutPosition.DivergingLeft));
        fixture.EventBus.Publish(new SelectedRuntimeChangedEvent());
        var stateAfterSwitch = viewModel.Turnouts.Single().State;
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(stateAfterSwitch, Is.EqualTo("Confirmed"));
        Assert.That(viewModel.Turnouts.Single().State, Is.EqualTo("Pending"));
        Assert.That(viewModel.Revision, Is.EqualTo(3));
        Assert.That(viewModel.StatusText, Is.EqualTo(PendingText));
    }

    [Test]
    public static void StopObserving_RemovesEverySubscription()
    {
        var fixture = CreateFixture();
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();

        viewModel.StopObserving();

        using var scope = Assert.EnterMultipleScope();
        Assert.That(fixture.EventBus.GetSubscriberCount<SelectedRuntimeChangedEvent>(), Is.Zero);
        Assert.That(fixture.EventBus.GetSubscriberCount<InterlockingRuntimeSnapshotChangedEvent>(), Is.Zero);
    }

    [Test]
    public static async Task OlderResultAfterANewerCommand_KeepsTheMessageAndTrackingOfTheNewerCommand()
    {
        var fixture = CreateFixture();
        var olderResult = new TaskCompletionSource<TurnoutCoordinatorResult>();
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.DivergingLeft, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(olderResult.Task);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                State(fixture, TurnoutLifecycle.Pending, revision: 5)));
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        var older = viewModel.SetTurnoutDivergingLeftCommand.ExecuteAsync(null);
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        olderResult.SetResult(new TurnoutCoordinatorResult(
            TurnoutCoordinatorStatus.Rejected, "turnout.command.offline", "Older result.", Guid.NewGuid(),
            State(fixture, TurnoutLifecycle.Unknown, revision: 2)));
        await older.ConfigureAwait(false);
        var textAfterOlderResult = viewModel.StatusText;
        Publish(fixture, 6, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textAfterOlderResult, Is.EqualTo(PendingText));
        Assert.That(viewModel.StatusText, Does.Contain("did not confirm the command within 5 seconds"));
    }

    [Test]
    public static async Task RetryInTheOtherPositionAfterATimeout_ShowsTheMessageOfTheRetry_EvenWhenASnapshotArrivesBeforeItsResult()
    {
        var fixture = CreateFixture();
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.DivergingLeft, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                State(fixture, TurnoutLifecycle.Pending, revision: 2, requested: TurnoutPosition.DivergingLeft)));
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) =>
            {
                // A feedback snapshot of the retry (revision 6) is shown before the result of its completion (revision 5).
                Publish(fixture, 6, "turnout.observed", State(fixture, TurnoutLifecycle.Pending));
                return Task.FromResult(new TurnoutCoordinatorResult(
                    TurnoutCoordinatorStatus.Pending, "turnout.command.pending", RetryText, correlation,
                    State(fixture, TurnoutLifecycle.Pending, revision: 5)));
            });
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        await viewModel.SetTurnoutDivergingLeftCommand.ExecuteAsync(null).ConfigureAwait(false);
        Publish(fixture, 4, "turnout.confirmation.timeout", State(fixture, TurnoutLifecycle.Failed, requested: TurnoutPosition.DivergingLeft));

        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        var textAfterRetry = viewModel.StatusText;
        Publish(fixture, 7, "turnout.confirmed", State(fixture, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textAfterRetry, Is.EqualTo(RetryText));
        Assert.That(viewModel.StatusText, Is.EqualTo(ConfirmedText));
    }

    [Test]
    public static async Task CommandToAnotherTurnout_ShowsItsMessage_EvenWhenASnapshotArrivesBeforeItsResult()
    {
        var fixture = CreateFixture();
        var east = new TurnoutDefinition { Name = "East turnout", DecoderAddress = 11 };
        fixture.Project.Interlocking.Turnouts.Add(east);
        TurnoutRuntimeState West(TurnoutLifecycle lifecycle) => new(fixture.Turnout.Id, lifecycle, TurnoutPosition.Straight, null);
        TurnoutRuntimeState East(TurnoutLifecycle lifecycle, TurnoutPosition? confirmed = null) =>
            new(east.Id, lifecycle, TurnoutPosition.Straight, confirmed);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                Snapshot(fixture, 2, West(TurnoutLifecycle.Pending))));
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                east.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) =>
            {
                Publish(fixture, 6, "turnout.observed", Snapshot(fixture, 6, West(TurnoutLifecycle.Pending), East(TurnoutLifecycle.Pending)));
                return Task.FromResult(new TurnoutCoordinatorResult(
                    TurnoutCoordinatorStatus.Pending, "turnout.command.pending", RetryText, correlation,
                    Snapshot(fixture, 5, West(TurnoutLifecycle.Pending), East(TurnoutLifecycle.Pending))));
            });
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == fixture.Turnout.Id);
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == east.Id);

        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        var textAfterCommand = viewModel.StatusText;
        Publish(fixture, 7, "turnout.confirmed", Snapshot(
            fixture, 7, West(TurnoutLifecycle.Pending), East(TurnoutLifecycle.Confirmed, TurnoutPosition.Straight)));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textAfterCommand, Is.EqualTo(RetryText));
        Assert.That(viewModel.StatusText, Is.EqualTo("Turnout East turnout confirmed the command."));
    }

    [Test]
    public static async Task DelayedResultOfAnEarlierCommand_DoesNotReplaceTheMessageOfALaterOneThatIsAlreadyConfirmed()
    {
        var fixture = CreateFixture();
        var east = new TurnoutDefinition { Name = "East turnout", DecoderAddress = 11 };
        fixture.Project.Interlocking.Turnouts.Add(east);
        TurnoutRuntimeState West(TurnoutLifecycle lifecycle) => new(fixture.Turnout.Id, lifecycle, TurnoutPosition.Straight, null);
        TurnoutRuntimeState East(TurnoutLifecycle lifecycle, TurnoutPosition? confirmed = null) =>
            new(east.Id, lifecycle, TurnoutPosition.Straight, confirmed);
        var westResult = new TaskCompletionSource<TurnoutCoordinatorResult>();
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(westResult.Task);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                east.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", RetryText, correlation,
                Snapshot(fixture, 5, West(TurnoutLifecycle.Pending), East(TurnoutLifecycle.Pending))));
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == fixture.Turnout.Id);
        var west = viewModel.SetTurnoutStraightCommand.ExecuteAsync(null);
        viewModel.SelectedTurnout = viewModel.Turnouts.Single(item => item.Id == east.Id);
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        Publish(fixture, 7, "turnout.confirmed", Snapshot(
            fixture, 7, West(TurnoutLifecycle.Pending), East(TurnoutLifecycle.Confirmed, TurnoutPosition.Straight)));
        var textBeforeTheDelayedResult = viewModel.StatusText;

        westResult.SetResult(new TurnoutCoordinatorResult(
            TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, Guid.NewGuid(),
            Snapshot(fixture, 2, West(TurnoutLifecycle.Pending))));
        await west.ConfigureAwait(false);

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textBeforeTheDelayedResult, Is.EqualTo("Turnout East turnout confirmed the command."));
        Assert.That(viewModel.StatusText, Is.EqualTo(textBeforeTheDelayedResult));
        Assert.That(viewModel.Revision, Is.EqualTo(7));
    }

    [Test]
    public static async Task ResultsOfNewCommandsAfterTheRuntimeWasReplacedWithLowerRevisions_AreStillShown()
    {
        var fixture = CreateFixture();
        var other = CreateFixture();
        var context = new TestProjectContext(fixture.Project);
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", PendingText, correlation,
                State(fixture, TurnoutLifecycle.Pending, revision: 40)));
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                other.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, TurnoutPosition _, Guid correlation, CancellationToken _) => new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending, "turnout.command.pending", RetryText, correlation,
                State(other, TurnoutLifecycle.Pending, revision: 3)));
        var viewModel = fixture.CreateViewModel(context);
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);

        // The runtime of the selected project is replaced by one that starts again with low revisions.
        context.SelectedProject = new ProjectViewModel(other.Project, TestViewModelServices.Default);
        fixture.Runtime.SetupGet(runtime => runtime.Current).Returns(State(other, TurnoutLifecycle.Unknown, revision: 1));
        fixture.EventBus.Publish(new SelectedRuntimeChangedEvent());
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        var textAfterCommand = viewModel.StatusText;
        Publish(fixture, 4, "turnout.confirmed", State(other, TurnoutLifecycle.Confirmed, confirmed: TurnoutPosition.Straight));

        using var scope = Assert.EnterMultipleScope();
        Assert.That(textAfterCommand, Is.EqualTo(RetryText));
        Assert.That(viewModel.StatusText, Is.EqualTo(ConfirmedText));
    }

    private static async Task<InterlockingControlViewModel> StartWithPendingCommandAsync(Fixture fixture)
    {
        fixture.Runtime
            .Setup(runtime => runtime.SetTurnoutAsync(
                fixture.Turnout.Id, TurnoutPosition.Straight, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TurnoutCoordinatorResult(
                TurnoutCoordinatorStatus.Pending,
                "turnout.command.pending",
                PendingText,
                Guid.NewGuid(),
                State(fixture, TurnoutLifecycle.Pending, revision: 2)));
        var viewModel = fixture.CreateViewModel();
        viewModel.StartObserving();
        viewModel.SelectedTurnout = viewModel.Turnouts.Single();
        await viewModel.SetTurnoutStraightCommand.ExecuteAsync(null).ConfigureAwait(false);
        return viewModel;
    }

    private static void Publish(Fixture fixture, long revision, string code, InterlockingRuntimeState state) =>
        fixture.EventBus.Publish(new InterlockingRuntimeSnapshotChangedEvent(
            state with { Revision = revision }, false, Guid.NewGuid(), code));

    private static InterlockingRuntimeState State(
        Fixture fixture,
        TurnoutLifecycle lifecycle,
        long revision = 0,
        TurnoutPosition? requested = TurnoutPosition.Straight,
        TurnoutPosition? confirmed = null) =>
        Snapshot(fixture, revision, new TurnoutRuntimeState(fixture.Turnout.Id, lifecycle, requested, confirmed));

    private static InterlockingRuntimeState Snapshot(
        Fixture fixture, long revision, params TurnoutRuntimeState[] turnouts) =>
        fixture.InitialState with
        {
            Revision = revision,
            Turnouts = turnouts.ToDictionary(item => item.TurnoutId)
        };

    private static Fixture CreateFixture()
    {
        var turnout = new TurnoutDefinition
        {
            Name = "West turnout",
            DecoderAddress = 10
        };
        var block = new BlockDefinition
        {
            Name = "West block"
        };
        var signal = new SignalDefinition
        {
            Name = "Entry signal",
            BaseAddress = 20
        };
        var trackSegmentId = Guid.NewGuid();
        var signalBoxElementId = Guid.NewGuid();
        var project = new Project
        {
            Name = "Test layout",
            Interlocking = new InterlockingDefinition
            {
                Turnouts = [turnout],
                Blocks = [block],
                Signals = [signal],
                Bindings =
                [
                    new OperationalBinding
                    {
                        OperationalId = turnout.Id,
                        TrackSegmentIds = [trackSegmentId],
                        SignalBoxElementIds = [signalBoxElementId]
                    }
                ]
            }
        };
        var initialState = new InterlockingRuntimeState
        {
            Revision = 0,
            Turnouts = new Dictionary<Guid, TurnoutRuntimeState> { [turnout.Id] = new(turnout.Id, TurnoutLifecycle.Unknown, null, null) },
            Blocks = new Dictionary<Guid, BlockRuntimeState> { [block.Id] = new(block.Id, BlockOccupancy.Unknown) },
            Signals = new Dictionary<Guid, SignalRuntimeState> { [signal.Id] = new(signal.Id, null) },
            ProcessedCorrelationIds = new HashSet<Guid>()
        };
        var runtime = new Mock<IInterlockingRuntime>();
        runtime.SetupGet(item => item.Current).Returns(initialState);
        runtime.SetupGet(item => item.IsSynchronized).Returns(true);
        runtime
            .Setup(item => item.ActivateAsync(
                It.IsAny<InterlockingDefinition>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return new Fixture(
            turnout,
            trackSegmentId,
            signalBoxElementId,
            project,
            initialState,
            runtime);
    }

    private sealed record Fixture(
        TurnoutDefinition Turnout,
        Guid TrackSegmentId,
        Guid SignalBoxElementId,
        Project Project,
        InterlockingRuntimeState InitialState,
        Mock<IInterlockingRuntime> Runtime)
    {
        public EventBus EventBus { get; } = new(NullLogger<EventBus>.Instance);

        public InterlockingControlViewModel CreateViewModel(
            IProjectContext? projectContext = null,
            IUiDispatcher? uiDispatcher = null) =>
            new(
                Runtime.Object,
                EventBus,
                projectContext ?? new TestProjectContext(Project),
                uiDispatcher ?? ImmediateUiDispatcher.Instance);
    }

    private sealed partial class TestProjectContext(
        Project project,
        Func<Task>? save = null,
        SolutionSaveState saveState = SolutionSaveState.Saved,
        string saveStatusText = "Saved") : IProjectContext
    {
        private ProjectViewModel? _selectedProject = new(project, TestViewModelServices.Default);
        private JourneyViewModel? _selectedJourney;

        public event PropertyChangedEventHandler? PropertyChanged;

        public ProjectViewModel? SelectedProject
        {
            get => _selectedProject;
            set
            {
                if (ReferenceEquals(_selectedProject, value))
                    return;

                _selectedProject = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedProject)));
            }
        }

        public JourneyViewModel? SelectedJourney
        {
            get => _selectedJourney;
            set
            {
                if (ReferenceEquals(_selectedJourney, value))
                    return;

                _selectedJourney = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedJourney)));
            }
        }

        public SolutionViewModel? SolutionViewModel => null;

        public SolutionSaveState SolutionSaveState => saveState;

        public string SolutionSaveStatusText => saveStatusText;

        public Task SaveSolutionInternalAsync() => save?.Invoke() ?? Task.CompletedTask;
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public static ImmediateUiDispatcher Instance { get; } = new();

        public void InvokeOnUi(Action action) => action();

        public Task InvokeOnUiAsync(Func<Task> asyncAction) => asyncAction();

        public Task<T> InvokeOnUiAsync<T>(Func<Task<T>> asyncFunc) => asyncFunc();

        public void InvokeOnUiHighPriority(Action action) => action();

        public void InvokeOnUiLowPriority(Action action) => action();

        public Task InvokeOnUiAsync(Func<Task> asyncAction, UiPriority priority)
        {
            _ = priority;
            return asyncAction();
        }
    }
}
