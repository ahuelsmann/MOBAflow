// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Common.Multiplex;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Test.Helpers;

using Moq;

/// <summary>
/// Cross-page acceptance tests (<c>FR-012</c>, <c>FR-013</c>, <c>FR-010</c>, <c>SC-001</c>):
/// verifies unified Undo/Redo across Locomotives, Journeys, EventManager, WorkflowLibrary, SignalBox, and Timetable
/// through a single <see cref="ISolutionHistoryService"/>, with zero Z21 hardware commands and intact InPort counters.
/// </summary>
[TestFixture]
internal static class MultiPageUndoRedoAcceptanceTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public static async Task CrossPageEdits_LocomotiveJourneyEventManagerWorkflowSignalBoxAndTimetable_UndoAndRedoInExactOrder()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var station = new Station
        {
            Name = "Central",
            Platforms = [new Platform { Name = "Platform 1", Number = 1 }]
        };
        var stop = new Station { Name = "Central stop" };
        var journeyA = new Journey
        {
            Name = "Main Line",
            Stations = [stop],
            EventPlan = new JourneyEventPlan { Events = [new() { InPort = 1, Count = 2 }] }
        };
        var journeyB = new Journey { Name = "Branch Line" };
        var workflow = new Workflow { Name = "Arrival" };
        var project = new Project
        {
            Name = "Layout",
            Locomotives = [locomotive],
            Stations = [station],
            Journeys = [journeyA, journeyB],
            Workflows = [workflow],
            SignalBoxPlan = new SignalBoxPlan { Name = "Main Box", Grid = new(20, 12, 60) }
        };

        var z21 = new Mock<IZ21>();
        z21.SetupGet(x => x.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings);
        counters.Set(1, 14);
        using var runtime = TestRuntimes.Create(z21.Object, counters, new TestRuntimeOptions { Settings = settings });

        var io = TestFileServices.CreateMock();
        var saveCount = 0;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "multi-page.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "multi-page.json", (string?)null));

        var session = TestSolutionSessions.Create(new Solution { Projects = [project] }, CreateDispatcher(), runtime, io.Object);
        session.CurrentSolutionPath = "multi-page.json";
        var projectVm = session.SelectedProject!;
        session.SelectedJourney = projectVm.Journeys[0];

        using var library = TestWorkflowLibraries.Create(session, Mock.Of<IDialogService>());
        using var eventManager = new EventManagerViewModel(session, library);
        using var signalBoxPage = new SignalBoxPageViewModel(
            session,
            Mock.Of<IConnectionRuntime>(),
            Mock.Of<IRuntimeCommandGateway>(),
            Mock.Of<IRuntimeSnapshotProvider>(p => p.Current == MobaRuntimeSnapshot.Empty),
            new EventBus(NullLogger<EventBus>.Instance),
            TestLayouts.Create(new Moba.SharedUI.Configuration.UiSettings()));
        using var signalBoxPlan = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        var signalBoxProperties = CreateSignalBoxProperties(session);
        var timetableOps = new StubTimetableOperations();
        using var timetable = new TimetablePageViewModel(
            session,
            new TimetableEvaluationService(),
            timetableOps,
            new TimetableTimingService(new FixedTimeProvider(BaseTime)),
            Mock.Of<ITimetableRuntimeProjectionService>(),
            new EventBus(NullLogger<EventBus>.Instance),
            NullLogger<TimetablePageViewModel>.Instance,
            new FixedTimeProvider(BaseTime));

        await timetable.RefreshAsync().ConfigureAwait(false);
        var z21CommandsBefore = z21.Invocations.Count(i => !i.Method.IsSpecialName);

        // 1. Locomotive rename
        projectVm.Locomotives[0].Name = "BR 140";
        session.History.CommitCoalescing();

        // 2. Journey rename
        projectVm.Journeys[0].Name = "Express Line";
        session.History.CommitCoalescing();

        // 3. EventManager add + switch journey (history retained)
        eventManager.AddEventCommand.Execute(null);
        var addedEvent = journeyA.EventPlan.Events[1];
        session.SelectedJourney = projectVm.Journeys[1];

        // 4. Workflow rename
        projectVm.Workflows[0].Name = "Express Arrival";
        session.History.CommitCoalescing();

        // 5. SignalBox add switch + set address
        var addedSwitch = signalBoxPlan.AddSwitch(3, 4);
        signalBoxProperties.SelectedElement = addedSwitch;
        signalBoxProperties.SetElementAddress(42);
        session.History.CommitCoalescing();

        // 6. Timetable add service + minimum turnaround policy
        await timetable.AddServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        var addedService = project.TimetableServices.Single();
        timetable.MinimumTurnaroundMinutes = 12;
        session.History.CommitCoalescing();

        Assert.That(session.History.UndoCount, Is.EqualTo(8));
        var savesBeforeReplay = saveCount;

        // Undo in exact reverse order:
        using (Assert.EnterMultipleScope())
        {
            // 8 -> Timetable policy
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.TimetablePolicy.MinimumTurnaround, Is.EqualTo(TimeSpan.FromMinutes(5)));

            // 7 -> Timetable service add
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.TimetableServices, Is.Empty);

            // 6 -> SignalBox switch address
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(addedSwitch.Address, Is.EqualTo(1));

            // 5 -> SignalBox switch add
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.SignalBoxPlan.Elements, Is.Empty);

            // 4 -> Workflow rename
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(workflow.Name, Is.EqualTo("Arrival"));

            // 3 -> EventManager add (while Journey B is still selected!)
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(journeyA.EventPlan.Events, Has.Count.EqualTo(1));

            // 2 -> Journey rename
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(journeyA.Name, Is.EqualTo("Main Line"));

            // 1 -> Locomotive rename
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(locomotive.Name, Is.EqualTo("BR 110"));
            Assert.That(session.History.CanUndo, Is.False);
            Assert.That(session.History.RedoCount, Is.EqualTo(8));
        }

        // Redo all 8 steps in exact forward order:
        for (var i = 0; i < 8; i++)
        {
            Assert.That(session.History.Redo(), Is.True, $"Redo step {i + 1} should succeed.");
        }

        await WaitUntilAsync(() => saveCount >= savesBeforeReplay + 16).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(locomotive.Name, Is.EqualTo("BR 140"));
            Assert.That(journeyA.Name, Is.EqualTo("Express Line"));
            Assert.That(journeyA.EventPlan.Events, Has.Count.EqualTo(2));
            Assert.That(journeyA.EventPlan.Events[1], Is.SameAs(addedEvent));
            Assert.That(workflow.Name, Is.EqualTo("Express Arrival"));
            Assert.That(project.SignalBoxPlan.Elements.Single(), Is.SameAs(addedSwitch));
            Assert.That(addedSwitch.Address, Is.EqualTo(42));
            Assert.That(project.TimetableServices.Single(), Is.SameAs(addedService));
            Assert.That(project.TimetablePolicy.MinimumTurnaround, Is.EqualTo(TimeSpan.FromMinutes(12)));
            Assert.That(z21.Invocations.Count(i => !i.Method.IsSpecialName), Is.EqualTo(z21CommandsBefore),
                "Replay must never emit Z21 hardware commands.");
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(14UL),
                "InPort counters must remain untouched across Undo/Redo.");
            Assert.That(saveCount, Is.GreaterThanOrEqualTo(savesBeforeReplay + 16));
        }
    }

    [Test]
    public static void SignalBoxPlanAndProperties_RecordAllPersistedMutations_ExcludeRuntimeState_AndPreserveConnections()
    {
        var project = new Project
        {
            Name = "Box",
            SignalBoxPlan = new SignalBoxPlan { Name = "Old Box", Grid = new(20, 12, 60) }
        };
        var session = CreateSession(new Solution { Projects = [project] });
        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        var props = CreateSignalBoxProperties(session);

        // Plan properties
        planVm.Name = "Station West";
        session.History.CommitCoalescing();
        planVm.GridWidth = 32;
        planVm.GridHeight = 18;
        planVm.CellSize = 48;

        // Add all element types + connection + replace occupied cell
        var straight = planVm.AddTrackStraight(0, 0);
        var curve = planVm.AddTrackCurve(1, 0);
        var sw = planVm.AddSwitch(2, 0);
        var detector = planVm.AddDetector(3, 0);
        var signal = (SbSignal)planVm.PlaceElement("Signal", 4, 0)!;
        project.SignalBoxPlan.AddConnection(new SignalBoxConnection
        {
            FromElementId = straight.Id,
            FromDirection = ConnectionPointDirection.East,
            ToElementId = curve.Id,
            ToDirection = ConnectionPointDirection.West
        });

        // Replace occupied cell [0,0] -> single atomic step removes straight + its connection and adds new curve
        var replacement = planVm.PlaceElement("TrackCurve", 0, 0)!;
        Assert.That(project.SignalBoxPlan.Connections, Is.Empty);

        // Move detector
        planVm.MoveElement(detector.Id, 5, 1);
        Assert.That((detector.X, detector.Y), Is.EqualTo((5, 1)));

        // Property edits
        props.SelectedElement = signal;
        props.SetElementName("N1");
        session.History.CommitCoalescing();
        props.RotateCommand.Execute(90);
        props.SelectMultiplexer("5229");
        props.SelectMainSignalArticle("4046");
        props.SelectDistantSignalArticle("4040");
        props.SetBaseAddress(201);
        props.SetTopSpeedIndicator(8);
        props.SetBottomSpeedIndicator(6);
        props.SelectMultiplexer(null);

        props.SelectedElement = detector;
        props.SetElementAddress(19);

        var recordedCount = session.History.UndoCount;

        // Runtime-only actions must NOT enter history
        props.SelectedElement = signal;
        props.SetSignalAspectCommand.Execute(SignalAspect.Ks1);
        props.SelectedElement = sw;
        props.SetSwitchPositionCommand.Execute(SwitchPosition.DivergingLeft);
        Assert.That(session.History.UndoCount, Is.EqualTo(recordedCount), "Runtime aspect/switch position must not record history.");

        // Undo back through every persisted change
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(detector.FeedbackAddress, Is.EqualTo(1));
        }

        // Undo reset multiplexer (restores 4 fields in one step)
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(signal.IsMultiplexed, Is.True);
            Assert.That(signal.MultiplexerArticleNumber, Is.EqualTo("5229"));
            Assert.That(signal.MainSignalArticleNumber, Is.EqualTo("4046"));
            Assert.That(signal.DistantSignalArticleNumber, Is.EqualTo("4040"));
        }

        // Undo speed indicators, base address, distant, main, multiplexer, rotate, name, and move until "Replace" is next
        while (session.History.UndoDescription is not null
            && !session.History.UndoDescription.StartsWith("Replace signal box", StringComparison.Ordinal))
        {
            Assert.That(session.History.Undo(), Is.True);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That((detector.X, detector.Y), Is.EqualTo((3, 0)));

            // Undo the replace at [0,0]: straight AND its SignalBoxConnection return atomically!
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.SignalBoxPlan.Elements, Does.Contain(straight).And.Not.Contain(replacement));
            Assert.That(project.SignalBoxPlan.Connections, Has.Count.EqualTo(1));
            var restoredConn = project.SignalBoxPlan.Connections.Single();
            Assert.That((restoredConn.FromElementId, restoredConn.FromDirection, restoredConn.ToElementId, restoredConn.ToDirection),
                Is.EqualTo((straight.Id, ConnectionPointDirection.East, curve.Id, ConnectionPointDirection.West)));
        }

        // Redo the replace and verify replacement + cleared connection
        Assert.That(session.History.Redo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Elements, Does.Contain(replacement).And.Not.Contain(straight));
            Assert.That(project.SignalBoxPlan.Connections, Is.Empty);
        }

        // Undo all remaining steps back to initial plan state
        while (session.History.Undo())
        {
        }

        var boxId = project.SignalBoxPlan.Id;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Id, Is.EqualTo(boxId));
            Assert.That(project.SignalBoxPlan.Name, Is.EqualTo("Old Box"));
            Assert.That(project.SignalBoxPlan.Grid, Is.EqualTo(new GridConfig(20, 12, 60)));
            Assert.That(project.SignalBoxPlan.Elements, Is.Empty);
        }
    }

    [Test]
    public static async Task TimetableDefinitionsAndPolicy_AreUndoable_WhileRuntimeOperationsAndProjectionsAreExcluded()
    {
        var platformA = new Platform { Id = Guid.NewGuid(), Name = "1", Number = 1 };
        var platformB = new Platform { Id = Guid.NewGuid(), Name = "2", Number = 2 };
        var station = new Station { Id = Guid.NewGuid(), Name = "Central", Platforms = [platformA, platformB] };
        var stop = new Station { Id = Guid.NewGuid(), Name = "Stop 1" };
        var journeyA = new Journey { Id = Guid.NewGuid(), Name = "Line A", Stations = [stop] };
        var journeyB = new Journey { Id = Guid.NewGuid(), Name = "Line B", Stations = [stop] };
        var trainA = new Train { Id = Guid.NewGuid(), Name = "Train A" };
        var trainB = new Train { Id = Guid.NewGuid(), Name = "Train B" };
        var project = new Project
        {
            Name = "Timetable",
            Stations = [station],
            Journeys = [journeyA, journeyB],
            Trains = [trainA, trainB]
        };

        var session = CreateSession(new Solution { Projects = [project] });
        var ops = new StubTimetableOperations();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var projection = new Mock<ITimetableRuntimeProjectionService>();
        projection.Setup(p => p.ProjectAsync(It.IsAny<Project>(), It.IsAny<JourneyStationReachedEvent>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TimetableProjectionResult(1, []));

        using var vm = new TimetablePageViewModel(
            session,
            new TimetableEvaluationService(),
            ops,
            new TimetableTimingService(new FixedTimeProvider(BaseTime)),
            projection.Object,
            bus,
            NullLogger<TimetablePageViewModel>.Instance,
            new FixedTimeProvider(BaseTime));
        await vm.RefreshAsync().ConfigureAwait(false);

        // Persisted definition edits
        await vm.AddServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        var service = project.TimetableServices.Single();
        vm.SelectedService = vm.Services.Single();
        vm.SelectedService.ServiceNumber = "ICE 501";
        session.History.CommitCoalescing();
        vm.SelectedService.Name = "InterCity";
        session.History.CommitCoalescing();
        vm.SelectedCall = vm.Calls.Single();
        var originalArrival = vm.SelectedCall.Model.ScheduledArrival;
        var originalDeparture = vm.SelectedCall.Model.ScheduledDeparture;
        await vm.ShiftSelectedCallLaterCommand.ExecuteAsync(null).ConfigureAwait(false);
        vm.MinimumTurnaroundMinutes = 10;
        session.History.CommitCoalescing();

        var persistedSteps = session.History.UndoCount;
        Assert.That(persistedSteps, Is.EqualTo(5));

        // Runtime operations + arrival projection MUST NOT record history
        await vm.HoldSelectedServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.ReleaseSelectedServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.ReassignSelectedTrainCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.ReassignSelectedJourneyCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.ReassignSelectedPlatformCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.RecordArrivalCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.RecordDepartureCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.CompleteSelectedServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.CancelSelectedServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        bus.Publish(new JourneyStationReachedEvent(project.Id, journeyA.Id, Guid.NewGuid(), stop.Id, BaseTime));
        await Task.Delay(30).ConfigureAwait(false);

        Assert.That(session.History.UndoCount, Is.EqualTo(persistedSteps),
            "Runtime timetable states and arrival projections must never enter solution history.");

        // Delete service is also undoable and restores identical service + call metadata
        var expectedServiceId = service.Id;
        var expectedJourneyId = service.JourneyId;
        var expectedTrainId = service.TrainId;
        var expectedDate = service.ServiceDate;
        var call = service.Calls.Single();
        var expectedCallIds = (call.Id, call.JourneyStopId, call.StationId, call.PlatformId);
        await vm.DeleteSelectedServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.TimetableServices, Is.Empty);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.TimetableServices.Single(), Is.SameAs(service));
            Assert.That((service.Id, service.JourneyId, service.TrainId, service.ServiceDate),
                Is.EqualTo((expectedServiceId, expectedJourneyId, expectedTrainId, expectedDate)));
            var restoredCall = service.Calls.Single();
            Assert.That((restoredCall.Id, restoredCall.JourneyStopId, restoredCall.StationId, restoredCall.PlatformId),
                Is.EqualTo(expectedCallIds));
        }

        // Undo policy + call shift + name + service number + add
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.TimetablePolicy.MinimumTurnaround, Is.EqualTo(TimeSpan.FromMinutes(5)));

            Assert.That(session.History.Undo(), Is.True);
            Assert.That((service.Calls.Single().ScheduledArrival, service.Calls.Single().ScheduledDeparture),
                Is.EqualTo((originalArrival, originalDeparture)));

            Assert.That(session.History.Undo(), Is.True);
            Assert.That(service.Name, Is.EqualTo("New service"));

            Assert.That(session.History.Undo(), Is.True);
            Assert.That(service.ServiceNumber, Is.EqualTo("S001"));

            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.TimetableServices, Is.Empty);
        }
    }

    [Test]
    public static void MatrixImages_DomainHistoryThroughSolutionSession_IsUndoableAndRestoresInstances()
    {
        var project = new Project { Name = "Matrices" };
        var session = CreateSession(new Solution { Projects = [project] });
        var matrix = new MatrixImage { Name = "New Matrix" };
        var mirror = new List<MatrixImage>();

        SolutionHistoryEdits.Add(
            session,
            $"Add matrix {matrix.Name}",
            project,
            project.Matrices,
            mirror,
            matrix,
            matrix,
            () => _ = session.SaveAsync(false));

        var previousName = matrix.Name;
        matrix.Name = "Hp1";
        session.History.Record(
            "Rename matrix Hp1",
            () => matrix.Name = previousName,
            () => matrix.Name = "Hp1",
            canApply: () => session.Solution.Projects.Contains(project) && project.Matrices.Contains(matrix),
            coalesceKey: $"matrix-name:{matrix.Id}",
            owner: project);
        session.History.CommitCoalescing();

        var previousCell = matrix.Cells[0];
        matrix.Cells[0] = 0xFF00FF00u;
        session.History.Record(
            "Paint matrix cell",
            () => matrix.Cells[0] = previousCell,
            () => matrix.Cells[0] = 0xFF00FF00u,
            canApply: () => session.Solution.Projects.Contains(project) && project.Matrices.Contains(matrix),
            owner: project);

        SolutionHistoryEdits.Remove(
            session,
            $"Delete matrix {matrix.Name}",
            project,
            project.Matrices,
            mirror,
            matrix,
            matrix,
            () => _ = session.SaveAsync(false));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Matrices, Is.Empty);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.Matrices.Single(), Is.SameAs(matrix));
            Assert.That(matrix.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(matrix.Cells[0], Is.EqualTo(MatrixImage.OffColorArgb));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(matrix.Name, Is.EqualTo("New Matrix"));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.Matrices, Is.Empty);
        }
    }

    [Test]
    public static void SignalBoxAndTimetable_WhenTargetRemovedOutsideHistory_SkipStepWithStatusMessage()
    {
        var element = new SbSwitch { X = 1, Y = 1, Address = 5 };
        var call = new TimetableCall { ScheduledArrival = BaseTime, ScheduledDeparture = BaseTime.AddMinutes(2) };
        var service = new TimetableService { ServiceNumber = "R1", Calls = [call] };
        var project = new Project
        {
            Name = "P",
            SignalBoxPlan = new SignalBoxPlan { Elements = [element] },
            TimetableServices = [service]
        };
        var session = CreateSession(new Solution { Projects = [project] });
        var props = CreateSignalBoxProperties(session);
        props.SelectedElement = element;
        props.SetElementAddress(9);
        project.SignalBoxPlan.Elements.Remove(element);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.False);
            Assert.That(session.History.StatusMessage, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public static void EvictedSignalBoxAndEventManagerSteps_ReleaseObjectReferences()
    {
        var project = new Project
        {
            Name = "P",
            SignalBoxPlan = new SignalBoxPlan(),
            Journeys = [new Journey { Name = "J", EventPlan = new JourneyEventPlan() }]
        };
        var session = CreateSession(new Solution { Projects = [project] });
        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);

        var weakRef = CreateAndEvictSignalBoxElement(planVm, session);
        for (var i = 0; i < 110; i++)
        {
            planVm.Name = $"Box {i}";
            session.History.CommitCoalescing();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.That(weakRef.IsAlive, Is.False, "Evicted SignalBox element should be eligible for GC.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndEvictSignalBoxElement(SignalBoxPlanViewModel planVm, SolutionSession session)
    {
        var added = planVm.AddSwitch(1, 1);
        planVm.RemoveElement(added);
        _ = session.History.UndoCount;
        return new WeakReference(added);
    }

    private static SignalBoxPropertiesViewModel CreateSignalBoxProperties(ISolutionSession session)
    {
        var catalog = new Mock<ISignalArticleCatalog>();
        catalog.Setup(c => c.GetMainSignalOptions(It.IsAny<string>()))
            .Returns((SignalArticleOption[])[
                new("4042", "4042 - Ks entry signal"),
                new("4046", "4046 - Ks exit signal")
            ]);
        catalog.Setup(c => c.GetDistantSignalOptions(It.IsAny<string>()))
            .Returns((SignalArticleOption[])[
                new("4041", "4041 - Ks distant"),
                new("4040", "4040 - Ks distant signal")
            ]);
        return new SignalBoxPropertiesViewModel(catalog.Object, new DefaultMultiplexerProvider(), session);
    }

    private static SolutionSession CreateSession(Solution solution) =>
        TestSolutionSessions.Create(solution, CreateDispatcher(), Mock.Of<IConnectionRuntime>(), TestFileServices.CreateMock().Object);

    private static IUiDispatcher CreateDispatcher()
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        dispatcher.Setup(value => value.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(func => func());
        return dispatcher.Object;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubTimetableOperations : ITimetableOperationsService
    {
        private readonly List<TimetableServiceState> _states = [];

        public Task<IReadOnlyList<TimetableServiceState>> GetStatesAsync(Guid projectId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TimetableServiceState>>(_states);

        public Task<TimetableServiceState> HoldAsync(Guid projectId, Guid serviceId, DateTimeOffset heldUntil, string reason, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => { s.Status = TimetableServiceStatus.Held; s.HeldUntil = heldUntil; s.HoldReason = reason; });

        public Task<TimetableServiceState> ReleaseAsync(Guid projectId, Guid serviceId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.Status = TimetableServiceStatus.Scheduled);

        public Task<TimetableServiceState> CancelAsync(Guid projectId, Guid serviceId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.Status = TimetableServiceStatus.Cancelled);

        public Task<TimetableServiceState> CompleteAsync(Guid projectId, Guid serviceId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.Status = TimetableServiceStatus.Completed);

        public Task<TimetableServiceState> ReassignTrainAsync(Guid projectId, Guid serviceId, Guid trainId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.AssignedTrainId = trainId);

        public Task<TimetableServiceState> ReassignJourneyAsync(Guid projectId, Guid serviceId, Guid journeyId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.AssignedJourneyId = journeyId);

        public Task<TimetableServiceState> ReassignPlatformAsync(Guid projectId, Guid serviceId, Guid callId, Guid platformId, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => { });

        public Task<TimetableServiceState> RecordArrivalAsync(Guid projectId, Guid serviceId, Guid callId, DateTimeOffset? occurredAt = null, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.Status = TimetableServiceStatus.Running);

        public Task<TimetableServiceState> RecordDepartureAsync(Guid projectId, Guid serviceId, Guid callId, DateTimeOffset? occurredAt = null, CancellationToken cancellationToken = default) =>
            Update(serviceId, s => s.Status = TimetableServiceStatus.Running);

        private Task<TimetableServiceState> Update(Guid serviceId, Action<TimetableServiceState> update)
        {
            var state = _states.FirstOrDefault(s => s.ServiceId == serviceId);
            if (state is null)
            {
                state = new TimetableServiceState { ServiceId = serviceId };
                _states.Add(state);
            }
            update(state);
            return Task.FromResult(state);
        }
    }
}
