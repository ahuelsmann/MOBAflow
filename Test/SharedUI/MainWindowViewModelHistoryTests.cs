// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging;

using Moba.Backend.Interface;
using Moba.Backend.Model;
using Moba.Contracts.Runtime;
using Moba.Common.Events;
using Moba.Domain;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.Test.Helpers;

using Moq;

/// <summary>Shell Undo/Redo: command state, tooltips, failure handling, shortcut wiring and text-edit commit.</summary>
[TestFixture]
internal static class MainWindowViewModelHistoryTests
{
    [Test]
    public static void Commands_FollowTheSharedHistory()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        var initial = (viewModel.CanUndo, viewModel.CanRedo, viewModel.UndoCommand.CanExecute(null), viewModel.RedoCommand.CanExecute(null));

        session.SelectedProject!.Name = "Edited";
        var afterEdit = (viewModel.CanUndo, viewModel.CanRedo, viewModel.UndoCommand.CanExecute(null), viewModel.RedoCommand.CanExecute(null));
        viewModel.UndoCommand.Execute(null);
        var afterUndo = (viewModel.CanUndo, viewModel.CanRedo, viewModel.UndoCommand.CanExecute(null), viewModel.RedoCommand.CanExecute(null));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initial, Is.EqualTo((false, false, false, false)));
            Assert.That(afterEdit, Is.EqualTo((true, false, true, false)));
            Assert.That(afterUndo, Is.EqualTo((false, true, false, true)));
            Assert.That(session.SelectedProject.Name, Is.EqualTo("Original"));
        }
    }

    [Test]
    public static void Tooltips_ShowTheStepDescription()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        var empty = (viewModel.UndoTooltip, viewModel.RedoTooltip);
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        session.SelectedProject!.Name = "Edited";
        var afterEdit = viewModel.UndoTooltip;
        viewModel.UndoCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(empty, Is.EqualTo(("Undo", "Redo")));
            Assert.That(afterEdit, Is.EqualTo("Undo: Edit Name"));
            Assert.That(viewModel.RedoTooltip, Is.EqualTo("Redo: Edit Name"));
            Assert.That(changed, Does.Contain(nameof(MainWindowViewModel.UndoTooltip)).And.Contain(nameof(MainWindowViewModel.CanRedo)));
        }
    }

    [Test]
    public static void UndoAndRedo_AnnounceTheStepForScreenReaders()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        var announcements = new List<string>();
        viewModel.HistoryAnnouncementRaised += (_, e) => announcements.Add(e.Text);
        session.SelectedProject!.Name = "Edited";

        viewModel.UndoCommand.Execute(null);
        viewModel.RedoCommand.Execute(null);

        Assert.That(announcements, Is.EqualTo((string[])["Undid: Edit Name", "Redid: Edit Name"]));
    }

    [Test]
    public static void Undo_WhenTheStepTargetIsGone_ShowsADismissableStatus()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.History.Record("Edit gone", () => { }, () => { }, canApply: () => false);

        var announcements = new List<string>();
        viewModel.HistoryAnnouncementRaised += (_, e) => announcements.Add(e.Text);

        viewModel.UndoCommand.Execute(null);
        var shown = (viewModel.HasHistoryStatusMessage, viewModel.HistoryStatusMessage);
        viewModel.DismissHistoryStatusCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shown.HasHistoryStatusMessage, Is.True);
            Assert.That(shown.HistoryStatusMessage, Does.Contain("no longer exists"));
            Assert.That(viewModel.HasHistoryStatusMessage, Is.False);
            Assert.That(announcements, Is.Empty, "A skipped step is announced once, by the polite InfoBar.");
        }
    }

    [Test]
    public static void UndoCommand_WhenTheStepFailsWithAnAggregateException_ShowsTheStatusAndDoesNotThrow()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        var announcements = new List<string>();
        viewModel.HistoryAnnouncementRaised += (_, e) => announcements.Add(e.Text);
        session.History.Record("Edit broken", () => throw new InvalidOperationException("boom"), () => { });

        Assert.That(() => viewModel.UndoCommand.Execute(null), Throws.Nothing);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.HistoryStatusMessage, Does.Contain("Edit broken").And.Contain("failed"));
            Assert.That(announcements, Is.Empty, "A failed step is announced once, by the polite InfoBar, not twice.");
        }
    }

    [Test]
    public static void RedoCommand_WhenASubscriberThrows_ShowsAFallbackStatusAndDoesNotThrow()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "Edited";
        viewModel.UndoCommand.Execute(null);
        session.History.StepApplied += (_, _) => throw new InvalidOperationException("subscriber");

        Assert.That(() => viewModel.RedoCommand.Execute(null), Throws.Nothing);

        Assert.That(viewModel.HistoryStatusMessage, Does.Contain("Redo"));
    }

    [Test]
    public static void Shortcut_InsideATextInput_YieldsAndDoesNotChangeTheSolution()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "Edited";

        var handled = viewModel.TryHandleHistoryShortcut(HistoryShortcut.Undo, new TextBox());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(handled, Is.False);
            Assert.That(session.SelectedProject.Name, Is.EqualTo("Edited"));
            Assert.That(session.History.CanUndo, Is.True);
        }
    }

    [TestCase(HistoryShortcut.Undo)]
    [TestCase(HistoryShortcut.Redo)]
    public static void Shortcut_WhileAContentDialogIsOpen_YieldsAndLeavesTheSolutionAndBothHistoryStacksUntouched(HistoryShortcut shortcut)
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);

        // Seed one undo step and one redo step: edit, edit, undo.
        session.SelectedProject!.Name = "First edit";
        session.History.CommitCoalescing();
        session.SelectedProject.Name = "Second edit";
        session.History.CommitCoalescing();
        viewModel.UndoCommand.Execute(null);
        var (undoCount, redoCount) = (session.History.UndoCount, session.History.RedoCount);

        var handled = viewModel.TryHandleHistoryShortcut(shortcut, new Button(), modalDialogOpen: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((undoCount, redoCount), Is.EqualTo((1, 1)), "Fixture: one undo step and one redo step must be available.");
            Assert.That(handled, Is.False, "The key must pass on to the dialog, not be swallowed.");
            Assert.That(session.SelectedProject.Name, Is.EqualTo("First edit"));
            Assert.That((session.History.UndoCount, session.History.RedoCount), Is.EqualTo((1, 1)));
            Assert.That((session.History.CanUndo, session.History.CanRedo), Is.EqualTo((true, true)));
        }
    }

    [Test]
    public static void Shortcut_OutsideATextInput_UndoesAndRedoes()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "Edited";

        var undone = viewModel.TryHandleHistoryShortcut(HistoryShortcut.Undo, new Button());
        var afterUndo = session.SelectedProject.Name;
        var redone = viewModel.TryHandleHistoryShortcut(HistoryShortcut.Redo, null);
        var nothingLeft = viewModel.TryHandleHistoryShortcut(HistoryShortcut.Redo, null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((undone, redone, nothingLeft), Is.EqualTo((true, true, true)), "The shell owns the key even with nothing to redo.");
            Assert.That(afterUndo, Is.EqualTo("Original"));
            Assert.That(session.SelectedProject.Name, Is.EqualTo("Edited"));
        }
    }

    [Test]
    public static void Shortcut_InPasswordBoxOrTextBox_NeverRunsUndoOrRedoForAnyShortcut()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "Edited";
        viewModel.UndoCommand.Execute(null);

        var results = new[] { new PasswordBox(), (object)new TextBox() }
            .SelectMany(element => new[] { HistoryShortcut.Undo, HistoryShortcut.Redo }
                .Select(shortcut => viewModel.TryHandleHistoryShortcut(shortcut, element)))
            .ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(results, Has.All.False);
            Assert.That(session.SelectedProject.Name, Is.EqualTo("Original"));
            Assert.That(session.History.CanRedo, Is.True);
        }
    }

    [Test]
    public static void TextEdits_WithoutACommit_MergeIntoOneStep_AndFocusChangeSealsEachCommit()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "A";
        session.SelectedProject.Name = "AB";
        var merged = session.History.UndoCount;

        viewModel.NotifyFocusChanged(new TextBox(), new Button());
        session.SelectedProject.Name = "ABC";
        var afterLostFocus = session.History.UndoCount;
        viewModel.NotifyFocusChanged(new Button(), new TextBox());
        session.SelectedProject.Name = "ABCD";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(merged, Is.EqualTo(1));
            Assert.That(afterLostFocus, Is.EqualTo(2));
            Assert.That(session.History.UndoCount, Is.EqualTo(3));
        }
    }

    [Test]
    public static void FocusMovingBetweenNonTextElements_DoesNotSealTheOpenEdit()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "A";

        viewModel.NotifyFocusChanged(new Button(), new Button());
        session.SelectedProject.Name = "AB";

        Assert.That(session.History.UndoCount, Is.EqualTo(1));
    }

    [Test]
    public static void EnterInATextInput_SealsTheOpenEdit()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        session.SelectedProject!.Name = "A";

        viewModel.NotifyTextInputCommitted(new TextBox());
        session.SelectedProject.Name = "AB";

        Assert.That(session.History.UndoCount, Is.EqualTo(2));
    }

    [Test]
    public static async Task AfterShutdown_HistoryChangesNoLongerRaiseShellNotifications()
    {
        using var pages = new TestRollingStockPages();
        var (viewModel, session) = Create(pages);
        await viewModel.PrepareForShutdownAsync().ConfigureAwait(false);
        var raised = false;
        viewModel.PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(MainWindowViewModel.CanUndo);

        session.History.Record("Late", () => { }, () => { });

        Assert.That(raised, Is.False);
    }

    private static (MainWindowViewModel ViewModel, SolutionSession Session) Create(TestRollingStockPages pages)
    {
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        runtime.Setup(value => value.DisconnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        runtime.Setup(value => value.ActivateProjectAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        var solution = new Solution { Projects = [new Project { Name = "Original" }] };
        var session = TestSolutionSessions.Create(solution, dispatcher.Object, runtime.Object);
        var eventBus = new Mock<IEventBus>().Object;
        var settings = TestSettingsPages.Create(new UiSettings(), dispatcher.Object);
        var trains = pages.GetTrainsPage(session, runtime.Object, null);
        var viewModel = new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            new LocalRuntimeCommandGateway(runtime.Object),
            eventBus,
            settings,
            trains,
            pages.GetStationsPage(session, runtime.Object, eventBus, null),
            pages.GetJourneysPage(session, new LocalRuntimeCommandGateway(runtime.Object), dispatcher.Object),
            pages.GetProjectDiagnostics(session, trains),
            pages.GetSystemStatus(eventBus, session, settings),
            session,
            new Mock<ILogger<MainWindowViewModel>>().Object,
            new NullDialogService());
        return (viewModel, session);
    }

    private sealed class TextBox;

    private sealed class PasswordBox;

    private sealed class Button;
}
