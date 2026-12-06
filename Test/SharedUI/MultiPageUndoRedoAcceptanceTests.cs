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

        // UI-only changes must not enter shared history (FR-010)
        eventManager.DefaultInPort = 7;
        signalBoxPage.IsSignalBoxToolboxExpanded = false;
        signalBoxPage.IsSignalBoxPropertiesExpanded = false;
        timetable.FilterText = "ICE";
        timetable.SelectedFocus = "Train";
        timetable.TimeWindowHours = 8;
        Assert.That(session.History.UndoCount, Is.Zero);
        timetable.ResetFiltersCommand.Execute(null);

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
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var signalBoxPage = new SignalBoxPageViewModel(
            session,
            Mock.Of<IConnectionRuntime>(),
            Mock.Of<IRuntimeCommandGateway>(),
            Mock.Of<IRuntimeSnapshotProvider>(p => p.Current == MobaRuntimeSnapshot.Empty),
            bus,
            TestLayouts.Create(new Moba.SharedUI.Configuration.UiSettings()));
        var historyAppliedCount = 0;
        signalBoxPage.SignalBoxPlanHistoryApplied += (_, _) => historyAppliedCount++;

        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        var props = CreateSignalBoxProperties(session);

        // Plan properties + Name coalescing
        planVm.Name = "Station";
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
        var connection = new SignalBoxConnection
        {
            FromElementId = straight.Id,
            FromDirection = ConnectionPointDirection.East,
            ToElementId = curve.Id,
            ToDirection = ConnectionPointDirection.West
        };
        project.SignalBoxPlan.AddConnection(connection);

        // Unknown tag on occupied cell leaves plan untouched; MoveElement onto same cell selects without recording history; occupied cell is no-op
        var countBeforeInvalid = project.SignalBoxPlan.Elements.Count;
        var undoBeforeNoOpMove = session.History.UndoCount;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(planVm.PlaceElement("UnknownTag", 0, 0), Is.Null);
            Assert.That(project.SignalBoxPlan.Elements, Does.Contain(straight));
            Assert.That(planVm.MoveElement(detector.Id, 3, 0), Is.True);
            Assert.That(session.History.UndoCount, Is.EqualTo(undoBeforeNoOpMove));
            Assert.That(planVm.MoveElement(detector.Id, 2, 0), Is.False);
            Assert.That(project.SignalBoxPlan.Elements, Has.Count.EqualTo(countBeforeInvalid));
        }

        // Replace occupied cell [0,0] -> single atomic step removes straight + its connection and adds new curve
        var replacement = planVm.PlaceElement("TrackCurve", 0, 0)!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Connections, Is.Empty);

            // Move detector
            Assert.That(planVm.MoveElement(detector.Id, 5, 1), Is.True);
            Assert.That((detector.X, detector.Y), Is.EqualTo((5, 1)));
        }

        // Standalone RemoveSelectedElement with connection cascade + Undo + Redo
        var cascadeTarget = planVm.AddTrackStraight(6, 0);
        var cascadeConn = new SignalBoxConnection
        {
            FromElementId = curve.Id,
            FromDirection = ConnectionPointDirection.East,
            ToElementId = cascadeTarget.Id,
            ToDirection = ConnectionPointDirection.West
        };
        project.SignalBoxPlan.AddConnection(cascadeConn);
        planVm.SelectedElement = cascadeTarget;
        planVm.RemoveSelectedElement();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Elements, Does.Not.Contain(cascadeTarget));
            Assert.That(project.SignalBoxPlan.Connections, Does.Not.Contain(cascadeConn));
            Assert.That(planVm.SelectedElement, Is.Null);
        }
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Elements, Does.Contain(cascadeTarget));
            Assert.That(project.SignalBoxPlan.Connections, Does.Contain(cascadeConn));
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(project.SignalBoxPlan.Elements, Does.Not.Contain(cascadeTarget));
            // Clean up the removed element's undo history so remaining sequence matches
            Assert.That(session.History.Undo(), Is.True); // undo RemoveSelectedElement
            Assert.That(session.History.Undo(), Is.True); // undo AddTrackStraight(6,0)
        }

        // Property edits (with coalesced pairs before CommitCoalescing)
        props.SelectedElement = signal;
        props.SetElementName("N");
        props.SetElementName("N1");
        session.History.CommitCoalescing();
        props.RotateCommand.Execute(90);
        props.SelectMultiplexer("5229");
        props.SelectMainSignalArticle("4042");
        props.SelectDistantSignalArticle("4041");
        props.SetBaseAddress(200);
        props.SetBaseAddress(201);
        session.History.CommitCoalescing();
        props.SetTopSpeedIndicator(4);
        props.SetTopSpeedIndicator(8);
        session.History.CommitCoalescing();
        props.SetBottomSpeedIndicator(4);
        props.SetBottomSpeedIndicator(6);
        session.History.CommitCoalescing();
        props.SelectMultiplexer(null);

        props.SelectedElement = sw;
        props.SetElementAddress(7);
        props.SetElementAddress(11);
        session.History.CommitCoalescing();

        props.SelectedElement = detector;
        props.SetElementAddress(15);
        props.SetElementAddress(19);
        session.History.CommitCoalescing();

        var recordedCount = session.History.UndoCount;

        // Runtime-only actions must NOT enter history
        props.SelectedElement = signal;
        props.SetSignalAspectCommand.Execute(SignalAspect.Ks1);
        props.SelectedElement = sw;
        props.SetSwitchPositionCommand.Execute(SwitchPosition.DivergingLeft);
        Assert.That(session.History.UndoCount, Is.EqualTo(recordedCount), "Runtime aspect/switch position must not record history.");

        // Undo and assert EVERY persisted + ViewModel property backwards:
        using (Assert.EnterMultipleScope())
        {
            // 1. Detector FeedbackAddress (19 -> 1)
            props.SelectedElement = detector;
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((detector.FeedbackAddress, props.ElementAddress), Is.EqualTo((1, 1)));

            // 2. Switch Address (11 -> 1)
            props.SelectedElement = sw;
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((sw.Address, props.ElementAddress), Is.EqualTo((1, 1)));

            // 3. Reset multiplexer (restores all 4 multiplexer fields atomically)
            props.SelectedElement = signal;
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(signal.IsMultiplexed, Is.True);
            Assert.That(signal.MultiplexerArticleNumber, Is.EqualTo("5229"));
            Assert.That(signal.MainSignalArticleNumber, Is.EqualTo("4042"));
            Assert.That(signal.DistantSignalArticleNumber, Is.EqualTo("4041"));

            // 4. BottomSpeedIndicator ("6" -> null), 5. TopSpeedIndicator ("8" -> null), 6. BaseAddress (201 -> 0)
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((signal.BottomSpeedIndicator, props.BottomSpeedIndicator), Is.EqualTo(((string?)null, (int?)null)));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((signal.TopSpeedIndicator, props.TopSpeedIndicator), Is.EqualTo(((string?)null, (int?)null)));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((signal.BaseAddress, props.BaseAddress), Is.EqualTo((0, 0)));

            // 7. Distant article ("4041" -> "4040"), 8. Main article ("4042" -> "4046"), 9. Configure multiplexer, 10. Rotate, 11. Name
            var step7 = session.History.UndoDescription;
            Assert.That(session.History.Undo(), Is.True, $"Step 7 ({step7})");
            Assert.That(signal.DistantSignalArticleNumber, Is.EqualTo("4040"), $"Step 7 ({step7})");
            var step8 = session.History.UndoDescription;
            Assert.That(session.History.Undo(), Is.True, $"Step 8 ({step8})");
            Assert.That(signal.MainSignalArticleNumber, Is.EqualTo("4046"), $"Step 8 ({step8})");
            var step9 = session.History.UndoDescription;
            Assert.That(session.History.Undo(), Is.True, $"Step 9 ({step9})");
            Assert.That(
                (signal.IsMultiplexed, signal.MultiplexerArticleNumber, signal.MainSignalArticleNumber, signal.DistantSignalArticleNumber),
                Is.EqualTo((true, "5229", (string?)null, (string?)null)),
                $"Step 9 ({step9})");
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(signal.Rotation, Is.Zero);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((signal.Name, props.ElementName), Is.EqualTo((string.Empty, string.Empty)));

            // 12. Move detector (5,1 -> 3,0)
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((detector.X, detector.Y), Is.EqualTo((3, 0)));

            // Now Redo ALL 12 steps forward and assert EVERY ViewModel/Domain property after Redo!
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((detector.X, detector.Y), Is.EqualTo((5, 1)));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((signal.Name, props.ElementName), Is.EqualTo(("N1", "N1")));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(signal.Rotation, Is.EqualTo(90));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(
                (signal.IsMultiplexed, signal.MultiplexerArticleNumber, signal.MainSignalArticleNumber, signal.DistantSignalArticleNumber),
                Is.EqualTo((true, "5229", "4046", "4040")));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(signal.MainSignalArticleNumber, Is.EqualTo("4042"));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(signal.DistantSignalArticleNumber, Is.EqualTo("4041"));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((signal.BaseAddress, props.BaseAddress), Is.EqualTo((201, 201)));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((signal.TopSpeedIndicator, props.TopSpeedIndicator), Is.EqualTo(("8", 8)));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((signal.BottomSpeedIndicator, props.BottomSpeedIndicator), Is.EqualTo(("6", 6)));
            Assert.That(session.History.Redo(), Is.True);
            Assert.That(signal.IsMultiplexed, Is.False);
            props.SelectedElement = sw;
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((sw.Address, props.ElementAddress), Is.EqualTo((11, 11)));
            props.SelectedElement = detector;
            Assert.That(session.History.Redo(), Is.True);
            Assert.That((detector.FeedbackAddress, props.ElementAddress), Is.EqualTo((19, 19)));
        }

        // Undo back down past Replace [0,0], all Adds, GridHeight/Width/CellSize, and Plan Name:
        for (var i = 0; i < 12; i++)
        {
            Assert.That(session.History.Undo(), Is.True);
        }

        // Undo the replace at [0,0]: straight AND its SignalBoxConnection return atomically!
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Elements, Does.Contain(straight).And.Not.Contain(replacement));
            Assert.That(planVm.Elements, Does.Contain(straight).And.Not.Contain(replacement));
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
            Assert.That(planVm.Elements, Does.Contain(replacement).And.Not.Contain(straight));
            Assert.That(project.SignalBoxPlan.Connections, Is.Empty);
        }

        // Undo replace + 5 Adds + CellSize + GridHeight + GridWidth + Name
        while (session.History.Undo())
        {
        }

        var boxId = project.SignalBoxPlan.Id;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Id, Is.EqualTo(boxId));
            Assert.That((project.SignalBoxPlan.Name, planVm.Name), Is.EqualTo(("Old Box", "Old Box")));
            Assert.That(project.SignalBoxPlan.Grid, Is.EqualTo(new GridConfig(20, 12, 60)));
            Assert.That((planVm.GridWidth, planVm.GridHeight, planVm.CellSize), Is.EqualTo((20, 12, 60)));
            Assert.That((project.SignalBoxPlan.Elements.Count, planVm.ElementCount), Is.EqualTo((0, 0)));
            Assert.That(historyAppliedCount, Is.GreaterThan(0), "SignalBoxPageViewModel.SignalBoxPlanHistoryApplied must fire on replay.");
        }
    }

    [Test]
    public static void SignalBoxPlanRemoveElement_WithSelectedElement_ClearsSelectionBeforeRecordingDeleteStep()
    {
        var element = new SbSwitch { Name = "W1", X = 1, Y = 1, Address = 5 };
        var project = new Project
        {
            Name = "Box",
            SignalBoxPlan = new SignalBoxPlan { Elements = [element] }
        };
        var session = CreateSession(new Solution { Projects = [project] });
        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        var props = CreateSignalBoxProperties(session);

        // Simulate SignalBoxPage.OnPlanViewModelPropertyChanging flushing an unblurred rename when selection clears.
        planVm.SelectedElement = element;
        props.SelectedElement = element;
        planVm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(SignalBoxPlanViewModel.SelectedElement)
                && !session.History.IsApplyingHistory)
            {
                props.SetElementName("W99");
            }
        };

        planVm.RemoveElement(element);

        // Undo MUST restore the element in one delete undo (not fail trying to undo Rename after Delete).
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.SignalBoxPlan.Elements, Is.Empty);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(project.SignalBoxPlan.Elements.Single(), Is.SameAs(element));
            Assert.That(element.Name, Is.EqualTo("W99"));
        }
    }

    [Test]
    public static void SignalBoxPlan_SessionlessUnknownTagPreservesOccupant_MoveCommitsPendingEditBeforeMove_AndPlanRefreshingFiresBeforeClear()
    {
        var existingSwitch = new SbSwitch { Name = "W1", X = 1, Y = 1, Address = 1 };
        var sessionlessPlan = new SignalBoxPlan { Elements = [existingSwitch] };
        using var sessionlessVm = new SignalBoxPlanViewModel(sessionlessPlan);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(sessionlessVm.PlaceElement("UnknownTag", 1, 1), Is.Null);
            Assert.That(sessionlessPlan.Elements.Single(), Is.SameAs(existingSwitch));
            Assert.That(sessionlessVm.Elements.Single(), Is.SameAs(existingSwitch));
        }

        var elemA = new SbSwitch { Name = "A1", X = 0, Y = 0, Address = 1 };
        var elemB = new SbSwitch { Name = "B1", X = 2, Y = 2, Address = 2 };
        var project = new Project
        {
            Name = "Box",
            SignalBoxPlan = new SignalBoxPlan { Elements = [elemA, elemB] }
        };
        var session = CreateSession(new Solution { Projects = [project] });
        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        var props = CreateSignalBoxProperties(session);
        var pendingRename = "A2";
        var collectionChangedCount = 0;
        bool? firstRefreshSawElement = null;
        int? collectionChangedAtFirstRefresh = null;
        planVm.Elements.CollectionChanged += (_, _) => collectionChangedCount++;
        planVm.PlanRefreshing += (_, _) =>
        {
            if (session.History.IsApplyingHistory && collectionChangedAtFirstRefresh is null)
            {
                collectionChangedAtFirstRefresh = collectionChangedCount;
                firstRefreshSawElement = planVm.Elements.Contains(elemB);
            }
        };

        void FlushPendingRename()
        {
            if (!session.History.IsApplyingHistory && pendingRename is not null)
            {
                props.SetElementName(pendingRename);
                pendingRename = null;
            }
        }

        planVm.SelectedElement = elemA;
        props.SelectedElement = elemA;
        planVm.CommitPendingEditsRequested += (_, _) => FlushPendingRename();
        planVm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName == nameof(SignalBoxPlanViewModel.SelectedElement))
            {
                FlushPendingRename();
            }
        };

        // 1. Move a DIFFERENT element while A has an uncommitted name edit -> Rename A must commit BEFORE Move B.
        Assert.That(planVm.MoveElement(elemB.Id, 4, 4), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(elemA.Name, Is.EqualTo("A2"));
            Assert.That((elemB.X, elemB.Y), Is.EqualTo((4, 4)));
            Assert.That(session.History.UndoCount, Is.EqualTo(2));
            Assert.That(session.History.UndoDescription, Is.EqualTo("Move signal box element"));
        }

        // First Undo reverses Move B AND PlanRefreshing fires BEFORE Elements.CollectionChanged mutates the focus layer.
        collectionChangedCount = 0;
        collectionChangedAtFirstRefresh = null;
        firstRefreshSawElement = null;
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(collectionChangedAtFirstRefresh, Is.Zero);
            Assert.That(firstRefreshSawElement, Is.True);
            Assert.That((elemB.X, elemB.Y), Is.EqualTo((2, 2)));
            Assert.That(elemA.Name, Is.EqualTo("A2"));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(elemA.Name, Is.EqualTo("A1"));
        }

        // 2. Move the ALREADY-SELECTED element A while it has an uncommitted name edit -> Rename commits separately BEFORE Move.
        planVm.SelectedElement = elemA;
        props.SelectedElement = elemA;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(planVm.SelectedElement, Is.SameAs(elemA));
            Assert.That(props.SelectedElement, Is.SameAs(elemA));
        }

        pendingRename = "A3";
        Assert.That(planVm.MoveElement(elemA.Id, 1, 0), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(elemA.Name, Is.EqualTo("A3"));
            Assert.That((elemA.X, elemA.Y), Is.EqualTo((1, 0)));
            Assert.That(session.History.UndoCount, Is.EqualTo(2));
            Assert.That(session.History.UndoDescription, Is.EqualTo("Move signal box element"));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((elemA.X, elemA.Y), Is.EqualTo((0, 0)));
            Assert.That(elemA.Name, Is.EqualTo("A3"));
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(elemA.Name, Is.EqualTo("A1"));
        }

        // 3. Placing a new element while B has an uncommitted name edit commits Rename B BEFORE Add as two distinct steps.
        planVm.SelectedElement = elemB;
        props.SelectedElement = elemB;
        pendingRename = "B2";
        var added = planVm.PlaceElement("TrackStraight", 6, 6);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(added, Is.Not.Null);
            Assert.That(elemB.Name, Is.EqualTo("B2"));
            Assert.That(session.History.UndoCount, Is.EqualTo(2));
            Assert.That(session.History.UndoDescription, Does.StartWith("Add signal box"));
            Assert.That(session.History.Undo(), Is.True); // Undo Add only
            Assert.That(project.SignalBoxPlan.Elements, Does.Not.Contain(added));
            Assert.That(elemB.Name, Is.EqualTo("B2"));
            Assert.That(session.History.Undo(), Is.True); // Undo Rename B separately
            Assert.That(elemB.Name, Is.EqualTo("B1"));
        }
    }

    [Test]
    public static async Task TimetableShiftSelectedCall_WhenSelectionClearsDuringSave_DoesNotThrow()
    {
        var station = new Station { Id = Guid.NewGuid(), Name = "Central", Platforms = [new Platform { Id = Guid.NewGuid(), Name = "1", Number = 1 }] };
        var stop = new Station { Id = Guid.NewGuid(), Name = "Stop" };
        var journey = new Journey { Id = Guid.NewGuid(), Name = "Main", Stations = [stop] };
        var arrival = BaseTime;
        var service = new TimetableService
        {
            ServiceNumber = "S1",
            Name = "Express",
            JourneyId = journey.Id,
            ServiceDate = DateOnly.FromDateTime(arrival.UtcDateTime),
            Calls =
            [
                new TimetableCall
                {
                    JourneyStopId = stop.Id,
                    StationId = station.Id,
                    PlatformId = station.Platforms[0].Id,
                    ScheduledArrival = arrival,
                    ScheduledDeparture = arrival.AddMinutes(3)
                }
            ]
        };
        var project = new Project
        {
            Name = "Timetable Project",
            Stations = [station],
            Journeys = [journey],
            TimetableServices = [service]
        };
        TimetablePageViewModel? vm = null;
        var saveTriggered = false;
        var fileMock = TestFileServices.CreateMock();
        fileMock.Setup(f => f.LoadFromPathAsync("timetable.json"))
            .ReturnsAsync((new Solution { Projects = [project] }, "timetable.json", null));
        fileMock.Setup(f => f.SaveAsync(It.IsAny<Solution>(), "timetable.json"))
            .Callback(() =>
            {
                saveTriggered = true;
                if (vm is not null)
                {
                    vm.SelectedCall = null;
                    vm.SelectedService = null;
                }
            })
            .ReturnsAsync((true, "timetable.json", null));

        var session = TestSolutionSessions.Create(new Solution(), CreateDispatcher(), Mock.Of<IConnectionRuntime>(), fileMock.Object);
        await session.LoadSolutionFromPathAsync("timetable.json").ConfigureAwait(false);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var projection = new Mock<ITimetableRuntimeProjectionService>();
        vm = new TimetablePageViewModel(
            session,
            new TimetableEvaluationService(),
            new StubTimetableOperations(),
            new TimetableTimingService(new FixedTimeProvider(BaseTime)),
            projection.Object,
            bus,
            NullLogger<TimetablePageViewModel>.Instance,
            new FixedTimeProvider(BaseTime));
        try
        {
            await vm.RefreshAsync().ConfigureAwait(false);
            vm.SelectedService = vm.Services.Single();
            vm.SelectedCall = vm.Calls.Single();
            await vm.ShiftSelectedCallLaterCommand.ExecuteAsync(null).ConfigureAwait(false);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(saveTriggered, Is.True);
                Assert.That(service.Calls.Single().ScheduledArrival, Is.EqualTo(arrival.AddMinutes(5)));
            }
        }
        finally
        {
            vm.Dispose();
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

        // Persisted definition edits (coalesced edits + earlier/later shifts)
        await vm.AddServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        var service = project.TimetableServices.Single();
        vm.SelectedService = vm.Services.Single();
        vm.SelectedService.ServiceNumber = "ICE 50";
        vm.SelectedService.ServiceNumber = "ICE 501";
        session.History.CommitCoalescing();
        vm.SelectedService.Name = "Inter";
        vm.SelectedService.Name = "InterCity";
        session.History.CommitCoalescing();
        vm.SelectedCall = vm.Calls.Single();
        var originalArrival = vm.SelectedCall.Model.ScheduledArrival;
        var originalDeparture = vm.SelectedCall.Model.ScheduledDeparture;
        await vm.ShiftSelectedCallLaterCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.ShiftSelectedCallEarlierCommand.ExecuteAsync(null).ConfigureAwait(false);
        Assert.That((service.Calls.Single().ScheduledArrival, service.Calls.Single().ScheduledDeparture),
            Is.EqualTo((originalArrival, originalDeparture)), "Shift later +5 then earlier -5 returns to original time.");

        vm.MinimumTurnaroundMinutes = -5; // clamps negative values to 0
        Assert.That(vm.MinimumTurnaroundMinutes, Is.Zero);
        vm.MinimumTurnaroundMinutes = 10;
        session.History.CommitCoalescing();

        var persistedSteps = session.History.UndoCount;
        Assert.That(persistedSteps, Is.EqualTo(6));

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

        // Undo policy + both call shifts + name + service number + add, checking ViewModel & Domain resync!
        var undoPolicy = session.History.Undo();
        await WaitUntilAsync(() => Math.Abs(vm.MinimumTurnaroundMinutes - 5) < 0.01).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoPolicy, Is.True);
            Assert.That((project.TimetablePolicy.MinimumTurnaround, vm.MinimumTurnaroundMinutes),
                Is.EqualTo((TimeSpan.FromMinutes(5), 5d)));
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((service.Calls.Single().ScheduledArrival, service.Calls.Single().ScheduledDeparture),
                Is.EqualTo((originalArrival.AddMinutes(5), originalDeparture.AddMinutes(5))));

            Assert.That(session.History.Undo(), Is.True);
            Assert.That((service.Calls.Single().ScheduledArrival, service.Calls.Single().ScheduledDeparture),
                Is.EqualTo((originalArrival, originalDeparture)));
        }

        var undoName = session.History.Undo();
        await WaitUntilAsync(() => vm.Services.Single().Name == "New service").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoName, Is.True);
            Assert.That((service.Name, vm.Services.Single().Name), Is.EqualTo(("New service", "New service")));
        }

        var undoNumber = session.History.Undo();
        await WaitUntilAsync(() => vm.Services.Single().ServiceNumber == "S001").ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoNumber, Is.True);
            Assert.That((service.ServiceNumber, vm.Services.Single().ServiceNumber), Is.EqualTo(("S001", "S001")));
        }

        var undoAdd = session.History.Undo();
        await WaitUntilAsync(() => vm.Services.Count == 0).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoAdd, Is.True);
            Assert.That((project.TimetableServices.Count, vm.Services.Count), Is.EqualTo((0, 0)));
        }

        // Redo all 6 steps and delete/redo delete to prove forward Replay & ViewModel sync work end-to-end
        for (var i = 0; i < 6; i++)
        {
            Assert.That(session.History.Redo(), Is.True);
        }

        await WaitUntilAsync(() => vm.Services.Count == 1 && Math.Abs(vm.MinimumTurnaroundMinutes - 10) < 0.01).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((service.ServiceNumber, vm.Services.Single().ServiceNumber), Is.EqualTo(("ICE 501", "ICE 501")));
            Assert.That((service.Name, vm.Services.Single().Name), Is.EqualTo(("InterCity", "InterCity")));
            Assert.That((service.Calls.Single().ScheduledArrival, vm.MinimumTurnaroundMinutes), Is.EqualTo((originalArrival, 10d)));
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
    public static async Task SignalBoxAndTimetable_WhenTargetRemovedOutsideHistory_SkipStepWithStatusMessage()
    {
        var element = new SbSwitch { X = 1, Y = 1, Address = 5 };
        var stop = new Station { Id = Guid.NewGuid(), Name = "Stop 1" };
        var journey = new Journey { Id = Guid.NewGuid(), Name = "Line A", Stations = [stop] };
        var station = new Station { Id = Guid.NewGuid(), Name = "Central", Platforms = [new Platform { Id = Guid.NewGuid(), Name = "1", Number = 1 }] };
        var project = new Project
        {
            Name = "P",
            SignalBoxPlan = new SignalBoxPlan { Elements = [element] },
            Stations = [station],
            Journeys = [journey]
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

        session.History.Clear();
        using var timetable = new TimetablePageViewModel(
            session,
            new TimetableEvaluationService(),
            new StubTimetableOperations(),
            new TimetableTimingService(new FixedTimeProvider(BaseTime)),
            Mock.Of<ITimetableRuntimeProjectionService>(),
            new EventBus(NullLogger<EventBus>.Instance),
            NullLogger<TimetablePageViewModel>.Instance,
            new FixedTimeProvider(BaseTime));
        await timetable.RefreshAsync().ConfigureAwait(false);
        await timetable.AddServiceCommand.ExecuteAsync(null).ConfigureAwait(false);
        timetable.SelectedService = timetable.Services.Single();
        timetable.SelectedService.Name = "Renamed";
        session.History.CommitCoalescing();

        // Remove the TimetableService outside history -> Undo rename skips safely with StatusMessage
        var svc = project.TimetableServices.Single();
        project.TimetableServices.Remove(svc);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.False);
            Assert.That(session.History.StatusMessage, Is.Not.Null.And.Not.Empty);
        }

        // Remove the Project outside history -> stale Redo/Undo of Add/Shift skips cleanly
        session.Solution.Projects.Remove(project);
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
        session.SelectedJourney = session.SelectedProject!.Journeys[0];
        using var planVm = new SignalBoxPlanViewModel(project.SignalBoxPlan, session, project);
        using var library = TestWorkflowLibraries.Create(session, Mock.Of<IDialogService>());
        using var eventManager = new EventManagerViewModel(session, library);

        var (signalBoxRef, eventRef, weakPropsRef) = CreateAndEvictTargets(planVm, eventManager, session);
        for (var i = 0; i < 110; i++)
        {
            planVm.Name = $"Box {i}";
            session.History.CommitCoalescing();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // Keep session.History alive to prove WeakStepAppliedSubscriber does not pin SignalBoxPropertiesViewModel.
        Assert.That(session.History.UndoCount, Is.GreaterThan(0));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(signalBoxRef.IsAlive, Is.False, "Evicted SignalBox element should be eligible for GC.");
            Assert.That(eventRef.IsAlive, Is.False, "Evicted JourneyEvent should be eligible for GC.");
            Assert.That(weakPropsRef.IsAlive, Is.False, "WeakStepAppliedSubscriber must allow SignalBoxPropertiesViewModel GC.");
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference SignalBoxRef, WeakReference EventRef, WeakReference PropsRef) CreateAndEvictTargets(
        SignalBoxPlanViewModel planVm,
        EventManagerViewModel eventManager,
        SolutionSession session)
    {
        var added = planVm.AddSwitch(1, 1);
        planVm.RemoveElement(added);
        eventManager.AddEventCommand.Execute(null);
        var addedEvent = session.SelectedJourney!.Model.EventPlan.Events[0];
        eventManager.SelectedEvent = eventManager.Events[0];
        eventManager.DeleteSelectedEventCommand.Execute(null);
        var transientProps = CreateSignalBoxProperties(session);
        _ = transientProps.ElementName;
        return (new WeakReference(added), new WeakReference(addedEvent), new WeakReference(transientProps));
    }

    [Test]
    public static void EventManagerAndSignalBoxTextInputs_CommitOnLostFocusAndEnterWithoutTextChanged()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "Could not locate repository root.");
        var eventManagerXaml = File.ReadAllText(Path.Combine(directory!.FullName, "MOBAflow", "View", "EventManagerPage.xaml"));
        var signalBoxPropsXaml = File.ReadAllText(Path.Combine(directory.FullName, "MOBAflow", "Controls", "SignalBox", "SignalBoxPropertiesControl.xaml"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(eventManagerXaml, Does.Contain("LostFocus=\"OnCountLostFocus\""));
            Assert.That(eventManagerXaml, Does.Contain("KeyDown=\"OnCountKeyDown\""));
            Assert.That(eventManagerXaml, Does.Not.Contain("TextChanged="));
            Assert.That(signalBoxPropsXaml, Does.Contain("ElementNameBox"));
            Assert.That(signalBoxPropsXaml, Does.Contain("LostFocus=\"OnElementNameLostFocus\""));
            Assert.That(signalBoxPropsXaml, Does.Contain("KeyDown=\"OnElementNameKeyDown\""));
            Assert.That(signalBoxPropsXaml, Does.Not.Contain("TextChanged=\"OnElementNameChanged\""));
            Assert.That(signalBoxPropsXaml, Does.Not.Contain("TextChanged="));
        }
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
