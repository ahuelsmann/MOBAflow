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
    public void TrackPowerPillPropertiesFollowRuntimeSnapshots()
    {
        var runtime = CreateRuntimeMock();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var viewModel = CreateViewModel(runtime, eventBus);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.Unknown));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: N/A"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: false)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.Off));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: Off"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uE945"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: Off"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(CreateSnapshot(isConnected: true, trackPowerOn: true)));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.On));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Power: On"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uE945"));
            Assert.That(viewModel.TrackPowerAccessibleName, Is.EqualTo("Track power: On"));
        }

        eventBus.Publish(new RuntimeSnapshotChangedEvent(new MobaRuntimeSnapshot
        {
            IsConnected = true,
            IsTrackPowerOn = false,
            IsShortCircuitActive = true,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = true,
            StatusText = "Short circuit"
        }));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.TrackPowerState, Is.EqualTo(TrackPowerStateKind.ShortCircuit));
            Assert.That(viewModel.TrackPowerStatusText, Is.EqualTo("Short Circuit"));
            Assert.That(viewModel.TrackPowerIconGlyph, Is.EqualTo("\uEA39"));
            Assert.That(viewModel.TrackPowerAccessibleName, Does.Contain("Short circuit"));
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

    private MainWindowViewModel CreateViewModel(Mock<IMobaRuntime> runtime, EventBus eventBus, UiSettings? uiSettings = null)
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
            new NullDialogService());
    }
}
