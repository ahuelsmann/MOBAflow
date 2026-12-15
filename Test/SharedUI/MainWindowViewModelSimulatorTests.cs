// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Model;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Service;
using Moba.Test.Helpers;
using Moq;

using System.Diagnostics.CodeAnalysis;

/// <summary>
/// The status bar tells apart the simulated Z21 and a real command station, names it first for screen readers,
/// announces a simulated connection politely and shows when real Z21 command stations are blocked (#476).
/// </summary>
[TestFixture]
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "NUnit creates this fixture through reflection.")]
internal sealed partial class MainWindowViewModelSimulatorTests : IDisposable
{
    private const string Simulator = "192.0.2.21";
    private const string RealZ21 = "192.168.0.111";
    private readonly TestRollingStockPages _rollingStockPages = new();

    [TearDown]
    public void Dispose()
    {
        _rollingStockPages.Dispose();
        GC.SuppressFinalize(this);
    }

    [Test]
    public void AProjectOnTheSimulatedZ21_ShowsTheSimulatedTag_AndNamesItFirstForScreenReaders()
    {
        var (viewModel, eventBus, _) = Create(Z21TransportMode.SimulatorEnabled, Simulator);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: false)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.True);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Simulated Z21, no hardware: Disconnected"));
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.False);
        }
    }

    [Test]
    public void AProjectOnARealZ21_ShowsNoSimulatedTag()
    {
        var (viewModel, eventBus, _) = Create(Z21TransportMode.SimulatorEnabled, RealZ21);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.Empty, "A real connection keeps its existing announcement.");
        }
    }

    [TestCase(Z21TransportMode.Off)]
    [TestCase(null)]
    public void WithoutTheSimulator_TheSimulatorAddressIsNotCalledSimulated(Z21TransportMode? mode)
    {
        var (viewModel, _, _) = Create(mode, Simulator);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False, "The address is blocked, so nothing is simulated.");
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.False);
        }
    }

    [Test]
    public void ConnectingTheSimulatedZ21_AnnouncesItOnce_AndADisconnectClearsTheAnnouncement()
    {
        var (viewModel, eventBus, _) = Create(Z21TransportMode.SimulatorEnabled, Simulator);
        var announcements = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Z21SimulatorAnnouncement))
            {
                announcements.Add(viewModel.Z21SimulatorAnnouncement);
            }
        };

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: true)));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: true)));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: false)));

        Assert.That(announcements, Is.EqualTo(new[] { "Simulated Z21 connected. No hardware is used.", string.Empty }));
    }

    [Test]
    public void SimulatorOnlyMode_ShowsThatRealZ21CommandStationsAreBlocked()
    {
        var (viewModel, _, _) = Create(Z21TransportMode.SimulatorOnly, RealZ21);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.True);
            Assert.That(MainWindowViewModel.SimulatorOnlyTagText, Is.EqualTo("Simulator-only mode – real Z21 blocked"));
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False);
        }
    }

    [TestCase(Z21TransportMode.SimulatorEnabled, true)]
    [TestCase(Z21TransportMode.SimulatorOnly, false)]
    public void TheSimulatedTagGivesWayToTheSimulatorOnlyTag(Z21TransportMode mode, bool showsSimulatedTag)
    {
        var (viewModel, _, _) = Create(mode, Simulator);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.True);
            Assert.That(viewModel.ShowSimulatedZ21Tag, Is.EqualTo(showsSimulatedTag));
        }
    }

    [Test]
    public void SelectingAProjectOnTheSimulatedZ21_WhileConnected_AnnouncesIt()
    {
        var (viewModel, eventBus, session) = Create(Z21TransportMode.SimulatorEnabled, RealZ21, secondProjectZ21: Simulator);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: true)));
        var beforeSelection = viewModel.Z21SimulatorAnnouncement;

        session.SelectedProject = session.SolutionViewModel!.Projects[1];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(beforeSelection, Is.Empty);
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.EqualTo(MainWindowViewModel.SimulatedZ21ConnectedAnnouncement));
        }
    }

    [Test]
    public void TheTagFollowsTheSelectedProject_AndItsZ21Address()
    {
        var (viewModel, _, session) = Create(Z21TransportMode.SimulatorEnabled, RealZ21, secondProjectZ21: Simulator);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        var afterSelection = viewModel.IsSimulatedZ21Selected;
        session.SelectedProject.Z21IpAddress = RealZ21;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterSelection, Is.True);
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False);
            Assert.That(changes.Count(name => name == nameof(MainWindowViewModel.IsSimulatedZ21Selected)), Is.EqualTo(2));
            Assert.That(changes, Does.Contain(nameof(MainWindowViewModel.Z21StatusAccessibleName)));
        }
    }

    private static MobaRuntimeSnapshot Snapshot(bool isConnected) => new()
    {
        IsConnected = isConnected,
        IsZ21Connecting = false,
        HasSeenSuccessfulConnection = isConnected,
        StatusText = isConnected ? "Connected" : "Disconnected"
    };

    private (MainWindowViewModel ViewModel, EventBus EventBus, SolutionSession Session) Create(
        Z21TransportMode? mode, string firstProjectZ21, string secondProjectZ21 = "")
    {
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var dispatcher = ImmediateUiDispatcher.Instance;
        var solution = new Solution
        {
            Projects =
            [
                new Project { Name = "Station", Z21 = { IpAddress = firstProjectZ21 } },
                new Project { Name = "Yard", Z21 = { IpAddress = secondProjectZ21 } }
            ]
        };
        var session = TestSolutionSessions.Create(solution, dispatcher, runtime.Object);
        session.SelectedProject = session.SolutionViewModel!.Projects[0];
        var settingsPage = TestSettingsPages.Create(new UiSettings(), dispatcher);
        var trainsPage = _rollingStockPages.GetTrainsPage(session, runtime.Object, null);
        var gateway = new LocalRuntimeCommandGateway(runtime.Object);
        var viewModel = new MainWindowViewModel(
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
            new NullDialogService(),
            z21TransportPolicy: mode is { } known ? new Z21TransportPolicy(known) : null);
        return (viewModel, eventBus, session);
    }
}
