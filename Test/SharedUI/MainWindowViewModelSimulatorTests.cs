// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using System.Globalization;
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
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: false, fromSimulator: true)));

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
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true)));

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
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);
        var simulated = SelectedId(session);
        var announcements = new List<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.Z21SimulatorAnnouncement))
            {
                announcements.Add(viewModel.Z21SimulatorAnnouncement);
            }
        };

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(simulated, isConnected: true, fromSimulator: true)));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(simulated, isConnected: true, fromSimulator: true)));
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(simulated, isConnected: false, fromSimulator: true)));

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
    public static void SelectingTheSimulatedProject_AnnouncesNothing_UntilItsOwnRuntimeReportsTheConnection()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21, secondProjectZ21: Simulator);
        var real = SelectedId(session);
        var simulated = session.SolutionViewModel!.Projects[1].Model.Id;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(real, isConnected: true)));

        // The selection changes before the runtime of the new project publishes its snapshot: the connected state
        // still belongs to the real Z21 and must not be called simulated.
        session.SelectedProject = session.SolutionViewModel.Projects[1];
        var afterSelection = (viewModel.Z21SimulatorAnnouncement, viewModel.Z21StatusAccessibleName, viewModel.IsSimulatedZ21Selected);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(simulated, isConnected: false, fromSimulator: true)));
        var whileConnecting = viewModel.Z21SimulatorAnnouncement;
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(simulated, isConnected: true, fromSimulator: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterSelection.Z21SimulatorAnnouncement, Is.Empty);
            Assert.That(afterSelection.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
            Assert.That(afterSelection.IsSimulatedZ21Selected, Is.True, "The assignment is known at once; the connection is not.");
            Assert.That(whileConnecting, Is.Empty);
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.EqualTo(MainWindowViewModel.SimulatedZ21ConnectedAnnouncement));
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Simulated Z21, no hardware: Connected"));
        }
    }

    [Test]
    public static void AConnectedSnapshotOfAnotherProject_IsNeverAnnouncedAsSimulated()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator, secondProjectZ21: RealZ21);
        var real = session.SolutionViewModel!.Projects[1].Model.Id;

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(real, isConnected: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.Empty);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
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

    [Test]
    public static void AConnectionThatDoesNotIdentifyAsTheSimulator_IsNotAnnouncedAsSimulated()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.Empty);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
        }
    }

    [Test]
    public static void ARealZ21ReportingTheSimulatorsSerialNumber_IsNotCalledSimulated()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true, fromSimulator: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Connected, Is.False);
            Assert.That(viewModel.Z21SimulatorAnnouncement, Is.Empty);
            Assert.That(viewModel.ShowSimulatedZ21Tag, Is.False);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Z21: Connected"));
        }
    }

    [Test]
    public static void BeforeTheSerialNumberArrives_TheSimulatedConnectionIsAlreadyNamedSimulated()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, Simulator);

        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true, serialNumber: "-")));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.IsSimulatedZ21Connected, Is.True);
            Assert.That(viewModel.ShowSimulatedZ21Tag, Is.True);
            Assert.That(viewModel.Z21StatusAccessibleName, Is.EqualTo("Simulated Z21, no hardware: Connected"));
        }
    }

    [Test]
    [TestCase("-")]
    [TestCase("21021")]
    public static void EditingAConnectedRealProjectToTheSimulatorAddress_WaitsForTheNewRuntimesSnapshot(string serialNumber)
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, eventBus, session) = Create(pages, Z21TransportMode.SimulatorEnabled, RealZ21);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true, serialNumber: serialNumber)));

        session.SelectedProject!.Z21IpAddress = Simulator;
        var beforeNewSnapshot = (viewModel.IsSimulatedZ21Connected, viewModel.Z21SimulatorAnnouncement);
        eventBus.Publish(new RuntimeSnapshotChangedEvent(Snapshot(SelectedId(session), isConnected: true, fromSimulator: true)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(beforeNewSnapshot.IsSimulatedZ21Connected, Is.False);
            Assert.That(beforeNewSnapshot.Z21SimulatorAnnouncement, Is.Empty);
            Assert.That(viewModel.IsSimulatedZ21Connected, Is.True);
        }
    }

    private static Guid SelectedId(SolutionSession session) => session.SelectedProject!.Model.Id;

    private static MobaRuntimeSnapshot Snapshot(
        Guid projectId, bool isConnected, bool fromSimulator = false, string? serialNumber = null)
    {
        var simulatedSerialNumber = SimulatedZ21Device.SerialNumber.ToString(CultureInfo.InvariantCulture);
        return new MobaRuntimeSnapshot
        {
            ProjectId = projectId,
            SerialNumber = serialNumber ?? (fromSimulator ? simulatedSerialNumber : "1001"),
            IsConnected = isConnected,
            IsZ21Connecting = false,
            HasSeenSuccessfulConnection = isConnected,
            StatusText = isConnected ? "Connected" : "Disconnected"
        };
    }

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
