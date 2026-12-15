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

/// <summary>
/// The status bar tells apart the simulated Z21 and a real command station, names it first for screen readers,
/// announces a simulated connection politely and shows when real Z21 command stations are blocked (#476).
/// </summary>
[TestFixture]
internal static class MainWindowViewModelSimulatorTests
{
    private const string Simulator = "192.0.2.21";
    private const string RealZ21 = "192.168.0.111";

    [Test]
    public static void AProjectOnTheSimulatedZ21_ShowsTheSimulatedTag_AndNamesItFirstForScreenReaders()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, _) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(isConnected: false)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.True);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Simulated Z21, no hardware: Disconnected"));
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.False);
        }
    }

    [Test]
    public static void AProjectOnARealZ21_ShowsNoSimulatedTag()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, _) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21);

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
    public static void WithoutTheSimulator_TheSimulatorAddressIsNotCalledSimulated(Z21TransportMode? mode)
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, _, _) = Create(pages, mode, Simulator);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False, "The address is blocked, so nothing is simulated.");
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.False);
        }
    }

    [Test]
    public static void ConnectingTheSimulatedZ21_AnnouncesItOnce_AndADisconnectClearsTheAnnouncement()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, _) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);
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
    public static void SimulatorOnlyMode_ShowsThatRealZ21CommandStationsAreBlocked()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, _, _) = Create(pages, Z21TransportMode.SimulatorOnly, RealZ21);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatorOnlyMode, Is.True);
            Assert.That(MainWindowViewModel.SimulatorOnlyTagText, Is.EqualTo("Simulator-only mode – real Z21 blocked"));
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.False);
        }
    }

    [TestCase(Z21TransportMode.SimulatorEnabled, true)]
    [TestCase(Z21TransportMode.SimulatorOnly, false)]
    public static void TheSimulatedTagGivesWayToTheSimulatorOnlyTag(Z21TransportMode mode, bool showsSimulatedTag)
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, _, _) = Create(pages, mode, Simulator);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Selected, Is.True);
            Assert.That(viewModel.ShowSimulatedZ21Tag, Is.EqualTo(showsSimulatedTag));
        }
    }

    [Test]
    public static void SelectingAProjectOnTheSimulatedZ21_WhileConnected_AnnouncesIt()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21, secondProjectZ21: Simulator);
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
    public static void TheTagFollowsTheSelectedProject_AndItsZ21Address()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, _, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21, secondProjectZ21: Simulator);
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

    private static (MainWindowViewModel ViewModel, EventBus EventBus, SolutionSession Session) Create(
        TestRollingStockPages pages, Z21TransportMode? mode, string firstProjectZ21, string secondProjectZ21 = "")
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
        var trainsPage = pages.GetTrainsPage(session, runtime.Object, null);
        var gateway = new LocalRuntimeCommandGateway(runtime.Object);
        var viewModel = new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            gateway,
            eventBus,
            settingsPage,
            trainsPage,
            pages.GetStationsPage(session, runtime.Object, eventBus),
            pages.GetJourneysPage(session, gateway, dispatcher),
            pages.GetProjectDiagnostics(session, trainsPage),
            pages.GetSystemStatus(eventBus, session, settingsPage),
            session,
            NullLogger<MainWindowViewModel>.Instance,
            new NullDialogService(),
            z21TransportPolicy: mode is { } known ? new Z21TransportPolicy(known) : null);
        return (viewModel, eventBus, session);
    }
}
