// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Backend.Interface;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;

using Moq;

using System.Collections.ObjectModel;

/// <summary>Rolling stock, whistle rules, trains and consist rows as shared history steps (<c>FR-006</c>, <c>FR-012</c>, slice 3A1).</summary>
internal static partial class SolutionSessionHistoryTests
{
    [Test]
    public static void LocomotiveAddAndDelete_AreOneStepEachAndRestoreTheSameInstanceAtItsIndex()
    {
        var (first, second) = (new Locomotive { Name = "BR 110" }, new Locomotive { Name = "BR 140" });
        var project = new Project { Name = "P", Locomotives = [first, second] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetLocomotivesPage(session);
        var vm = session.SelectedProject!;

        page.AddLocomotiveCommand.Execute(null);
        var added = project.Locomotives[2];
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, $"Add locomotive {added.Name}")));
        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Locomotives, Is.EqualTo(new[] { first, second }));
            Assert.That(vm.Locomotives, Has.Count.EqualTo(2));
        }

        session.History.Redo();
        Assert.That(project.Locomotives[2], Is.SameAs(added));

        page.SelectedLocomotive = vm.Locomotives[0];
        var wrapper = vm.Locomotives[0];
        page.DeleteLocomotiveCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((2, "Delete locomotive BR 110")));
            Assert.That(project.Locomotives, Is.EqualTo(new[] { second, added }));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Locomotives[0], Is.SameAs(first));
            Assert.That(vm.Locomotives[0], Is.SameAs(wrapper));
            Assert.That(first.Id, Is.EqualTo(wrapper.Model.Id));
        }

        session.History.Redo();
        Assert.That(project.Locomotives, Does.Not.Contain(first));
    }

    [Test]
    public static void RedoOfDelete_WhenTheLocomotiveBecameControlled_IsBlockedAndKeepsItsStep()
    {
        var locomotive = new Locomotive { Name = "BR 110", DigitalAddress = 3 };
        var project = new Project { Name = "P", Locomotives = [locomotive] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var current = new List<MobaRuntimeSnapshot>();
        var snapshots = new Mock<IProjectRuntimeSnapshots>();
        snapshots.SetupGet(x => x.Snapshots).Returns(() => current.ToArray());
        void Publish(bool connected)
        {
            current.Clear();
            current.Add(new MobaRuntimeSnapshot
            {
                ProjectId = project.Id,
                IsConnected = connected,
                LocomotiveStates = new Dictionary<int, LocomotiveRuntimeSnapshot> { [3] = new() { Address = 3 } }
            });
            snapshots.Raise(x => x.RuntimeSnapshotChanged += null, new ProjectRuntimeSnapshotEventArgs(current[0]));
        }

        using var pages = new TestRollingStockPages();
        var page = pages.GetLocomotivesPage(session, runtimeSnapshots: snapshots.Object);
        page.SelectedLocomotive = session.SelectedProject!.Locomotives[0];
        page.DeleteLocomotiveCommand.Execute(null);
        session.History.Undo();

        Publish(connected: true);
        var redone = session.History.Redo();
        var whileControlled = (project.Locomotives.Contains(locomotive), session.History.RedoCount, session.History.StatusMessage);
        Publish(connected: false);
        var redoneAfterRelease = session.History.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(redone, Is.False);
            Assert.That(whileControlled.Item1, Is.True);
            Assert.That(whileControlled.Item2, Is.EqualTo(1));
            Assert.That(whileControlled.Item3, Does.Contain("BR 110").And.Contain("Stop controlling"));
            Assert.That(redoneAfterRelease, Is.True);
            Assert.That(project.Locomotives, Is.Empty);
        }
    }

    [Test]
    public static void UndoOfAdd_WhileTheRemovalIsVetoed_KeepsTheItemAndTheStep()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;
        var model = new Locomotive { Name = "BR 110" };
        var vetoed = true;
        SolutionHistoryEdits.Add(session, "Add locomotive BR 110", project, project.Locomotives, vm.Locomotives, model,
            new LocomotiveViewModel(model), removeGuard: () => vetoed ? "Stop controlling it." : null);

        var undone = session.History.Undo();
        var (held, undoCount, message) = (project.Locomotives.Contains(model), session.History.UndoCount, session.History.StatusMessage);
        vetoed = false;
        var undoneAfter = session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That((held, undoCount, message), Is.EqualTo((true, 1, "Stop controlling it.")));
            Assert.That((undoneAfter, project.Locomotives), Is.EqualTo((true, new List<Locomotive>())));
        }
    }

    [Test]
    public static void Remove_WhenTheGuardForbidsOrTheWrapperIsMissing_RecordsNothing()
    {
        var model = new Locomotive { Name = "BR 110" };
        var project = new Project { Name = "P", Locomotives = [model] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;

        var vetoed = SolutionHistoryEdits.Remove(session, "Delete locomotive BR 110", project, project.Locomotives, vm.Locomotives,
            model, vm.Locomotives[0], removeGuard: () => "no");
        var strayWrapper = SolutionHistoryEdits.Remove(session, "Delete locomotive BR 110", project, project.Locomotives, vm.Locomotives,
            model, new LocomotiveViewModel(model));

        using (Assert.EnterMultipleScope())
        {
            Assert.That((vetoed, strayWrapper), Is.EqualTo((false, false)));
            Assert.That((project.Locomotives, vm.Locomotives.Count, session.History.UndoCount), Is.EqualTo((new List<Locomotive> { model }, 1, 0)));
        }
    }

    [Test]
    public static async Task SaveFailureAfterAStep_IsReportedToTheCaller()
    {
        var project = new Project { Name = "P" };
        var solution = new Solution { Projects = [project] };
        var session = new Mock<ISolutionSession>();
        session.SetupGet(x => x.Solution).Returns(solution);
        session.SetupGet(x => x.History).Returns(new global::Moba.SharedUI.Service.SolutionHistoryService());
        session.Setup(x => x.SaveSolutionInternalAsync()).Returns(Task.FromException(new IOException("disk full")));
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var projectVm = new ProjectViewModel(project, TestViewModelServices.Default);
        var model = new Locomotive { Name = "BR 110" };

        SolutionHistoryEdits.Add(session.Object, "Add locomotive BR 110", project, project.Locomotives, projectVm.Locomotives, model,
            new LocomotiveViewModel(model), onSaveFailed: ex => failure.TrySetResult(ex));

        var reported = await failure.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(reported.Message, Is.EqualTo("disk full"));
    }

    [Test]
    public static void LocomotiveDelete_UsedInTrainConsist_UndoRestoresTheReferenceAndTheRowName()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var train = new Train { Name = "Express", Vehicles = [new Vehicle { VehicleId = locomotive.Id, VehicleKind = TrainVehicleKind.Locomotive }] };
        var project = new Project { Name = "P", Locomotives = [locomotive], Trains = [train] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetLocomotivesPage(session);
        var trainVm = session.SelectedProject!.Trains[0];
        trainVm.RefreshVehicleItems();
        page.SelectedLocomotive = session.SelectedProject.Locomotives[0];

        page.DeleteLocomotiveCommand.Execute(null);
        var nameWhileDeleted = trainVm.VehicleItems.Single().DisplayName;
        session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nameWhileDeleted, Is.EqualTo("Unknown Locomotive"));
            Assert.That(train.Vehicles.Single().VehicleId, Is.EqualTo(locomotive.Id));
            Assert.That(trainVm.VehicleItems.Single().DisplayName, Is.EqualTo("BR 110"));
            Assert.That(project.Locomotives, Is.EqualTo(new[] { locomotive }));
        }
    }

    [Test]
    public static void WhistleRuleAddAndDelete_AreOneStepEachAndUndoable()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var project = new Project { Name = "P", Locomotives = [locomotive] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var detector = new Mock<Moba.Backend.Service.Validation.IDigitalAddressConflictDetector>();
        detector.Setup(x => x.Detect(It.IsAny<Project>())).Returns(new Moba.Backend.Service.Validation.DigitalAddressConflictReport([], []));
        var management = TestRollingStockPages.CreateManagement(detector.Object, session);
        management.SetContext(project, locomotive);

        management.AddWhistleRuleCommand.Execute(null);
        var rule = project.LocomotiveWhistleRules.Single();
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Add whistle rule Station whistle of BR 110")));
        management.DeleteSelectedWhistleRuleCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.LocomotiveWhistleRules, Is.Empty);
            Assert.That(management.WhistleRules, Is.Empty);
            Assert.That(management.SelectedWhistleRule, Is.Null);
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.LocomotiveWhistleRules.Single(), Is.SameAs(rule));
            Assert.That(management.WhistleRules.Single(), Is.SameAs(rule));
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.LocomotiveWhistleRules, Is.Empty);
            Assert.That(management.WhistleRules, Is.Empty);
        }

        session.History.Redo();
        session.History.Redo();
        Assert.That(project.LocomotiveWhistleRules, Is.Empty);
    }

    [Test]
    public static void Add_WhenAViewInsertFails_RollsBackAndRecordsNothingAndRethrows()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        List<Locomotive> models = [];
        FailingViews views = [];
        var model = new Locomotive { Name = "BR 110" };

        Assert.Throws<InvalidOperationException>(() => SolutionHistoryEdits.Add(
            session, "Add locomotive BR 110", project, models, views, model, new LocomotiveViewModel(model)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(models, Is.Empty);
            Assert.That(session.History.UndoCount, Is.Zero);
        }
    }

    [Test]
    public static void Edits_FailClosedOnNullPayloadsAndMissingItems()
    {
        var project = new Project { Name = "P" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var vm = session.SelectedProject!;
        var model = new Locomotive { Name = "BR 110" };
        var view = new LocomotiveViewModel(model);

        using (Assert.EnterMultipleScope())
        {
            Assert.Throws<ArgumentNullException>(() => SolutionHistoryEdits.Add(session, "Add", project, project.Locomotives, vm.Locomotives, null!, view));
            Assert.Throws<ArgumentNullException>(() => SolutionHistoryEdits.Add(session, "Add", project, project.Locomotives, vm.Locomotives, model, null!));
            Assert.Throws<ArgumentException>(() => SolutionHistoryEdits.Add(session, " ", project, project.Locomotives, vm.Locomotives, model, view));
            Assert.That(SolutionHistoryEdits.Remove(session, "Delete", project, project.Locomotives, vm.Locomotives, model, view), Is.False);
            Assert.That(session.History.UndoCount, Is.Zero);
        }
    }

    [Test]
    public static void RemovedProject_MakesUndoOfItsRollingStockStepSkipWithAMessage()
    {
        var (a, b) = (new Project { Name = "A" }, new Project { Name = "B" });
        var session = CreateSession(new Solution { Projects = [a, b] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetLocomotivesPage(session);
        page.AddLocomotiveCommand.Execute(null);
        // The project leaves the solution behind the history's back (a normal delete is a step of its own).
        session.Solution.Projects.Remove(a);

        var undone = session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That(a.Locomotives, Has.Count.EqualTo(1));
            Assert.That(session.History.StatusMessage, Is.Not.Empty);
        }
    }

    private sealed partial class FailingViews : ObservableCollection<LocomotiveViewModel>
    {
        protected override void InsertItem(int index, LocomotiveViewModel item) => throw new InvalidOperationException("view failed");
    }
}
