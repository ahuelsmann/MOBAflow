// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;
using Moba.SharedUI.ViewModel.Action;
using Moba.Test.Helpers;

using Moq;

/// <summary>Workflows and workflow actions as shared history steps (<c>FR-006</c>, <c>FR-012</c>, slice 3B1).</summary>
internal static partial class SolutionSessionHistoryTests
{
    private static readonly uint[] Numbers123 = [1, 2, 3];
    private static readonly string[] FirstSecondThird = ["First", "Second", "Third"];
    private static readonly string[] ThirdFirstSecond = ["Third", "First", "Second"];

    private static WorkflowAction Say(string name) => new()
    {
        Name = name,
        Type = ActionType.Announcement,
        Announcement = new AnnouncementActionPayload { Message = name },
    };

    private static WorkflowLibraryViewModel WorkflowLibrary(ISolutionSession session) =>
        TestWorkflowLibraries.Create(session, new ConfirmingDialog());

    [Test]
    public static async Task WorkflowAddDuplicateAndDelete_AreOneStepEach_AndRestoreTheSameInstances()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var library = WorkflowLibrary(session);
        var vm = session.SelectedProject!;

        await library.CreateWorkflowCommand.ExecuteAsync(null).ConfigureAwait(false);
        var created = project.Workflows.Single();
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Add workflow New Workflow")));
        created.Actions.Add(Say("Hello"));
        await library.DuplicateSelectedWorkflowCommand.ExecuteAsync(null).ConfigureAwait(false);
        var duplicate = project.Workflows[1];
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((2, "Duplicate workflow New Workflow Copy")));
        await library.DeleteSelectedWorkflowCommand.ExecuteAsync(null).ConfigureAwait(false);
        Assert.That((project.Workflows, session.History.UndoCount), Is.EqualTo((new List<Workflow> { created }, 3)));

        session.History.Undo();
        var restored = vm.Workflows[1];
        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(restored.Model, Is.SameAs(duplicate));
            Assert.That(project.Workflows, Is.EqualTo(new List<Workflow> { created }));
            Assert.That(vm.Workflows, Has.Count.EqualTo(1));
        }

        session.History.Redo();
        Assert.That(vm.Workflows[1], Is.SameAs(restored));
        session.History.Undo();
        session.History.Undo();
        Assert.That((project.Workflows, vm.Workflows), Is.EqualTo((new List<Workflow>(), new List<WorkflowViewModel>())));
    }

    [Test]
    public static async Task WorkflowReplay_WhenAnEventReferencesTheWorkflow_IsBlockedAndKeepsItsStep()
    {
        var journey = new Journey { Name = "Line", EventPlan = new JourneyEventPlan() };
        var project = new Project { Name = "P", Journeys = [journey] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var library = WorkflowLibrary(session);
        await library.CreateWorkflowCommand.ExecuteAsync(null).ConfigureAwait(false);
        var workflow = project.Workflows.Single();
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflow.Id });

        var undone = session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That(project.Workflows, Does.Contain(workflow));
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
            Assert.That(session.History.StatusMessage, Does.Contain("referenced"));
        }
    }

    [Test]
    public static void ActionAddAndDelete_AreOneStepEach_AndTheNumbersFollowEveryStep()
    {
        var (first, second) = (Say("First"), Say("Second"));
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [first, second] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var library = WorkflowLibrary(session);
        var workflow = session.SelectedProject!.Workflows[0];

        library.AddActionCommand.Execute(ActionType.Announcement);
        var added = workflow.Actions[2];
        Assert.That(session.History.UndoDescription, Is.EqualTo("Add Announcement action to workflow W"));
        library.SelectActionCommand.Execute(workflow.Actions[0]);
        library.DeleteSelectedActionCommand.Execute(null);
        var afterDelete = (project.Workflows[0].Actions.Select(a => a.Number).ToList(), session.History.UndoCount);

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterDelete, Is.EqualTo((new List<uint> { 1, 2 }, 2)));
            Assert.That(workflow.Actions[0].ToWorkflowAction(), Is.SameAs(first));
            Assert.That(project.Workflows[0].Actions.Select(a => a.Number), Is.EqualTo(Numbers123));
            Assert.That(workflow.Actions.Select(a => a.Number), Is.EqualTo(Numbers123));
        }

        session.History.Undo();
        Assert.That(project.Workflows[0].Actions, Is.EqualTo(new List<WorkflowAction> { first, second }));
        session.History.Redo();
        Assert.That(workflow.Actions[2], Is.SameAs(added));
    }

    [Test]
    public static void ActionReorder_IsOneStep_AndUndoMovesTheExistingWrappers()
    {
        var actions = new List<WorkflowAction> { Say("First"), Say("Second"), Say("Third") };
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = actions }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var library = WorkflowLibrary(session);
        var workflow = session.SelectedProject!.Workflows[0];
        var wrappers = workflow.Actions.ToList();

        // A drag in the list moves the row and ends with the commit.
        workflow.Actions.Move(2, 0);
        workflow.CommitActionOrder();
        using (Assert.EnterMultipleScope())
        {
            Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Reorder actions of workflow W")));
            Assert.That(project.Workflows[0].Actions.Select(a => a.Name), Is.EqualTo(ThirdFirstSecond));
            Assert.That(workflow.Actions.Select(a => a.Number), Is.EqualTo(Numbers123));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(workflow.Actions, Is.EqualTo(wrappers));
            Assert.That(project.Workflows[0].Actions.Select(a => a.Name), Is.EqualTo(FirstSecondThird));
        }

        library.SelectActionCommand.Execute(wrappers[0]);
        library.MoveSelectedActionDownCommand.Execute(null);
        Assert.That(session.History.UndoCount, Is.EqualTo(1), "the undone step was replaced, the move is one new step");
        session.History.Undo();
        session.History.Redo();
        Assert.That(workflow.Actions[1], Is.SameAs(wrappers[0]));
    }

    [Test]
    public static void ActionOrder_ThatIsNoPermutation_FailsClosed()
    {
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [Say("First"), Say("Second")] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var workflow = session.SelectedProject!.Workflows[0];
        var foreign = new WorkflowViewModel(new Workflow { Actions = [Say("Other")] }, TestViewModelServices.Default).Actions[0];

        List<WorkflowActionViewModel> order = [workflow.Actions[0], foreign];
        var applied = workflow.ApplyActionOrder(order);

        Assert.That((applied, project.Workflows[0].Actions.Select(a => a.Name).ToList()), Is.EqualTo((false, new List<string> { "First", "Second" })));
    }

    [Test]
    public static void ActionEdit_IsOneUndoStepAndOneSaveRequest_AndAReplayAfterItsRemovalIsSkipped()
    {
        var action = Say("Say");
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [action] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var workflow = session.SelectedProject!.Workflows[0];
        var saveRequests = 0;
        session.ModelChanged += (_, _) => saveRequests++;

        workflow.Actions[0].DelayAfterMs = 200;
        Assert.That((session.History.UndoCount, saveRequests), Is.EqualTo((1, 1)), "the derived members of the edit do not save again");

        workflow.Actions[0].Name = "Renamed";
        workflow.Actions.RemoveAt(0);
        var undone = session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False, "the edited action is no part of the solution any more");
            Assert.That(action.Name, Is.EqualTo("Renamed"));
        }
    }

    [Test]
    public static void CommandActionEdit_OfAddressSpeedAndDirection_IsOneStepEach()
    {
        var action = new WorkflowAction
        {
            Name = "Drive",
            Type = ActionType.Command,
            Command = new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "Forward" },
        };
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [action] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var command = (CommandViewModel)session.SelectedProject!.Workflows[0].Actions[0];
        var original = (command.Address, command.Speed, command.Direction, action.Command!.BytesBase64);
        session.History.Clear();

        command.Address = 7;
        command.Address = 9;
        command.Speed = 40;
        command.Direction = "Backward";
        Assert.That(session.History.UndoCount, Is.EqualTo(4));

        session.History.Undo();
        session.History.Undo();
        Assert.That((command.Address, command.Speed, command.Direction), Is.EqualTo((9, 10, "Forward")));
        session.History.Undo();
        session.History.Undo();
        Assert.That((command.Address, command.Speed, command.Direction, action.Command.BytesBase64), Is.EqualTo(original));
        session.History.Redo();
        Assert.That(command.Address, Is.EqualTo(7));
    }

    [Test]
    public static void ConfirmingTheDirectionOfALegacyDriveAction_IsOneUndoableStepThatRestoresThePayload()
    {
        var legacyBytes = Convert.ToBase64String([0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13, 0x00, 0x03, 0x33, 0xC7]);
        var action = new WorkflowAction
        {
            Name = "Drive",
            Type = ActionType.Command,
            Command = new CommandActionPayload { Address = 3, Speed = 50, Direction = "Forward", BytesBase64 = legacyBytes },
        };
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [action] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var command = (CommandViewModel)session.SelectedProject!.Workflows[0].Actions[0];
        session.History.Clear();

        command.ConfirmDirection("Backward");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
            Assert.That((action.Command!.Encoding, action.Command.Direction, action.Command.BytesBase64), Is.EqualTo(((int?)2, "Backward", (string?)null)));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That((action.Command.Encoding, action.Command.Direction, action.Command.BytesBase64), Is.EqualTo(((int?)null, "Forward", legacyBytes)));
            Assert.That(command.IsLegacyEncoding, Is.True);
        }

        session.History.Redo();
        Assert.That((action.Command.Encoding, action.Command.Direction, command.IsLegacyEncoding), Is.EqualTo(((int?)2, "Backward", false)));
    }

    [Test]
    public static void EnteringAnAddressOnAPlaceholderCommand_IsOneUndoableStepThatRestoresThePlaceholder()
    {
        var placeholder = Convert.ToBase64String([0x00]);
        var action = new WorkflowAction
        {
            Name = "New Command",
            Type = ActionType.Command,
            Command = new CommandActionPayload { BytesBase64 = placeholder },
        };
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [action] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var command = (CommandViewModel)session.SelectedProject!.Workflows[0].Actions[0];
        session.History.Clear();

        command.Address = 3;

        Assert.That(session.History.UndoCount, Is.EqualTo(1));
        session.History.Undo();
        Assert.That((action.Command!.Encoding, action.Command.Address, action.Command.BytesBase64), Is.EqualTo(((int?)null, (int?)null, placeholder)));
        session.History.Redo();
        Assert.That((action.Command.Encoding, action.Command.Address, action.Command.BytesBase64), Is.EqualTo(((int?)2, (int?)3, (string?)null)));
    }

    [Test]
    public static void ActionPayloadEdits_OfEveryActionType_AreUndoable()
    {
        var actions = new List<WorkflowAction>
        {
            Say("Say"),
            new() { Name = "Sound", Type = ActionType.Audio, Audio = new AudioActionPayload { FilePath = "a.wav" } },
            new() { Name = "Script", Type = ActionType.ExecuteScript, PowerShell = new PowerShellActionPayload { ScriptPath = "a.ps1", Arguments = "-x" } },
            new() { Name = "Signal", Type = ActionType.SelectSignalAspect, SelectSignalAspect = new SelectSignalAspectActionPayload { BaseAddress = 1, SignalArticleNumber = "A" } },
            new() { Name = "Stop", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new ChangeJourneyStopActionPayload { MoveToNextStop = false } },
            new() { Name = "Display", Type = ActionType.TrainDestinationDisplay, TrainDestinationDisplay = new TrainDestinationDisplayActionPayload { ClearBeforeRender = false } },
        };
        var workflow = new Workflow { Name = "W", Description = "old", Actions = actions };
        var project = new Project { Name = "P", Workflows = [workflow] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!.Workflows[0];

        vm.Description = "new";
        ((AnnouncementViewModel)vm.Actions[0]).Message = "Edited";
        ((AudioViewModel)vm.Actions[1]).FilePath = "b.wav";
        ((PowerShellActionViewModel)vm.Actions[2]).ScriptPath = "b.ps1";
        ((SelectSignalAspectViewModel)vm.Actions[3]).BaseAddress = 9;
        ((ChangeJourneyStopViewModel)vm.Actions[4]).MoveToNextStop = true;
        ((TrainDestinationDisplayViewModel)vm.Actions[5]).ClearBeforeRender = true;
        Assert.That(session.History.UndoCount, Is.EqualTo(7), "one step per edited member");

        while (session.History.CanUndo)
        {
            session.History.Undo();
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(workflow.Description, Is.EqualTo("old"));
            Assert.That(actions[0].Announcement!.Message, Is.EqualTo("Say"));
            Assert.That(actions[1].Audio!.FilePath, Is.EqualTo("a.wav"));
            Assert.That(actions[2].PowerShell!.ScriptPath, Is.EqualTo("a.ps1"));
            Assert.That(actions[3].SelectSignalAspect!.BaseAddress, Is.EqualTo(1));
            Assert.That(actions[4].ChangeJourneyStop!.MoveToNextStop, Is.False);
            Assert.That(actions[5].TrainDestinationDisplay!.ClearBeforeRender, Is.False);
        }
    }

    [Test]
    public static async Task ForwardWorkflowAndActionSteps_RefreshTheProjectRuntimeOnceAndRaiseModelChanged()
    {
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [Say("First"), Say("Second")] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out var runtime);
        using var library = WorkflowLibrary(session);
        var workflow = session.SelectedProject!.Workflows[0];
        var modelChanged = 0;
        session.ModelChanged += (_, _) => modelChanged++;

        void Expect(string step, Action act)
        {
            runtime.Invocations.Clear();
            modelChanged = 0;
            act();
            using (Assert.EnterMultipleScope())
            {
                runtime.Verify(x => x.UpdateAsync(project, It.IsAny<CancellationToken>()), Times.Once, step);
                Assert.That(modelChanged, Is.EqualTo(1), step);
            }
        }

        Expect("add action", () => library.AddActionCommand.Execute(ActionType.Announcement));
        Expect("delete action", () => library.DeleteSelectedActionCommand.Execute(null));
        Expect("move action", () => { library.SelectActionCommand.Execute(workflow.Actions[0]); library.MoveSelectedActionDownCommand.Execute(null); });
        Expect("drag action", () => { workflow.Actions.Move(1, 0); workflow.CommitActionOrder(); });
        runtime.Invocations.Clear();
        await library.CreateWorkflowCommand.ExecuteAsync(null).ConfigureAwait(false);
        Expect("delete workflow", () => library.DeleteSelectedWorkflowCommand.Execute(null));
    }

    [Test]
    public static void CommandEdit_AfterUndoAndRedoOfTheAddress_EncodesTheRedoneAddress()
    {
        var action = new WorkflowAction
        {
            Name = "Drive",
            Type = ActionType.Command,
            Command = new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "Forward" },
        };
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [action] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var command = (CommandViewModel)session.SelectedProject!.Workflows[0].Actions[0];

        command.Address = 7;
        session.History.Undo();
        session.History.Redo();
        command.Speed = 40;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(action.Command!.Address, Is.EqualTo(7));
            Assert.That(command.Address, Is.EqualTo(7));
            Assert.That(command.Speed, Is.EqualTo(40));
        }
    }

    [Test]
    public static void ReorderReplay_WhenTheActionsChangedMeanwhile_IsSkippedAndKeepsTheList()
    {
        var project = new Project { Name = "P", Workflows = [new Workflow { Name = "W", Actions = [Say("First"), Say("Second"), Say("Third")] }] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var library = WorkflowLibrary(session);
        var workflow = session.SelectedProject!.Workflows[0];
        workflow.Actions.Move(2, 0);
        workflow.CommitActionOrder();
        workflow.Actions.RemoveAt(1);

        var undone = session.History.Undo();

        Assert.That((undone, project.Workflows[0].Actions.Count), Is.EqualTo((false, 2)));
    }

    [Test]
    public static async Task JourneyPageSaveFailure_IsShownToTheUser()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out var io, out _);
        session.CurrentSolutionPath = "layout.json";
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "layout.json")).ReturnsAsync((false, (string?)null, "disk full"));
        using var pages = new TestRollingStockPages();
        var page = pages.GetJourneysPage(session, Mock.Of<IRuntimeCommandGateway>(), CreateDispatcher());

        page.AddJourneyCommand.Execute(null);
        await WaitUntilAsync(() => page.JourneyCommandStatus.Length > 0).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(page.JourneyCommandStatus, Does.Contain("could not be saved"));
            Assert.That(project.Journeys, Has.Count.EqualTo(1), "the step itself stays applied and undoable");
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }
    }

    private sealed class ConfirmingDialog : IDialogService
    {
        public Task<bool> ShowConfirmationAsync(
            string title, string message, string confirmButtonText = "Yes", string cancelButtonText = "No", bool isCancelDefault = true) =>
            Task.FromResult(true);

        public Task<DialogChoice> ShowChoiceAsync(
            string title, string message, string primaryButtonText, string secondaryButtonText, string cancelButtonText) =>
            throw new NotSupportedException();
    }
}
