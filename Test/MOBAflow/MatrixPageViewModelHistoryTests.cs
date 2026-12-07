#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.MOBAflow;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Domain;
using Moba.MOBAflow.ViewModel;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Interface;
using Moba.Test.Helpers;

using Moq;

using Windows.UI;

/// <summary>
/// Windows-target history tests for <see cref="MatrixPageViewModel"/>, <c>ViewModel5x5</c>, and <c>View5x5.xaml</c>
/// (<c>FR-006</c>, <c>FR-012</c>, <c>T015</c>).
/// </summary>
[TestFixture]
internal static class MatrixPageViewModelHistoryTests
{
    [Test]
    public static async Task AddRenamePaintClearAndDeleteMatrixAllRecordSharedHistoryStepsAndUndoRedoCleanly()
    {
        var project = new Project { Name = "Matrices" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<Moba.Backend.Interface.IConnectionRuntime>(),
            TestFileServices.CreateMock().Object);
        var dialogs = new Mock<IDialogService>();
        dialogs.Setup(d => d.ShowConfirmationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync(true);

        using var page = new MatrixPageViewModel(session, dialogs.Object, NullLogger<MatrixPageViewModel>.Instance);

        // 1. Add matrix
        page.AddMatrixCommand.Execute(null);
        Assert.That((session.History.UndoCount, project.Matrices.Count, page.Matrices.Count), Is.EqualTo((1, 1, 1)));
        var model = project.Matrices.Single();
        var vm = page.Matrices.Single();

        // 2. Rename matrix (with coalesced Name edits before CommitCoalescing + UI-only SelectedColor exclusion)
        page.SelectedColor = Color.FromArgb(255, 0, 255, 0);
        Assert.That(session.History.UndoCount, Is.EqualTo(1));
        vm.Name = "Signal";
        vm.Name = "Signal Hp0";
        session.History.CommitCoalescing();
        Assert.That((session.History.UndoCount, model.Name), Is.EqualTo((2, "Signal Hp0")));

        // 3. Paint a cell, test cancelled drag stroke rollback, then complete a 3-cell stroke into one step
        vm.PaintCellCommand.Execute(0);
        Assert.That((session.History.UndoCount, model.Cells[0]), Is.EqualTo((3, 0xFF00FF00u)));

        using (vm.BeginEditScope("Cancelled drag stroke"))
        {
            vm.PaintCellCommand.Execute(3);
            vm.PaintCellCommand.Execute(4);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(3), "Uncompleted stroke must roll back without pushing a step.");
            Assert.That(model.Cells[3], Is.EqualTo(MatrixImage.OffColorArgb));
            Assert.That(page.Matrices.Single().GetCellColorArgb(3), Is.EqualTo(MatrixImage.OffColorArgb));
        }

        using (var stroke = vm.BeginEditScope("Paint matrix pixels"))
        {
            vm.PaintCellCommand.Execute(1);
            vm.PaintCellCommand.Execute(2);
            vm.ClearCellCommand.Execute(0);
            stroke?.Complete();
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(4));
            Assert.That((model.Cells[0], model.Cells[1], model.Cells[2]),
                Is.EqualTo((MatrixImage.OffColorArgb, 0xFF00FF00u, 0xFF00FF00u)));
        }

        // 4. Delete matrix
        await page.DeleteMatrixCommand.ExecuteAsync(vm).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((session.History.UndoCount, project.Matrices.Count, page.Matrices.Count), Is.EqualTo((5, 0, 0)));

