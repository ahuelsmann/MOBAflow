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
        Assert.That(session.History.UndoCount, Is.Zero, "adding the row itself is recorded from slice 3B1");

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
}
