// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using CommunityToolkit.Mvvm.Input;

using Moba.Domain;
using Moba.Domain.Enum;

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
        Assert.That(session.History.UndoCount, Is.EqualTo(1));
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
}
