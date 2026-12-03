// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Model;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Service;
using Moba.Test.Helpers;
using Moq;

[TestFixture]
internal sealed class OperatingStateEvaluatorTests
{
    [TestCase("Speech: Unavailable")]
    [TestCase("Speech: Check Failed")]
    public void UnavailableSpeechDegradesTheConnectedOperatingState(string speechStatus)
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            SpeechHealthStatus = speechStatus
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.Degraded));
            Assert.That(presentation.DetailText, Does.Contain("Speech provider unavailable"));
        }
    }

    [Test]
    public void Evaluate_ReturnsFailSafe_WhenConnectionLostAfterSuccessfulConnect()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = false,
            HasSeenSuccessfulZ21Connection = true,
            IsZ21Connecting = false,
            LastFailSafeReason = "Unexpected loss of the Z21 connection."
        });

        Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.FailSafe));
        Assert.That(presentation.IsFailSafeActive, Is.True);
        Assert.That(presentation.ShowInfoBar, Is.True);
    }

    [Test]
    public void Evaluate_ReturnsFailSafeRequiringOperatorRelease_WhenReconnectedWithOperatorAckLatched()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            HasSeenSuccessfulZ21Connection = true,
            IsOperatorAckRequired = true
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.FailSafe));
            Assert.That(presentation.Text, Is.EqualTo("Fail-Safe Active"));
            Assert.That(presentation.DetailText, Is.EqualTo("Connection recovered. Explicit operator release is required."));
            Assert.That(presentation.ShowInfoBar, Is.True);
            Assert.That(presentation.InfoBarTitle, Is.EqualTo("Fail-safe mode active"));
            Assert.That(presentation.InfoBarMessage, Does.Contain("Critical control actions remain blocked"));
            Assert.That(presentation.IsFailSafeActive, Is.True);
            Assert.That(presentation.IsOperationalControlEnabled, Is.False);
        }
    }

    [Test]
    public void Evaluate_ReturnsDegraded_WhenRestApiUnreachable()
    {
        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = true,
            AutoStartWebApp = true,
            RestApiIsReachable = false
        });

        Assert.That(presentation.State, Is.EqualTo(OperatingStateKind.Degraded));
        Assert.That(presentation.DetailText, Does.Contain("REST API not reachable"));
    }

    [Test]
    public async Task MainWindowViewModel_UpdatesOperatingStateAccessibleNameAndReleasesLatchedFailSafe()
    {
        using var rollingStockPages = new TestRollingStockPages();
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        runtime.Setup(value => value.AcknowledgeFailSafeAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var dispatcher = ImmediateUiDispatcher.Instance;
        var session = TestSolutionSessions.Create(new Solution(), dispatcher, runtime.Object);
        var uiSettings = new UiSettings();
        uiSettings.Application.AutoStartWebApp = false;
        var settingsPage = TestSettingsPages.Create(uiSettings, dispatcher);
        var trainsPage = rollingStockPages.GetTrainsPage(session, runtime.Object, null);
        var gateway = new LocalRuntimeCommandGateway(runtime.Object);
        var viewModel = new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            gateway,
            eventBus,
            settingsPage,
            trainsPage,
            rollingStockPages.GetStationsPage(session, runtime.Object, eventBus),
            rollingStockPages.GetJourneysPage(session, gateway, dispatcher),
            rollingStockPages.GetProjectDiagnostics(session, trainsPage),
            rollingStockPages.GetSystemStatus(eventBus, session, settingsPage),
            session,
            NullLogger<MainWindowViewModel>.Instance,
            new NullDialogService());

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
}
