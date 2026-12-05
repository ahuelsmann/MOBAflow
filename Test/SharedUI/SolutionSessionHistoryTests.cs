// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Discovery;
using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Test.Helpers;

using Moq;

[TestFixture]
internal static partial class SolutionSessionHistoryTests
{
    [Test]
    public static async Task Undo_OfEditOnProjectThatIsNoLongerSelected_RefreshesOwningProjectRuntime()
    {
        var (projectA, projectB) = (new Project { Name = "A" }, new Project { Name = "B" });
        var session = CreateSession(new Solution { Projects = [projectA, projectB] }, out _, out var runtime);
        session.SelectedProject!.Name = "A edited";
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        runtime.Invocations.Clear();

        session.History.Undo();
        await Task.Delay(20).ConfigureAwait(false);

        Assert.That(projectA.Name, Is.EqualTo("A"));
        runtime.Verify(x => x.UpdateAsync(projectA, It.IsAny<CancellationToken>()), Times.Once);
        runtime.Verify(x => x.UpdateAsync(projectB, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public static async Task Undo_OfZ21EditOnProjectThatIsNoLongerSelected_ReplacesOwningProjectRuntime()
    {
        var (projectA, projectB) = (new Project { Name = "A" }, new Project { Name = "B" });
        var session = CreateSession(new Solution { Projects = [projectA, projectB] }, out _, out var runtime);
        session.SelectedProject!.Z21IpAddress = "192.168.0.50";
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        runtime.Invocations.Clear();

        session.History.Undo();
        await Task.Delay(20).ConfigureAwait(false);

        runtime.Verify(x => x.ReplaceAsync(projectA, It.IsAny<CancellationToken>()), Times.Once);
        runtime.Verify(x => x.ReplaceAsync(projectB, It.IsAny<CancellationToken>()), Times.Never);
        runtime.Verify(x => x.UpdateAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Test]
    public static async Task UndoOfZ21Assignment_ListsTheFreedZ21AsUnassignedAgain()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }] }, out _, out _);
        var discovery = new Mock<IZ21DiscoveryService>();
        discovery.Setup(x => x.DiscoverAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((DiscoveredZ21[])[new DiscoveredZ21("192.168.0.50", 21105, 7)]);
        var assignment = new Z21AssignmentViewModel(session, discovery.Object, NullLogger<Z21AssignmentViewModel>.Instance);
        await assignment.SearchCommand.ExecuteAsync(null).ConfigureAwait(false);
        assignment.AssignToProject(assignment.UnassignedZ21s[0], session.SelectedProject!);
        var assignedCount = assignment.UnassignedZ21s.Count;

        while (session.History.Undo())
        {
        }

        Assert.That((assignedCount, assignment.UnassignedZ21s.Count), Is.EqualTo((0, 1)));
    }

    [Test]
    public static void RetrackingAfterUndoOnUntrackedSource_UsesFreshSnapshotForNextUndo()
    {
        var projectA = new Project { Name = "A" };
        var session = CreateSession(new Solution { Projects = [projectA, new Project { Name = "B" }] }, out _, out _);
        var viewModelA = session.SelectedProject!;
        viewModelA.Name = "A1";
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        session.History.Undo();
        session.SelectedProject = viewModelA;

        viewModelA.Name = "A2";
        session.History.Undo();

        Assert.That(projectA.Name, Is.EqualTo("A"), "The undo value comes from the refreshed snapshot, not the stale 'A1'.");
    }

    [Test]
    public static void EditInsideSuppressedAutoSave_StillRefreshesSnapshot()
    {
        var project = new Project { Name = "A" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using (session.SuppressAutoSave())
        {
            session.SelectedProject!.Name = "X";
        }

        session.SelectedProject!.Name = "Y";
        session.History.Undo();

        Assert.That(project.Name, Is.EqualTo("X"));
    }

    [Test]
    public static async Task AbortedScope_PersistsAndRefreshesRuntimeSoModelSavedStateAndRuntimeAgree()
    {
        var project = new Project { Name = "P1" };
        var session = CreateSession(new Solution { Projects = [project] }, out var io, out var runtime);
        session.CurrentSolutionPath = "layout.json";
        var savedNames = new List<string>();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "layout.json"))
            .Callback<Solution, string?>((solution, _) => savedNames.Add(solution.Projects[0].Name))
            .ReturnsAsync((true, "layout.json", (string?)null));

        using (session.History.BeginScope("Aborted"))
        {
            session.SelectedProject!.Name = "Edited";
        }

