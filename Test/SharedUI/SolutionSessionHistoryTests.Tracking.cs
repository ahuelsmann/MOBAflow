// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using CommunityToolkit.Mvvm.Input;

using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel.Action;

/// <summary>Selection-independent change tracking (<c>FR-005</c>, <c>FR-016</c>, slice 3A0).</summary>
internal static partial class SolutionSessionHistoryTests
{
    [Test]
    public static void SolutionName_Edit_IsUndoable()
    {
        var solution = new Solution { Name = "Layout", Projects = [new Project { Name = "P1" }] };
        var session = CreateSession(solution, out _, out _);

        session.SolutionViewModel!.Name = "Renamed";
        Assert.That(session.History.UndoCount, Is.EqualTo(1));
        session.History.Undo();

        Assert.That((solution.Name, session.SolutionViewModel.Name), Is.EqualTo(("Layout", "Layout")));
    }

    [Test]
    public static void NonSelectedProject_Edit_IsUndoable()
    {
        var projectB = new Project { Name = "B" };
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }, projectB] }, out _, out _);

        session.SolutionViewModel!.Projects[1].Name = "B edited";
        session.History.Undo();

        Assert.That(projectB.Name, Is.EqualTo("B"));
    }

    [Test]
    public static void NonSelectedLocomotiveJourneyAndWagon_Edits_AreUndoableInReverseOrder()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var journey = new Journey { Name = "Main" };
        var wagon = new PassengerWagon { Name = "Coach" };
        var project = new Project { Name = "P", Locomotives = [locomotive], Journeys = [journey], PassengerWagons = [wagon] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;
        Assert.That(session.SelectedJourney, Is.Null);

        vm.Locomotives[0].Name = "BR 140";
        vm.Journeys[0].Name = "Branch";
        vm.PassengerWagons[0].Name = "Coach 2";
        while (session.History.Undo())
        {
        }

        Assert.That((locomotive.Name, journey.Name, wagon.Name), Is.EqualTo(("BR 110", "Main", "Coach")));
    }

    [Test]
    public static void WorkflowAddedAfterProjectSelection_Edit_IsUndoable()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "P" }] }, out _, out _);
        var workflow = new Workflow { Name = "New Flow" };
        var workflowVm = session.SelectedProject!.AddWorkflow(workflow);
        Assert.That(session.History.UndoCount, Is.Zero, "adding the row without the library records nothing (the library records the step)");

        workflowVm.Name = "Arrival";
        session.History.Undo();

        Assert.That(workflow.Name, Is.EqualTo("New Flow"));
    }

    [Test]
    public static void NestedWrappers_PlatformAndWorkflowAction_Edits_AreUndoable()
    {
        var platform = new Platform { Name = "Track 1" };
        var station = new Station { Name = "Central", Platforms = [platform] };
        var action = new WorkflowAction { Name = "Say", Type = ActionType.Announcement };
        var project = new Project
        {
            Name = "P",
            Stations = [station],
            Workflows = [new Workflow { Name = "W", Actions = [action] }],
        };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;

        vm.Stations[0].Platforms[0].Name = "Track 2";
        vm.Workflows[0].Actions[0].Name = "Say more";
        session.History.Undo();
        session.History.Undo();

        Assert.That((platform.Name, action.Name), Is.EqualTo(("Track 1", "Say")));
    }

    [Test]
    public static void WrapperRemovedFromItsCollection_NoLongerRecords()
    {
        var project = new Project { Name = "P", Locomotives = [new Locomotive { Name = "BR 110" }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var locomotive = session.SelectedProject!.Locomotives[0];

        session.SelectedProject.Locomotives.Remove(locomotive);
        locomotive.Name = "Detached";

        Assert.That(session.History.UndoCount, Is.Zero);
    }

    [Test]
    public static async Task NewSolution_TracksTheNewProjectAndKeepsEditsUndoable()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "Old" }] }, out _, out _);

        await session.NewSolutionAsync().ConfigureAwait(false);
        Assert.That(session.History.UndoCount, Is.Zero);
        session.SolutionViewModel!.Projects[0].Name = "Fresh";
        session.SolutionViewModel.Name = "Fresh solution";

        Assert.That(session.History.UndoCount, Is.EqualTo(2));
    }

    [Test]
    public static void UiOnlyAssignments_OfCommandsAndEditorState_RecordNothing()
    {
        var project = new Project { Name = "P", Locomotives = [new Locomotive { Name = "BR 110" }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var locomotive = session.SelectedProject!.Locomotives[0];

        locomotive.BrowsePhotoCommand = new AsyncRelayCommand(static () => Task.CompletedTask);
        locomotive.IsPickerSelected = true;

        Assert.That(session.History.UndoCount, Is.Zero);
    }

    [Test]
    public static void StationReorder_RecordsNoPositionSteps()
    {
        var journey = new Journey
        {
            Name = "Main",
            Stations = [new Station { Name = "A" }, new Station { Name = "B" }, new Station { Name = "C" }],
        };
        var session = CreateSession(new Solution { Projects = [new Project { Name = "P", Journeys = [journey] }] }, out _, out _);
        var journeyVm = session.SelectedProject!.Journeys[0];

        journeyVm.MoveStationTo(journeyVm.Stations[2], 0);

        Assert.That(session.History.UndoCount, Is.Zero, "positions are derived from the order, not user edits");
    }

    [Test]
    public static void ActionRenumbering_IsNotAStepButPlatformNumberIsStillRecorded()
    {
        var platform = new Platform { Name = "Track 1", Number = 1 };
        var project = new Project
        {
            Name = "P",
            Stations = [new Station { Name = "S", Platforms = [platform] }],
            Workflows =
            [
                new Workflow
                {
                    Name = "W",
                    Actions =
                    [
                        new WorkflowAction { Name = "One", Type = ActionType.Announcement },
                        new WorkflowAction { Name = "Two", Type = ActionType.Announcement },
                    ],
                },
            ],
        };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;

        vm.Workflows[0].Actions.RemoveAt(0);
        Assert.That(session.History.UndoCount, Is.Zero, "renumbering the remaining actions is derived");

        vm.Stations[0].Platforms[0].Number = 2;
        Assert.That((session.History.UndoCount, session.History.Undo(), platform.Number, session.History.Redo(), platform.Number), Is.EqualTo((1, true, 1u, true, 2u)));
    }

    [Test]
    public static void JourneyRemovedFromProject_RebuiltStationsAreNotTracked()
    {
        var journey = new Journey { Name = "Main", Stations = [new Station { Name = "A" }] };
        var session = CreateSession(new Solution { Projects = [new Project { Name = "P", Journeys = [journey] }] }, out _, out _);
        var journeyVm = session.SelectedProject!.Journeys[0];

        session.SelectedProject.Journeys.Remove(journeyVm);
        journeyVm.RefreshStations();
        journeyVm.Stations[0].Name = "Orphan";

        Assert.That(session.History.UndoCount, Is.Zero);
    }

    [Test]
    public static void ProjectAssignedOutsideTheTree_IsReleasedWhenDeselected()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }] }, out _, out _);
        var inTree = session.SelectedProject!;
        var foreign = new Moba.SharedUI.ViewModel.ProjectViewModel(new Project { Name = "Foreign" }, Moba.Test.Helpers.TestViewModelServices.Default);

        session.SelectedProject = foreign;
        foreign.Name = "Foreign edited";
        Assert.That(session.History.UndoCount, Is.EqualTo(1), "a selected project is attached");

        session.SelectedProject = inTree;
        Assert.That(session.History.UndoCount, Is.EqualTo(1), "deselect itself records nothing");
        foreign.Z21IpAddress = "10.0.0.9"; // another property: the same one would coalesce

        Assert.That(session.History.UndoCount, Is.EqualTo(1), "a project outside the solution is released on deselect");
    }

    [Test]
    public static void RollingStockAndTrainProperties_EditsAreUndoableAndRedoable()
    {
        var (d0, d1) = (new Details { Axles = 4 }, new Details { Axles = 6 });
        var (inv0, inv1) = (new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 15, 0, 0, 0, DateTimeKind.Utc));
        var (del0, del1) = (new DateTime(2025, 1, 20, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 25, 0, 0, 0, DateTimeKind.Utc));
        var loco = new Locomotive { Name = "BR 110", Pos = 1, DigitalAddress = 10, Manufacturer = "Roco", ArticleNumber = "73400", ColorPrimary = ColorScheme.Orientrot, ColorSecondary = ColorScheme.None, Details = d0, InvoiceDate = inv0, DeliveryDate = del0, PhotoPath = "locos/a.png" };
        var passenger = new PassengerWagon { Name = "Avmz", Pos = 2, DigitalAddress = 20, Manufacturer = "Piko", ArticleNumber = "58500", Series = "Eurofima", ColorPrimary = ColorScheme.Verkehrsrot, ColorSecondary = ColorScheme.None, Details = d0, InvoiceDate = inv0, DeliveryDate = del0, PhotoPath = "wagons/p1.png", WagonClass = PassengerClass.First };
        var goods = new GoodsWagon { Name = "Eaos", Pos = 3, DigitalAddress = 30, Details = d0, Cargo = CargoType.Coal };
        var train = new Train { Name = "IC 2020", Description = "Orig", ServiceType = ServiceType.InterCity, TrainType = TrainType.Passenger };
        var project = new Project { Name = "P", Locomotives = [loco], PassengerWagons = [passenger], GoodsWagons = [goods], Trains = [train] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;
        var (l, p, g, t) = (vm.Locomotives[0], vm.PassengerWagons[0], vm.GoodsWagons[0], vm.Trains[0]);

        AssertAllPropertiesUndoAndRedo(session.History,
        [
            (() => loco.Pos, 1u, 2u, () => l.Pos = 2),
            (() => loco.DigitalAddress, 10u, 11u, () => l.DigitalAddress = 11),
            (() => loco.Manufacturer, "Roco", "Piko", () => l.Manufacturer = "Piko"),
            (() => loco.ArticleNumber, "73400", "51100", () => l.ArticleNumber = "51100"),
            (() => loco.ColorPrimary, ColorScheme.Orientrot, ColorScheme.Verkehrsrot, () => l.ColorPrimary = ColorScheme.Verkehrsrot),
            (() => loco.ColorSecondary, ColorScheme.None, ColorScheme.Ozenblau, () => l.ColorSecondary = ColorScheme.Ozenblau),
            (() => loco.IsPushing, false, true, () => l.IsPushing = true),
            (() => loco.Details, d0, d1, () => l.Details = d1),
            (() => loco.InvoiceDate, inv0, inv1, () => l.InvoiceDate = inv1),
            (() => loco.DeliveryDate, del0, del1, () => l.DeliveryDate = del1),
            (() => loco.PhotoPath, "locos/a.png", "locos/b.png", () => l.PhotoPath = "locos/b.png"),
            (() => passenger.Pos, 2u, 4u, () => p.Pos = 4),
            (() => passenger.DigitalAddress, 20u, 21u, () => p.DigitalAddress = 21),
            (() => passenger.Manufacturer, "Piko", "Roco", () => p.Manufacturer = "Roco"),
            (() => passenger.ArticleNumber, "58500", "64100", () => p.ArticleNumber = "64100"),
            (() => passenger.Series, "Eurofima", "IC", () => p.Series = "IC"),
            (() => passenger.ColorPrimary, ColorScheme.Verkehrsrot, ColorScheme.Orientrot, () => p.ColorPrimary = ColorScheme.Orientrot),
            (() => passenger.ColorSecondary, ColorScheme.None, ColorScheme.Special, () => p.ColorSecondary = ColorScheme.Special),
            (() => passenger.Details, d0, d1, () => p.Details = d1),
            (() => passenger.InvoiceDate, inv0, inv1, () => p.InvoiceDate = inv1),
            (() => passenger.DeliveryDate, del0, del1, () => p.DeliveryDate = del1),
            (() => passenger.PhotoPath, "wagons/p1.png", "wagons/p2.png", () => p.PhotoPath = "wagons/p2.png"),
            (() => passenger.WagonClass, PassengerClass.First, PassengerClass.Second, () => p.WagonClass = PassengerClass.Second),
            (() => goods.Cargo, CargoType.Coal, CargoType.Container, () => g.Cargo = CargoType.Container),
            (() => train.Name, "IC 2020", "RE 40", () => t.Name = "RE 40"),
            (() => train.Description, "Orig", "Upd", () => t.Description = "Upd"),
            (() => train.IsDoubleTraction, false, true, () => t.IsDoubleTraction = true),
            (() => train.ServiceType, ServiceType.InterCity, ServiceType.RegionalExpress, () => t.ServiceType = ServiceType.RegionalExpress),
            (() => train.TrainType, TrainType.Passenger, TrainType.Freight, () => t.TrainType = TrainType.Freight),
        ]);
    }

    [Test]
    public static void JourneyStationPlatformAndActionPayloadProperties_EditsAreUndoableAndRedoable()
    {
        var (arr0, arr1) = (new DateTime(2026, 1, 1, 8, 15, 0, DateTimeKind.Utc), new DateTime(2026, 1, 1, 8, 25, 0, DateTimeKind.Utc));
        var (dep0, dep1) = (new DateTime(2026, 1, 1, 8, 18, 0, DateTimeKind.Utc), new DateTime(2026, 1, 1, 8, 30, 0, DateTimeKind.Utc));
        var (wf1, wf2, st1, st2, dev1, dev2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var platform = new Platform { Name = "Track 1", Number = 1, InPort = 3, WorkflowId = wf1 };
        var station = new Station { Id = st1, Name = "Central", Description = "Main", Arrival = arr0, Departure = dep0, Platforms = [platform] };
        var journey = new Journey { Name = "North", Description = "Express", Text = "Next", Stations = [station] };
        var announce = new WorkflowAction { Name = "A", Type = ActionType.Announcement, Announcement = new AnnouncementActionPayload { Message = "Hi", VoiceName = "Katja", Rate = 0 } };
        var script = new WorkflowAction { Name = "S", Type = ActionType.ExecuteScript, PowerShell = new PowerShellActionPayload { ScriptPath = "a.ps1", Arguments = "-Dry" } };
        var signal = new WorkflowAction { Name = "Sig", Type = ActionType.SelectSignalAspect, SelectSignalAspect = new SelectSignalAspectActionPayload { BaseAddress = 10, SignalAspect = SignalAspect.Hp0, MultiplexerArticleNumber = "5229", SignalArticleNumber = "4046" } };
        var stop = new WorkflowAction { Name = "Stop", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new ChangeJourneyStopActionPayload { TargetStationId = st1 } };
        var display = new WorkflowAction { Name = "Disp", Type = ActionType.TrainDestinationDisplay, TrainDestinationDisplay = new TrainDestinationDisplayActionPayload { DisplayDeviceId = dev1 } };
        var project = new Project { Name = "P", Journeys = [journey], Workflows = [new Workflow { Id = wf1, Name = "W", Actions = [announce, script, signal, stop, display] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;
        var (j, st, pl, acts) = (vm.Journeys[0], vm.Journeys[0].Stations[0], vm.Journeys[0].Stations[0].Platforms[0], vm.Workflows[0].Actions);

        AssertAllPropertiesUndoAndRedo(session.History,
        [
            (() => journey.Description, "Express", "Local", () => j.Description = "Local"),
            (() => journey.IsActive, false, true, () => j.IsActive = true),
            (() => journey.Text, "Next", "Arriving", () => j.Text = "Arriving"),
            (() => station.Name, "Central", "Harbor", () => st.Name = "Harbor"),
            (() => station.Description, "Main", "Pier", () => st.Description = "Pier"),
            (() => station.IsExitOnLeft, false, true, () => st.IsExitOnLeft = true),
            (() => station.Arrival, arr0, arr1, () => st.Arrival = arr1),
            (() => station.Departure, dep0, dep1, () => st.Departure = dep1),
            (() => platform.InPort, 3u, 9u, () => pl.InPort = 9),
            (() => platform.WorkflowId, wf1, wf2, () => pl.WorkflowId = wf2),
            (() => announce.Announcement!.VoiceName, "Katja", "Conrad", () => ((AnnouncementViewModel)acts[0]).VoiceName = "Conrad"),
            (() => announce.Announcement!.Rate, 0, 2, () => ((AnnouncementViewModel)acts[0]).Rate = 2),
            (() => script.PowerShell!.Arguments, "-Dry", "-Force", () => ((PowerShellActionViewModel)acts[1]).Arguments = "-Force"),
            (() => signal.SelectSignalAspect!.SignalAspect, SignalAspect.Hp0, SignalAspect.Ks1, () => ((SelectSignalAspectViewModel)acts[2]).SignalAspect = SignalAspect.Ks1),
            (() => signal.SelectSignalAspect!.MultiplexerArticleNumber, "5229", "52292", () => ((SelectSignalAspectViewModel)acts[2]).MultiplexerArticleNumber = "52292"),
            (() => signal.SelectSignalAspect!.SignalArticleNumber, "4046", "4047", () => ((SelectSignalAspectViewModel)acts[2]).SignalArticleNumber = "4047"),
            (() => stop.ChangeJourneyStop!.TargetStationId, st1, st2, () => ((ChangeJourneyStopViewModel)acts[3]).TargetStationId = st2.ToString()),
            (() => display.TrainDestinationDisplay!.DisplayDeviceId, dev1, dev2, () => ((TrainDestinationDisplayViewModel)acts[4]).DisplayDeviceId = dev2),
        ]);
    }

    private static void AssertAllPropertiesUndoAndRedo(
        ISolutionHistoryService history,
        (Func<object?> Read, object? Original, object? Updated, Action Apply)[] checks)
    {
        foreach (var check in checks)
            check.Apply();
        Assert.That(history.UndoCount, Is.EqualTo(checks.Length));

        for (var i = checks.Length - 1; i >= 0; i--)
        {
            Assert.That((history.Undo(), checks.Select(c => c.Read()).ToArray()),
                Is.EqualTo((true, checks.Select((c, idx) => idx < i ? c.Updated : c.Original).ToArray())));
        }

        for (var i = 0; i < checks.Length; i++)
        {
            Assert.That((history.Redo(), checks.Select(c => c.Read()).ToArray()),
                Is.EqualTo((true, checks.Select((c, idx) => idx <= i ? c.Updated : c.Original).ToArray())));
        }
    }
}
