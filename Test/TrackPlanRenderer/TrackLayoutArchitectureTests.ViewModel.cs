// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.TrackPlanRenderer;

using global::Moba.SharedUI.Configuration;
using global::Moba.SharedUI.Interface;
using global::Moba.SharedUI.Service;
using global::Moba.SharedUI.Desktop.Service;
using global::Moba.SharedUI.Desktop.ViewModel;
using global::Moba.TrackLibrary.PikoA;
using global::Moba.TrackPlan.Editor;
using global::Moba.Test.Helpers;

using Moq;

internal sealed partial class TrackLayoutArchitectureTests
{
    [Test]
    public void Selection_Should_ProjectSummaryAndCommandAvailability()
    {
        using var context = CreateViewModel();
        var viewModel = context.ViewModel;
        var plan = context.Plan;
        var segment = new PlacedSegment(new G231(), 12, 34, 15);
        plan.AddSegment(segment);

        viewModel.SelectTrack(segment.Segment.No);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.SelectedTrackId, Is.EqualTo(segment.Segment.No));
            Assert.That(viewModel.SelectionSummary, Does.Contain("G231"));
            Assert.That(viewModel.SelectionSummary, Does.Contain("X=12 mm"));
            Assert.That(viewModel.CanDeleteSelectedTrack, Is.True);
            Assert.That(viewModel.CanRotateSelectedTrack, Is.True);
        }
    }

    [Test]
    public void UndoAndRedoCommands_Should_UpdateStatusAndHistoryState()
    {
        using var context = CreateViewModel();
        var viewModel = context.ViewModel;
        var plan = context.Plan;
        viewModel.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);

        viewModel.Undo();
        var undoStatus = viewModel.StatusText;
        viewModel.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoStatus, Is.EqualTo("Undid: Place track G231"));
            Assert.That(viewModel.StatusText, Is.EqualTo("Redid: Place track G231"));
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public async Task ValidateAsync_Should_UseDialogServiceAndExposeMessages()
    {
        var dialogService = new Mock<IDialogService>();
        dialogService
            .Setup(service => service.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(false);
        using var context = CreateViewModel(dialogService.Object);
        var viewModel = context.ViewModel;
        var plan = context.Plan;
        plan.AddSegment(new PlacedSegment(new G231(), 0, 0, 0));

        await viewModel.ValidateAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.ValidationMessages, Has.Some.Contains("open track ends"));
            Assert.That(viewModel.StatusText, Does.StartWith("Validation completed:"));
            dialogService.Verify(service => service.ShowConfirmationAsync(
                "Validation Completed",
                It.Is<string>(message => message.Contains("open track ends", StringComparison.Ordinal)),
                "OK",
                "Cancel",
                false), Times.Once);
        }
    }

    [Test]
    public void UndoAndRedoCommands_Should_ExposeTooltipsAndReflectExternalSharedHistoryChanges()
    {
        var history = new SolutionHistoryService();
        using var context = CreateViewModel(historyService: history);
        var viewModel = context.ViewModel;

        var externalValue = 0;
        history.Record("Rename locomotive BR 110", () => externalValue = 0, () => externalValue = 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.CanUndo, Is.True);
            Assert.That(viewModel.UndoCommand.CanExecute(null), Is.True);
            Assert.That(viewModel.UndoTooltip, Is.EqualTo("Undo: Rename locomotive BR 110"));
            Assert.That(viewModel.RedoTooltip, Is.EqualTo("Redo"));
        }

        viewModel.UndoCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(externalValue, Is.Zero);
            Assert.That(viewModel.CanUndo, Is.False);
            Assert.That(viewModel.CanRedo, Is.True);
            Assert.That(viewModel.RedoTooltip, Is.EqualTo("Redo: Rename locomotive BR 110"));
        }
    }

    [Test]
    public void UndoCommand_WhenStepTargetIsMissing_Should_SurfaceHistoryStatusMessage()
    {
        var history = new SolutionHistoryService();
        using var context = CreateViewModel(historyService: history);
        var viewModel = context.ViewModel;
        history.Record("Edit deleted project", () => { }, () => { }, canApply: () => false);

        viewModel.UndoCommand.Execute(null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(viewModel.CanUndo, Is.False);
            Assert.That(viewModel.HistoryStatusMessage, Does.Contain("no longer exists"));
            Assert.That(viewModel.StatusText, Does.Contain("no longer exists"));
        }
    }

    [Test]
    public void UndoCommand_WhenStepThrowsAggregateException_Should_SurfaceStatusWithoutThrowing()
    {
        var history = new SolutionHistoryService();
        using var context = CreateViewModel(historyService: history);
        var viewModel = context.ViewModel;
        history.Record("Broken step", () => throw new InvalidOperationException("boom"), () => { });

        Assert.That(() => viewModel.UndoCommand.Execute(null), Throws.Nothing);
        Assert.That(viewModel.HistoryStatusMessage, Does.Contain("Broken step").And.Contain("failed"));
    }

    private static ViewModelTestContext CreateViewModel(
        IDialogService? dialogService = null,
        ISolutionHistoryService? historyService = null) =>
        new(dialogService, historyService);

    private sealed partial class ViewModelTestContext : IDisposable
    {
        private readonly TrackPlanEditorService _editorService;

        public ViewModelTestContext(
            IDialogService? dialogService,
            ISolutionHistoryService? historyService)
        {
            Plan = new EditableTrackPlan();
            _editorService = new TrackPlanEditorService(
                Plan,
                new TrackPlanInteractionService(Plan, TrackPlanTestGeometry.PikoA),
                TrackPlanTestGeometry.PikoA,
                new SelectionService(),
                historyService ?? new SolutionHistoryService());
            ViewModel = new TrackPlanViewModel(
                _editorService,
                dialogService ?? Mock.Of<IDialogService>(),
                TestLayouts.Create(new UiSettings()));
        }

        public TrackPlanViewModel ViewModel { get; }

        public EditableTrackPlan Plan { get; }

        public void Dispose()
        {
            ViewModel.Dispose();
            _editorService.Dispose();
        }
    }
}