        await WaitUntilAsync(() => savedNames.Count > 0 && savedNames[^1] == "P1").ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Name, Is.EqualTo("P1"));
            Assert.That(savedNames[^1], Is.EqualTo("P1"), "The last saved state is the rolled-back one.");
            Assert.That(session.History.UndoCount, Is.Zero);
        }

        runtime.Verify(x => x.UpdateAsync(project, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Test]
    public static async Task UndoAndRedo_SaveOnceRefreshRuntimeOnceAndSendNothingToZ21OrCounters()
    {
        var project = new Project { Name = "P1" };
        var z21 = new Mock<IZ21>();
        z21.SetupGet(value => value.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings);
        counters.Set(1, 14);
        using var runtime = TestRuntimes.Create(z21.Object, counters, new TestRuntimeOptions { Settings = settings });
        var io = TestFileServices.CreateMock();
        var saveCount = 0;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "layout.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "layout.json", (string?)null));
        var session = TestSolutionSessions.Create(new Solution { Projects = [project] }, CreateDispatcher(), runtime, io.Object);
        session.CurrentSolutionPath = "layout.json";
        session.SelectedProject!.Name = "P1 Renamed";
        await WaitUntilAsync(() => saveCount > 0).ConfigureAwait(false);
        var (commandsBefore, savesBefore, modelChanged) = (SentCommands(z21), saveCount, 0);
        session.ModelChanged += (_, _) => modelChanged++;

        session.History.Undo();
        session.History.Redo();
        await WaitUntilAsync(() => saveCount == savesBefore + 2).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Name, Is.EqualTo("P1 Renamed"));
            Assert.That(modelChanged, Is.EqualTo(2), "One change notification per step.");
            Assert.That(saveCount, Is.EqualTo(savesBefore + 2), "One save per step.");
            Assert.That(SentCommands(z21), Is.EqualTo(commandsBefore), "Undo/redo send nothing to the Z21.");
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(14UL), "InPort counters are untouched.");
        }
    }

    [Test]
    public static async Task NewSolutionAndLoad_ClearHistoryOnSuccessAndKeepItOnCancelOrFailure()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "Old" }] }, out var io, out _);
        session.SelectedProject!.Name = "Edited";
        io.Setup(x => x.SaveAsAsync(It.IsAny<Solution>())).ReturnsAsync((false, (string?)null, (string?)null));
        await session.NewSolutionAsync().ConfigureAwait(false);
        Assert.That(session.History.UndoCount, Is.EqualTo(1), "A cancelled New keeps the history.");

        io.Setup(x => x.LoadFromPathAsync("broken.json")).ReturnsAsync(((Solution?)null, (string?)null, "disk error"));
        await Assert.ThatAsync(
            async () => await session.LoadSolutionFromPathAsync("broken.json").ConfigureAwait(false),
            Throws.InvalidOperationException).ConfigureAwait(false);
        Assert.That(session.History.UndoCount, Is.EqualTo(1), "A failed load keeps the history.");

        io.Setup(x => x.LoadFromPathAsync("valid.json"))
            .ReturnsAsync((new Solution { Projects = [new Project { Name = "Loaded" }] }, "valid.json", (string?)null));
        await session.LoadSolutionFromPathAsync("valid.json").ConfigureAwait(false);
        Assert.That((session.History.CanUndo, session.History.CanRedo), Is.EqualTo((false, false)));
    }

    [Test]
    public static void NonPersistentAndSearchProperties_AreExcludedFromHistory()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "P1" }] }, out _, out _);
        var uiOnly = new UiOnlySource();
        session.TrackChanges(uiOnly);
        uiOnly.IsSelected = true;
        uiOnly.SearchText = "abc";

        Assert.That(session.History.UndoCount, Is.Zero);
    }

    [Test]
    public static void Undo_WhenTrackedWorkflowRemovedOutsideHistory_SkipsWithStatusMessage()
    {
        var workflow = new Workflow { Name = "Station Arrival" };
        var project = new Project { Name = "P1", Workflows = [workflow] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var workflowVm = session.SelectedProject!.Workflows[0];
        workflowVm.Name = "Edited";
        project.Workflows.Remove(workflow);
        session.SelectedProject.Workflows.Remove(workflowVm);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.False);
            Assert.That(session.History.StatusMessage, Is.Not.Null.And.Not.Empty);
        }
    }

    private static int SentCommands(Mock<IZ21> z21) => z21.Invocations.Count(static i => !i.Method.IsSpecialName);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private static IUiDispatcher CreateDispatcher()
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        dispatcher.Setup(value => value.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(func => func());
        return dispatcher.Object;
    }

    private static SolutionSession CreateSession(
        Solution solution, out Mock<ISolutionIoService> io, out Mock<IProjectRuntimeHost> runtime)
    {
        io = TestFileServices.CreateMock();
        runtime = new Mock<IProjectRuntimeHost>();
        runtime.SetupGet(x => x.ConnectedProjectIds).Returns(Array.Empty<Guid>());
        return new SolutionSession(
            solution, io.Object, CreateDispatcher(), runtime.Object, NullLogger<SolutionSession>.Instance, TestViewModelServices.Default);
    }

    private sealed partial class UiOnlySource : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        private bool _isSelected;
        private string _searchText = string.Empty;

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public string SearchText
        {
            get => _searchText;
            set => SetProperty(ref _searchText, value);
        }
    }
}