            // Undo Delete -> restores exact MatrixImage instance and cells
            Assert.That(session.History.Undo(), Is.True);
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.Matrices.Single(), Is.SameAs(model));
            Assert.That(page.Matrices.Single().Name, Is.EqualTo("Signal Hp0"));
            Assert.That(page.Matrices.Single().GetCellColorArgb(1), Is.EqualTo(0xFF00FF00u));
        }

        // Undo grouped stroke -> restores cell 0 green and cells 1,2 off atomically
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(model.Cells[0], Is.EqualTo(0xFF00FF00u));
            Assert.That(model.Cells[1], Is.EqualTo(MatrixImage.OffColorArgb));
            Assert.That(model.Cells[2], Is.EqualTo(MatrixImage.OffColorArgb));
            Assert.That(page.Matrices.Single().GetCellColorArgb(0), Is.EqualTo(0xFF00FF00u));
            Assert.That(page.Matrices.Single().GetCellColorArgb(1), Is.EqualTo(MatrixImage.OffColorArgb));
        }

        // Undo single paint -> cell 0 off
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(model.Cells[0], Is.EqualTo(MatrixImage.OffColorArgb));
        }

        // Undo rename -> "New Matrix"
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((model.Name, page.Matrices.Single().Name), Is.EqualTo(("New Matrix", "New Matrix")));
        }

        // Undo add -> empty
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.True);
            Assert.That((project.Matrices.Count, page.Matrices.Count), Is.EqualTo((0, 0)));
        }

        // Redo step-by-step verifying ViewModel + Domain sync at every step
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True); // Add
            Assert.That(project.Matrices.Single(), Is.SameAs(model));
            Assert.That(page.Matrices.Single().Name, Is.EqualTo("New Matrix"));
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True); // Rename
            Assert.That((model.Name, page.Matrices.Single().Name), Is.EqualTo(("Signal Hp0", "Signal Hp0")));
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True); // Paint cell 0
            Assert.That((model.Cells[0], page.Matrices.Single().GetCellColorArgb(0)), Is.EqualTo((0xFF00FF00u, 0xFF00FF00u)));
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True); // Grouped stroke
            Assert.That((model.Cells[0], model.Cells[1], model.Cells[2]),
                Is.EqualTo((MatrixImage.OffColorArgb, 0xFF00FF00u, 0xFF00FF00u)));
            Assert.That(page.Matrices.Single().GetCellColorArgb(1), Is.EqualTo(0xFF00FF00u));
        }
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Redo(), Is.True); // Delete
            Assert.That((project.Matrices.Count, page.Matrices.Count), Is.EqualTo((0, 0)));
        }

        // Stale Undo when project removed outside history skips safely with status message
        session.Solution.Projects.Remove(project);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.Undo(), Is.False);
            Assert.That(session.History.StatusMessage, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public static void MatrixNameTextBoxInView5x5XamlCommitsOnLostFocus()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "MOBAflow", "Controls", "Matrix", "View5x5.xaml"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(xaml, Does.Contain("UpdateSourceTrigger=LostFocus"));
            Assert.That(xaml, Does.Contain("KeyDown=\"OnNameKeyDown\""));
            Assert.That(xaml, Does.Not.Contain("UpdateSourceTrigger=PropertyChanged"));
            Assert.That(xaml, Does.Not.Contain("TextChanged="));
        }
    }

    [Test]
    public static void EvictedMatrixImageReleasesReferencesForGarbageCollection()
    {
        var project = new Project { Name = "Matrices" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<Moba.Backend.Interface.IConnectionRuntime>(),
            TestFileServices.CreateMock().Object);
        using var page = new MatrixPageViewModel(session, Mock.Of<IDialogService>(), NullLogger<MatrixPageViewModel>.Instance);

        var weakRef = CreateAndEvictMatrix(page, session);
        for (var i = 0; i < 110; i++)
        {
            page.AddMatrixCommand.Execute(null);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.That(weakRef.IsAlive, Is.False);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndEvictMatrix(MatrixPageViewModel page, SolutionSession session)
    {
        page.AddMatrixCommand.Execute(null);
        var model = session.SelectedProject!.Model.Matrices[0];
        session.History.Undo();
        return new WeakReference(model);
    }

    private static IUiDispatcher CreateDispatcher()
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        dispatcher.Setup(value => value.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(func => func());
        return dispatcher.Object;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find Moba.slnx.");
    }
}
#endif
