// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Moba.Domain;
using Moba.Test.Helpers;

using Moq;

/// <summary>Projects and Z21 removal as shared history steps, and the callers that honour a refused removal (<c>FR-006</c>, slice 3A2b).</summary>
internal static partial class SolutionSessionHistoryTests
{
    [Test]
    public static void ProjectAddAndDelete_AreOneStepEachAndRestoreTheSameProjectAtItsIndex()
    {
        var (a, b, c) = (new Project { Name = "A" }, new Project { Name = "B" }, new Project { Name = "C" });
        var session = CreateSession(new Solution { Projects = [a, b, c] }, out _, out var runtime);
        var viewB = session.SolutionViewModel!.Projects[1];

        var added = session.AddProject(new Project { Name = "D" });
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((1, "Add project D")));
        session.RemoveProject(viewB);
        Assert.That((session.History.UndoCount, session.History.UndoDescription), Is.EqualTo((2, "Delete project B")));

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Solution.Projects[1], Is.SameAs(b));
            Assert.That(session.SolutionViewModel.Projects[1], Is.SameAs(viewB));
            Assert.That(session.SelectedProject, Is.SameAs(viewB));
            runtime.Verify(x => x.AddAsync(b, It.IsAny<CancellationToken>()), Times.Once);
        }

        session.History.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Solution.Projects, Is.EqualTo(new[] { a, b, c }));
            Assert.That(session.SolutionViewModel.Projects, Does.Not.Contain(added));
            runtime.Verify(x => x.RemoveAsync(added.Model.Id, It.IsAny<CancellationToken>()), Times.Once);
        }

        session.History.Redo();
        Assert.That(session.Solution.Projects[3].Name, Is.EqualTo("D"));
    }

    [Test]
    public static void LastProjectDelete_Undo_RestoresTheSolutionAsNonEmpty()
    {
        var project = new Project { Name = "A" };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);

        session.RemoveProject(session.SolutionViewModel!.Projects[0]);
        var emptied = (session.HasSolution, session.SelectedProject);
        session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(emptied.HasSolution, Is.False);
            Assert.That(emptied.SelectedProject, Is.Null);
            Assert.That(session.HasSolution, Is.True);
            Assert.That(session.Solution.Projects.Single(), Is.SameAs(project));
        }
    }

    [Test]
    public static void UndoOfProjectAdd_WhileItsRuntimeIsConnected_IsHeldWithAMessageAndKeepsItsStep()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }] }, out _, out var runtime);
        var added = session.AddProject(new Project { Name = "D" });
        var connected = true;
        runtime.SetupGet(x => x.ConnectedProjectIds).Returns(() => connected ? new[] { added.Model.Id } : Array.Empty<Guid>());

        var undone = session.History.Undo();
        var held = (session.Solution.Projects.Contains(added.Model), session.History.UndoCount, session.History.StatusMessage);
        connected = false;
        var undoneAfterDisconnect = session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That(held.Item1, Is.True);
            Assert.That(held.Item2, Is.EqualTo(1));
            Assert.That(held.Item3, Does.Contain("D").And.Contain("Disconnect"));
            Assert.That(undoneAfterDisconnect, Is.True);
            Assert.That(session.Solution.Projects, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static void RedoOfProjectDelete_WhileItsRuntimeIsConnected_IsHeldAndKeepsItsStep()
    {
        var project = new Project { Name = "A" };
        var session = CreateSession(new Solution { Projects = [project, new Project { Name = "B" }] }, out _, out var runtime);
        session.RemoveProject(session.SolutionViewModel!.Projects[0]);
        session.History.Undo();
        runtime.SetupGet(x => x.ConnectedProjectIds).Returns(new[] { project.Id });

        var redone = session.History.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(redone, Is.False);
            Assert.That((session.Solution.Projects.Contains(project), session.History.RedoCount), Is.EqualTo((true, 1)));
        }
    }

    [Test]
    public static void RemoveProject_ThatIsNotPartOfTheSolution_RecordsNothing()
    {
        var session = CreateSession(new Solution { Projects = [new Project { Name = "A" }] }, out _, out _);
        var stray = new Moba.SharedUI.ViewModel.ProjectViewModel(new Project { Name = "X" }, TestViewModelServices.Default);

        session.RemoveProject(stray);

        Assert.That((session.History.UndoCount, session.Solution.Projects.Count), Is.EqualTo((0, 1)));
    }

    [Test]
    public static void Z21Removal_IsOneStepAndUndoRestoresAddressPortAndSerialNumber()
    {
        var project = new Project { Name = "A" };
        project.Z21.IpAddress = "192.168.0.50";
        project.Z21.Port = 21106;
        project.Z21.SerialNumber = 7;
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);

        session.SelectedProject!.RemoveZ21Command.Execute(null);
        var removed = (project.Z21.IpAddress, project.Z21.SerialNumber, session.History.UndoCount, session.History.UndoDescription);
        session.History.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(removed, Is.EqualTo((string.Empty, (uint?)null, 1, "Remove Z21 from project A")));
            Assert.That((project.Z21.IpAddress, project.Z21.Port, project.Z21.SerialNumber), Is.EqualTo(("192.168.0.50", 21106, (uint?)7)));
        }

        session.History.Redo();
        Assert.That(project.Z21.IpAddress, Is.Empty);
    }

    [Test]
    public static void LocomotiveDelete_WhenTheStepIsRefused_KeepsSelectionAndDoesNotReportDeletion()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var project = new Project { Name = "P", Locomotives = [locomotive] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        using var pages = new TestRollingStockPages();
        var page = pages.GetLocomotivesPage(session);
        var view = session.SelectedProject!.Locomotives[0];
        page.SelectedLocomotive = view;
        // The model left its list behind the page's back, so the removal records nothing and is refused.
        project.Locomotives.Clear();

        page.DeleteLocomotiveCommand.Execute(null);

        Assert.That((page.SelectedLocomotive, session.History.UndoCount), Is.EqualTo((view, 0)));
    }

    [Test]
    public static void WhistleRuleDelete_WhenTheStepIsRefused_ReportsItAndKeepsTheSelection()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var project = new Project { Name = "P", Locomotives = [locomotive] };
        var session = CreateSession(new Solution { Projects = [project] }, out _, out _);
        var detector = new Mock<Moba.Backend.Service.Validation.IDigitalAddressConflictDetector>();
        detector.Setup(x => x.Detect(It.IsAny<Project>())).Returns(new Moba.Backend.Service.Validation.DigitalAddressConflictReport([], []));
        var management = TestRollingStockPages.CreateManagement(detector.Object, session);
        management.SetContext(project, locomotive);
        management.AddWhistleRuleCommand.Execute(null);
        var rule = management.SelectedWhistleRule;
        project.LocomotiveWhistleRules.Clear();

        management.DeleteSelectedWhistleRuleCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(management.SelectedWhistleRule, Is.SameAs(rule));
            Assert.That(management.OperationStatus, Is.EqualTo("The whistle rule could not be removed."));
        }
    }
}
