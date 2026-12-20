// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Model;
using Moba.SharedUI.Configuration;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.SharedUI.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.Test.Helpers;
using Moq;

/// <summary>
/// The status bar's track power switch follows the runtime snapshots and forwards operator input through the shell.
/// </summary>
[TestFixture]
internal sealed partial class MainWindowViewModelTrackPowerSwitchTests : IDisposable
{
    private readonly TestRollingStockPages _rollingStockPages = new();

    [TearDown]
    public void Dispose()
    {
        _rollingStockPages.Dispose();
        GC.SuppressFinalize(this);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ASwitchPositionThatDiffersFromTheRuntimeStateSendsTheTrackPowerCommand(bool trackPowerOn)
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn)));

        viewModel.ApplyTrackPowerSwitchCommand.Execute(!trackPowerOn);

        runtime.Verify(value => value.SetTrackPowerAsync(!trackPowerOn, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ASwitchPositionThatMatchesTheRuntimeStateIsSynchronizationAndSendsNothing(bool trackPowerOn)
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn)));

        viewModel.ApplyTrackPowerSwitchCommand.Execute(trackPowerOn);

        runtime.Verify(value => value.SetTrackPowerAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public void ASwitchPositionSendsNothingWhileOperationalControlIsDisabled()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: false, trackPowerOn: false)));

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);

        Assert.That(viewModel.IsOperationalControlEnabled, Is.False);
        runtime.Verify(value => value.SetTrackPowerAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public async Task OperatingStateAccessibleNameAndFailSafeReleaseFollowRuntimeSnapshots()
    {
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.AcknowledgeFailSafeAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var uiSettings = new UiSettings();
        uiSettings.Application.AutoStartWebApp = false;
        var viewModel = CreateViewModel(runtime, eventBus, uiSettings);
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        Assert.That(viewModel.OperatingStateAccessibleName, Is.EqualTo("Operating state: Recovering"));

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = false,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            IsOperatorAckRequired = true,
            LastFailSafeReason = "Unexpected loss of the Z21 connection.",
            StatusText = "Disconnected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.OperatingState, Is.EqualTo(OperatingStateKind.FailSafe));
            Assert.That(viewModel.OperatingStateAccessibleName, Is.EqualTo("Operating state: Fail-Safe Active"));
            Assert.That(changedProperties, Does.Contain(nameof(MainWindowViewModel.OperatingStateAccessibleName)));
            Assert.That(viewModel.ShowOperatingStateInfoBar, Is.True);
            Assert.That(viewModel.IsFailSafeActive, Is.True);
            Assert.That(viewModel.IsOperationalControlEnabled, Is.False);
            Assert.That(viewModel.AcknowledgeOperatingStateCommand.CanExecute(null), Is.False);
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            IsOperatorAckRequired = true,
            StatusText = "Connected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.OperatingState, Is.EqualTo(OperatingStateKind.FailSafe));
            Assert.That(viewModel.IsFailSafeActive, Is.True);
            Assert.That(viewModel.IsOperationalControlEnabled, Is.False);
            Assert.That(viewModel.AcknowledgeOperatingStateCommand.CanExecute(null), Is.True);
        }

        await viewModel.AcknowledgeOperatingStateCommand.ExecuteAsync(null).ConfigureAwait(false);
        runtime.Verify(value => value.AcknowledgeFailSafeAsync(It.IsAny<CancellationToken>()), Times.Once);

        changedProperties.Clear();
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            IsOperatorAckRequired = false,
            StatusText = "Connected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.OperatingState, Is.EqualTo(OperatingStateKind.Normal));
            Assert.That(viewModel.OperatingStateAccessibleName, Is.EqualTo("Operating state: Normal"));
            Assert.That(changedProperties, Does.Contain(nameof(MainWindowViewModel.OperatingStateAccessibleName)));
            Assert.That(viewModel.ShowOperatingStateInfoBar, Is.False);
            Assert.That(viewModel.IsFailSafeActive, Is.False);
            Assert.That(viewModel.IsOperationalControlEnabled, Is.True);
            Assert.That(viewModel.AcknowledgeOperatingStateCommand.CanExecute(null), Is.False);
        }
    }

    [Test]
    public void TrackPowerPresentationPropertiesFollowRuntimeSnapshots()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var uiSettings = new UiSettings();
        uiSettings.Application.AutoStartWebApp = false;
        var viewModel = CreateViewModel(runtime, eventBus, uiSettings);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.Unknown));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: N/A"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uE945"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: Unknown (Z21 disconnected)"));
        }

        string? observedStatusTextWhenAccessibleNameChanged = null;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.TrackPowerAccessibleName))
            {
                observedStatusTextWhenAccessibleNameChanged = viewModel.TrackPowerStatusText;
            }
        };

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.On));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: On"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uE945"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: On"));
            Assert.That(observedStatusTextWhenAccessibleNameChanged, Is.EqualTo("Power: On"));
            Assert.That(viewModel.IsTrackPowerControlEnabled, Is.True);
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.Off));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: Off"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: Off"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.ShortCircuit));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Short Circuit"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uEA39"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: Short circuit detected (track power off)"));
            Assert.That(viewModel.IsTrackPowerControlEnabled, Is.True);
        }

        // When telemetry reports track power On while fail-safe blocks interaction, the switch stays visually On.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = true,
            IsOperatorAckRequired = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsTrackPowerControlEnabled, Is.False);
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.True);
        }

        // Manual disconnect while short circuit was flagged clears telemetry and reports Unknown.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = false,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsManualDisconnectRequested = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Disconnected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.Unknown));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: N/A"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: Unknown (Z21 disconnected)"));
        }
    }

    [Test]
    public async Task TryUpdateFeedbackPointCountAsync_ConfirmsAllReductionsAndRejectsOutOfRangeValues()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var uiSettings = new UiSettings();
        uiSettings.Counter.CountOfFeedbackPoints = 3;
        var dialogService = new Mock<Moba.SharedUI.Interface.IDialogService>();
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.Is<string>(message => message.Contains("closed projects", StringComparison.Ordinal)),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(false);

        var viewModel = CreateViewModel(runtime, eventBus, uiSettings, dialogService.Object);

        // Cancelling keeps the current feedback-point count intact even if current project had no data.
        var cancelledResult = await viewModel.TryUpdateFeedbackPointCountAsync(2).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelledResult, Is.False);
            Assert.That(viewModel.SettingsPage.CountOfFeedbackPoints, Is.EqualTo(3));
        }

        // Confirming applies the reduction.
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.Is<string>(message => message.Contains("closed projects", StringComparison.Ordinal)),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(true);

        var confirmedResult = await viewModel.TryUpdateFeedbackPointCountAsync(1).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(confirmedResult, Is.True);
            Assert.That(viewModel.SettingsPage.CountOfFeedbackPoints, Is.EqualTo(1));
        }

        // Increasing does not prompt.
        dialogService.Verify(
            service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()),
            Times.Exactly(2));

        var increasedResult = await viewModel.TryUpdateFeedbackPointCountAsync(4).ConfigureAwait(false);
        var negativeResult = await viewModel.TryUpdateFeedbackPointCountAsync(-1).ConfigureAwait(false);
        var oversizedResult = await viewModel.TryUpdateFeedbackPointCountAsync(SettingsPageViewModel.MaxFeedbackPoints + 1).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(increasedResult, Is.True);
            Assert.That(negativeResult, Is.False);
            Assert.That(oversizedResult, Is.False);
            Assert.That(viewModel.SettingsPage.CountOfFeedbackPoints, Is.EqualTo(4));
        }
        dialogService.VerifyNoOtherCalls();
    }

    [Test]
    public void TrackPowerSwitchSyncRequested_FiresAfterUnsuccessfulSnapshotOrRejectedToggle()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        // A subsequent snapshot keeping IsTrackPowerOn == false (e.g., short circuit) still requests switch resync.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected | SHORT CIRCUIT"
        }));

        Assert.That(syncCount, Is.EqualTo(1));

        // Attempting to toggle while track power control is disabled also requests resync.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: false, trackPowerOn: false)));
        syncCount = 0;

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);

        Assert.That(syncCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_FiresWhenGatewayThrows()
    {
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("UDP failed"));
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SetTrackPowerCommand.ExecuteAsync(true))
            .ConfigureAwait(false);
        Assert.That(syncCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_IsSuppressedForUnrelatedSnapshotsWhilePowerCommandIsPending()
    {
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        // Unrelated telemetry snapshot arrives before the Z21 reports the power change.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            MainCurrent = 350,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        Assert.That(syncCount, Is.Zero);

        commandTcs.SetResult();
        await commandTask.ConfigureAwait(false);

        // Z21 confirms track power On -> pending state resolves and sync fires.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.EqualTo(1));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.True);
        }
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_ExpiresUnconfirmedRequestWithoutAnotherSnapshot()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();

        await viewModel.SetTrackPowerCommand.ExecuteAsync(true).ConfigureAwait(false);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_ClearsPendingRequestWhenProjectIdChanges()
    {
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedToken = CancellationToken.None;
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Callback<bool, CancellationToken>((_, token) => capturedToken = token)
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA,
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectB,
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.EqualTo(1));
            Assert.That(capturedToken.IsCancellationRequested, Is.True);
        }

        commandTcs.SetCanceled(capturedToken);
        await Assert.ThrowsAsync<TaskCanceledException>(() => commandTask).ConfigureAwait(false);
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_DoesNotTreatPreExistingErrorStatusAsRetryFailure()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Track power error: previous UDP timeout"
        }));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        await viewModel.SetTrackPowerCommand.ExecuteAsync(true).ConfigureAwait(false);

        Assert.That(syncCount, Is.Zero);
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_IgnoresUnchangedTelemetryDuringRetryWithPreExistingError()
    {
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        const string errorStatus = "Track power error: previous UDP timeout";
        var currentSnapshot = new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = errorStatus
        };
        runtime.SetupGet(value => value.Current).Returns(() => currentSnapshot);
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        // An unchanged X-Bus broadcast arrives while retry is in flight and still carries the old error StatusText.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = errorStatus
        }));

        Assert.That(syncCount, Is.Zero);

        commandTcs.SetResult();
        await commandTask.ConfigureAwait(false);

        Assert.That(syncCount, Is.Zero);
    }

    [Test]
    public async Task HasTrackPowerCommandError_PersistsThroughRoutineStatusTextUntilPowerMatchesTarget()
    {
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(false, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("UDP failed"));
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.SetTrackPowerCommand.ExecuteAsync(false))
            .ConfigureAwait(false);
        Assert.That(viewModel.HasTrackPowerCommandError, Is.True);

        // A routine system-state update replaces StatusText with "Connected" while power is still On.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = true,
            HasSeenSuccessfulConnection = true,
            MainCurrent = 220,
            StatusText = "Connected"
        }));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.True);

        // Once telemetry reports track power Off, the warning clears.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
    }

    [Test]
    public async Task HasTrackPowerCommandError_SurfacesAccessibleFeedbackOnUnconfirmedTimeoutAndClearsOnRecovery()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));

        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();

        await viewModel.SetTrackPowerCommand.ExecuteAsync(false).ConfigureAwait(false);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
            Assert.That(viewModel.Z21StatusTooltipText, Does.Contain("Connected").And.Contain("Power off not confirmed"));
            Assert.That(viewModel.Z21StatusAccessibleName, Does.Contain("Power off not confirmed"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Connected"));
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
        }
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_KeepsPowerOnRetryPendingThroughUnchangedShortCircuitSnapshots()
    {
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        // Routine snapshot repeats the existing short-circuit flag while the retry is in flight.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            MainCurrent = 120,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        Assert.That(syncCount, Is.Zero);

        commandTcs.SetResult();
        await commandTask.ConfigureAwait(false);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.EqualTo(1));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.True);
        }
    }

    [Test]
    public async Task TrackPowerSwitchSyncRequested_KeepsPendingRequestWhenShortCircuitClearsWithoutPowerOn()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        var syncCount = 0;
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            syncCount++;
            expiredSync.TrySetResult();
        };

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        // Short circuit clears, but track power is still Off: keep waiting rather than dropping timeout tracking.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        Assert.That(syncCount, Is.Zero);

        commandTcs.SetResult();
        await commandTask.ConfigureAwait(false);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power on not confirmed"));
        }
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_SendsOffReversalWhileInFlightOnCommandIsStillRunning()
    {
        var onCommandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(onCommandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var onCommandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.PendingOrReportedTrackPowerOn, Is.False);
            runtime.Verify(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()), Times.Once);
            runtime.Verify(value => value.SetTrackPowerAsync(false, It.IsAny<CancellationToken>()), Times.Once);
        }

        // Late failure of the superseded On gateway call must not overwrite the newer Off state.
        onCommandTcs.SetException(new InvalidOperationException("Superseded On failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => onCommandTask).ConfigureAwait(false);
        Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_ReversalToOffReportsUnconfirmedWhenTimeoutFiresWithoutFreshTelemetry()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        // Cached Off telemetry without any power state change must not silently clear the reversal at timeout.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            MainCurrent = 250,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
        }

        // Unrelated routine snapshots (still reporting cached Off) must not clear the reversal warning.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            FirmwareVersion = "1.43",
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
        }
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_ReversalWarningPersistsWhenDelayedOnArrivesAfterOffTimeoutUntilOffConfirmed()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(viewModel.HasTrackPowerCommandError, Is.True);

        // Delayed On report contradicts the Off target: keep the warning until telemetry confirms Off.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.True);
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_IgnoresCompletedOnSendDelayedSnapshotErrorWhenOffRequestedInDispatchGap()
    {
        var delaySources = new[]
        {
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var delayIndex = 0;
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delaySources[delayIndex++].Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            syncCount++;
            expiredSync.TrySetResult();
        };

        // First command's gateway Task finishes before UiThreadEventBusDecorator delivers its low-priority error snapshot.
        await viewModel.SetTrackPowerCommand.ExecuteAsync(true).ConfigureAwait(false);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Track power error: delayed On snapshot failure"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.Zero);
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Connected"));
        }

        delaySources[1].SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
        }
    }

    [Test]
    public async Task SetTrackPowerCommand_ExplicitSnapshotErrorReplacesOlderWarningDetailAndTarget()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power on not confirmed"));

        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;
        await viewModel.SetTrackPowerCommand.ExecuteAsync(false).ConfigureAwait(false);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Track power error: Off send failed"
        }));

        // Replaced warning detail stays active even if telemetry subsequently flips to On.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Track power error: Off send failed"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_RetryReversalTimeoutReplacesStaleOnTimeoutWarningWithLatestOffTarget()
    {
        var delayIndex = 0;
        TaskCompletionSource[] delaySources =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)
        ];
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delaySources[delayIndex++].Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var firstTimeoutSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdTimeoutSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeoutSyncs = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            if (Interlocked.Increment(ref timeoutSyncs) == 1)
            {
                firstTimeoutSync.TrySetResult();
            }
            else if (timeoutSyncs >= 2)
            {
                thirdTimeoutSync.TrySetResult();
            }
        };

        // Initial On times out while telemetry still says Off.
        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        delaySources[0].SetResult();
        await firstTimeoutSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power on not confirmed"));

        // Operator retries On and immediately reverses to Off before new telemetry; Off timeout replaces the older On error.
        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);
        delaySources[1].SetResult();
        delaySources[2].SetResult();
        await thirdTimeoutSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
        }
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_IgnoresSupersededSnapshotErrorAndKeepsReplacementWatchdogArmed()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var onCommandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(onCommandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var observedDisplayTexts = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.Z21StatusDisplayText))
            {
                observedDisplayTexts.Add(viewModel.Z21StatusDisplayText);
            }
        };

        var syncCount = 0;
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            syncCount++;
            expiredSync.TrySetResult();
        };

        var onCommandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        // Superseded On send fails inside MobaRuntimeService by publishing an uncorrelated error StatusText.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Track power error: superseded On failed"
        }));
        onCommandTcs.SetResult();
        await onCommandTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.Zero);
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Connected"));
            Assert.That(observedDisplayTexts, Has.None.Contains("Track power error:"));
        }

        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
        }
    }

    [Test]
    public void PendingOrReportedTrackPowerOn_TracksPendingReversalWithoutChangingReportedState()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var pendingNotifications = new List<bool>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainWindowViewModel.PendingOrReportedTrackPowerOn))
            {
                pendingNotifications.Add(viewModel.PendingOrReportedTrackPowerOn);
            }
        };

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsTrackPowerOn, Is.False);
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
            Assert.That(viewModel.PendingOrReportedTrackPowerOn, Is.True);
        }

        // Shortcut press reads PendingOrReportedTrackPowerOn and inverts it to reverse pending On -> Off.
        viewModel.SetTrackPowerCommand.Execute(!viewModel.PendingOrReportedTrackPowerOn);
        // Duplicate request for the already-pending target is ignored cleanly.
        viewModel.SetTrackPowerCommand.Execute(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.PendingOrReportedTrackPowerOn, Is.False);
            Assert.That(pendingNotifications, Has.Count.EqualTo(2));
            Assert.That(pendingNotifications[0], Is.True);
            Assert.That(pendingNotifications[1], Is.False);
            runtime.Verify(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()), Times.Once);
            runtime.Verify(value => value.SetTrackPowerAsync(false, It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_OnOffOnBurstDoesNotConfirmLatestOnFromFirstSupersededOnReport()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            syncCount++;
            expiredSync.TrySetResult();
        };

        // Queue On -> Off -> On before any telemetry confirms the burst.
        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);

        // First On report can belong to request #1; watchdog stays armed.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        Assert.That(syncCount, Is.Zero);

        // Middle Off report reaches Z21 while final On datagram was lost.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        Assert.That(syncCount, Is.Zero);

        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power on not confirmed"));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
        }
    }

    [Test]
    public async Task ApplyTrackPowerSwitch_ReversalToOffKeepsWatchdogThroughUnrelatedSnapshotAndDelayedOnBroadcast()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) =>
        {
            syncCount++;
            expiredSync.TrySetResult();
        };

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        // Unrelated snapshot still reporting Off must not confirm the reversal prematurely.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            MainCurrent = 250,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));
        Assert.That(syncCount, Is.Zero);

        // Delayed On broadcast arrives, leaving the track energized while Off has not been confirmed.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.Zero);
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
        }

        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.True);
        }
    }

    [Test]
    public void ApplyTrackPowerSwitch_ReversalToOffClearsCleanlyAfterDelayedOnThenOffConfirmation()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var syncCount = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncCount++;

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        Assert.That(syncCount, Is.Zero);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        delayTcs.SetResult();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncCount, Is.EqualTo(1));
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
        }
    }

    [Test]
    public async Task SetTrackPowerCommand_CancelsQueuedSendWhenAbandonedByTimeoutOrFailSafe()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedToken = CancellationToken.None;
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Callback<bool, CancellationToken>((_, token) => capturedToken = token)
            .Returns(sendTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        var timeoutSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => timeoutSync.TrySetResult();

        var firstCommand = viewModel.SetTrackPowerCommand.ExecuteAsync(true);
        delayTcs.SetResult();
        await timeoutSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(capturedToken.IsCancellationRequested, Is.True);
        sendTcs.SetCanceled(capturedToken);
        await Assert.ThrowsAsync<TaskCanceledException>(() => firstCommand).ConfigureAwait(false);

        // Next, verify fail-safe disables track power control and cancels the queued send immediately.
        var failSafeSendTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failSafeToken = CancellationToken.None;
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Callback<bool, CancellationToken>((_, token) => failSafeToken = token)
            .Returns(failSafeSendTcs.Task);
        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;

        var secondCommand = viewModel.SetTrackPowerCommand.ExecuteAsync(true);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsOperatorAckRequired = true,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failSafeToken.IsCancellationRequested, Is.True);
            Assert.That(viewModel.IsTrackPowerSwitchOn, Is.False);
        }

        failSafeSendTcs.SetCanceled(failSafeToken);
        await Assert.ThrowsAsync<TaskCanceledException>(() => secondCommand).ConfigureAwait(false);
    }

    [Test]
    public void ApplyTrackPowerSwitch_SendsReplacementCommandWhenToggledBackBeforeZ21Replies()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => new TaskCompletionSource().Task;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        viewModel.ApplyTrackPowerSwitchCommand.Execute(true);
        viewModel.ApplyTrackPowerSwitchCommand.Execute(false);

        runtime.Verify(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()), Times.Once);
        runtime.Verify(value => value.SetTrackPowerAsync(false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public async Task SetTrackPowerCommand_IgnoresLateFailureAfterProjectSwitch()
    {
        var commandTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        runtime.Setup(value => value.SetTrackPowerAsync(true, It.IsAny<CancellationToken>()))
            .Returns(commandTcs.Task);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectA,
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        var commandTask = viewModel.SetTrackPowerCommand.ExecuteAsync(true);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            ProjectId = projectB,
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Connected"
        }));

        var syncAfterSwitch = 0;
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => syncAfterSwitch++;

        commandTcs.SetException(new InvalidOperationException("Old project UDP failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => commandTask).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(syncAfterSwitch, Is.Zero);
        }
    }

    [Test]
    public async Task HasTrackPowerCommandError_DoesNotResurfaceSuppressedStaleRuntimeErrorOnNewTimeout()
    {
        var delayTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        viewModel.TrackPowerTimeoutDelayAsync = _ => delayTcs.Task;
        const string staleError = "Track power error: earlier UDP timeout";

        // Earlier error suppressed by confirmed X-Bus recovery.
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = staleError
        }));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = true,
            HasSeenSuccessfulConnection = true,
            StatusText = staleError
        }));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.False);

        // Next power-off command times out while runtime still retains old StatusText.
        var expiredSync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.TrackPowerSwitchSyncRequested += (_, _) => expiredSync.TrySetResult();
        await viewModel.SetTrackPowerCommand.ExecuteAsync(false).ConfigureAwait(false);
        delayTcs.SetResult();
        await expiredSync.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.True);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Power off not confirmed"));
            Assert.That(viewModel.Z21StatusTooltipText, Does.Not.Contain(staleError));
            Assert.That(viewModel.Z21StatusAccessibleName, Does.Not.Contain(staleError));
        }
    }

    [Test]
    public async Task HasTrackPowerCommandError_ClearsWhenConfirmedBroadcastUpdatesPowerState()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));

        // Command fails -> error flag is raised.
        const string errorStatus = "Track power error: UDP timeout";
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            HasSeenSuccessfulConnection = true,
            StatusText = errorStatus
        }));
        Assert.That(viewModel.HasTrackPowerCommandError, Is.True);

        // Retry succeeds and X-Bus broadcast updates IsTrackPowerOn without clearing StatusText.
        await viewModel.SetTrackPowerCommand.ExecuteAsync(true).ConfigureAwait(false);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = true,
            HasSeenSuccessfulConnection = true,
            StatusText = errorStatus
        }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HasTrackPowerCommandError, Is.False);
            Assert.That(viewModel.Z21StatusDisplayText, Is.EqualTo("Connected"));
            Assert.That(viewModel.Z21StatusTooltipText, Is.EqualTo("Connected"));
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
        }
    }

    private static MobaRuntimeSnapshot CreateSnapshot(bool isConnected, bool trackPowerOn) => new()
    {
        IsConnected = isConnected,
        IsTrackPowerOn = trackPowerOn,
        IsZ21Connecting = false,
        HasSeenSuccessfulConnection = isConnected,
        StatusText = isConnected ? "Connected" : "Disconnected"
    };

    private static Mock<IMobaRuntime> CreateRuntimeMock()
    {
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        runtime.Setup(value => value.SetTrackPowerAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return runtime;
    }

    private MainWindowViewModel CreateViewModel(
        Mock<IMobaRuntime> runtime,
        EventBus eventBus,
        UiSettings? uiSettings = null,
        Moba.SharedUI.Interface.IDialogService? dialogService = null)
    {
        var dispatcher = ImmediateUiDispatcher.Instance;
        var session = TestSolutionSessions.Create(new Solution(), dispatcher, runtime.Object);
        var settingsPage = TestSettingsPages.Create(uiSettings ?? new UiSettings(), dispatcher);
        var trainsPage = _rollingStockPages.GetTrainsPage(session, runtime.Object, null);
        var gateway = new LocalRuntimeCommandGateway(runtime.Object);
        return new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            gateway,
            eventBus,
            settingsPage,
            trainsPage,
            _rollingStockPages.GetStationsPage(session, runtime.Object, eventBus),
            _rollingStockPages.GetJourneysPage(session, gateway, dispatcher),
            _rollingStockPages.GetProjectDiagnostics(session, trainsPage),
            _rollingStockPages.GetSystemStatus(eventBus, session, settingsPage),
            session,
            NullLogger<MainWindowViewModel>.Instance,
            dialogService ?? new NullDialogService());
    }
}
