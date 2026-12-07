// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Common.Extension;

using Controls.SignalBox;

using Domain;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

using SharedUI.Desktop.ViewModel;
using SharedUI.Desktop.Service;

using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

sealed partial class SignalBoxPage : IDisposable
{
    private static readonly Action<ILogger, Exception?> LogSignalBoxChangeFailure =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(1, nameof(LogSignalBoxChangeFailure)),
            "Apply signal-box property change failed");

    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<SignalBoxPage> _logger;
    private readonly SignalBoxPropertiesViewModel _propertiesViewModel;

    private double _toolboxExpandedWidth = 240;
    private double _canvasExpandedStarValue = 3;
    private double _propertiesExpandedStarValue = 1;

    public SignalBoxPageViewModel ViewModel { get; }
    public InterlockingControlViewModel InterlockingViewModel { get; }

    private SignalBoxPlanViewModel? _planViewModel;
    private (SbElement Element, FocusState State)? _pendingRestoreFocus;

    public SignalBoxPage(
        SignalBoxPageViewModel viewModel,
        InterlockingControlViewModel interlockingViewModel,
        SignalBoxPropertiesViewModel propertiesViewModel,
        LayoutPersistenceService layout,
        ILogger<SignalBoxPage> logger,
        ILogger<SignalBoxCanvasControl> signalBoxCanvasLogger)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(interlockingViewModel);
        ArgumentNullException.ThrowIfNull(propertiesViewModel);

        ViewModel = viewModel;
        InterlockingViewModel = interlockingViewModel;
        _propertiesViewModel = propertiesViewModel;
        _layout = layout;
        _logger = logger;

        InitializeComponent();

        PropertiesControl.EditorViewModel = _propertiesViewModel;
        CanvasControl.AttachLogger(signalBoxCanvasLogger);

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnSignalBoxRuntimeStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RefreshSignalBoxRuntimeVisuals);
    }

    private void RefreshSignalBoxRuntimeVisuals()
    {
        PropertiesControl?.RefreshAspectDisplay();

        if (_planViewModel == null)
        {
            return;
        }

        // Refreshing recreates each signal's focus target; keep keyboard focus on the element that had it.
        var focusTargetLayer = CanvasControl.FocusTargetLayer;
        var focused = SignalBoxCanvasControl.GetFocusedElementTarget(CanvasControl.XamlRoot, focusTargetLayer);
        foreach (var signal in _planViewModel.Elements.OfType<SbSignal>().ToList())
        {
            _planViewModel.RefreshElementVisual(signal);
        }

        if (focused is { } target)
        {
            SignalBoxCanvasControl.RestoreElementFocus(focusTargetLayer, target.Element, target.State);
        }
    }

    private void OnSolutionLoaded(object? sender, EventArgs e)
    {
        DetachPlanViewModel();
        _planViewModel = null;
        DispatcherQueue.TryEnqueue(() =>
        {
            LoadFromModel();
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SignalBoxPageViewModel.IsSignalBoxToolboxExpanded))
        {
            if (!ViewModel.IsSignalBoxToolboxExpanded)
            {
                if (ColToolbox.Width.IsAbsolute)
                {
                    _toolboxExpandedWidth = ColToolbox.Width.Value;
                }
                ColToolbox.Width = GridLength.Auto;
            }
            else
            {
                ColToolbox.Width = new GridLength(_toolboxExpandedWidth);
            }
        }
        else if (e.PropertyName == nameof(SignalBoxPageViewModel.IsSignalBoxPropertiesExpanded))
        {
            if (!ViewModel.IsSignalBoxPropertiesExpanded)
            {
                if (ColCanvas.Width.IsStar)
                {
                    _canvasExpandedStarValue = ColCanvas.Width.Value;
                }
                if (ColProperties.Width.IsStar)
                {
                    _propertiesExpandedStarValue = ColProperties.Width.Value;
                }
                ColProperties.Width = GridLength.Auto;
            }
            else
            {
                ColCanvas.Width = new GridLength(_canvasExpandedStarValue, GridUnitType.Star);
                ColProperties.Width = new GridLength(_propertiesExpandedStarValue, GridUnitType.Star);
            }
        }
        else if (e.PropertyName == nameof(SignalBoxPageViewModel.SelectedProject))
        {
            DetachPlanViewModel();
            _planViewModel = null;
            DispatcherQueue.TryEnqueue(() =>
            {
                LoadFromModel();
            });
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        InterlockingViewModel.StartObserving();
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.SolutionLoaded -= OnSolutionLoaded;
        ViewModel.SolutionLoaded += OnSolutionLoaded;
        ViewModel.SignalBoxRuntimeStateChanged -= OnSignalBoxRuntimeStateChanged;
        ViewModel.SignalBoxRuntimeStateChanged += OnSignalBoxRuntimeStateChanged;
        ViewModel.SignalBoxPlanHistoryApplied -= OnSignalBoxPlanHistoryApplied;
        ViewModel.SignalBoxPlanHistoryApplied += OnSignalBoxPlanHistoryApplied;
        _propertiesViewModel.ElementChanged -= OnPropertyEditorElementChanged;
        _propertiesViewModel.ElementChanged += OnPropertyEditorElementChanged;
        _propertiesViewModel.DeletionRequested -= OnPropertyEditorDeletionRequested;
        _propertiesViewModel.DeletionRequested += OnPropertyEditorDeletionRequested;
        RestoreLayout();
        LoadFromModel();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;

        HandlePageUnloadedAsync().Observe(ex => _logger.LogWarning(ex, "Persist layout on unload failed"));
        ViewModel.SolutionLoaded -= OnSolutionLoaded;
        ViewModel.SignalBoxRuntimeStateChanged -= OnSignalBoxRuntimeStateChanged;
        ViewModel.SignalBoxPlanHistoryApplied -= OnSignalBoxPlanHistoryApplied;
        _propertiesViewModel.ElementChanged -= OnPropertyEditorElementChanged;
        _propertiesViewModel.DeletionRequested -= OnPropertyEditorDeletionRequested;
        InterlockingViewModel.StopObserving();
        DetachPlanViewModel();
    }

    private async Task HandlePageUnloadedAsync()
    {
        try
        {
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            SaveLayout();
            await _layout.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Persist layout on unload failed");
        }
    }

    private void RestoreLayout()
    {
        var layout = _layout.Layout.SignalBoxPage;

        if (layout.ToolboxColumnWidth > 0)
        {
            _toolboxExpandedWidth = layout.ToolboxColumnWidth;
        }
        if (layout.PropertiesColumnStarValue > 0)
        {
            _propertiesExpandedStarValue = layout.PropertiesColumnStarValue;
        }
        if (layout.CanvasColumnStarValue > 0)
        {
            _canvasExpandedStarValue = layout.CanvasColumnStarValue;
        }

        ColCanvas.Width = new GridLength(_canvasExpandedStarValue, GridUnitType.Star);
        if (layout.IsToolboxExpanded)
        {
            ColToolbox.Width = new GridLength(_toolboxExpandedWidth);
        }
        else
        {
            ColToolbox.Width = GridLength.Auto;
        }

        if (layout.IsPropertiesExpanded)
        {
            ColProperties.Width = new GridLength(_propertiesExpandedStarValue, GridUnitType.Star);
        }
        else
        {
            ColProperties.Width = GridLength.Auto;
        }

        if (ViewModel.IsSignalBoxToolboxExpanded != layout.IsToolboxExpanded)
        {
            ViewModel.IsSignalBoxToolboxExpanded = layout.IsToolboxExpanded;
        }
        if (ViewModel.IsSignalBoxPropertiesExpanded != layout.IsPropertiesExpanded)
        {
            ViewModel.IsSignalBoxPropertiesExpanded = layout.IsPropertiesExpanded;
        }
    }

    private void SaveLayout()
    {
        var layout = _layout.Layout.SignalBoxPage;

        layout.IsToolboxExpanded = ViewModel.IsSignalBoxToolboxExpanded;
        layout.IsPropertiesExpanded = ViewModel.IsSignalBoxPropertiesExpanded;

        if (ColToolbox.Width.IsAbsolute)
        {
            layout.ToolboxColumnWidth = ColToolbox.Width.Value;
        }
        else if (!ViewModel.IsSignalBoxToolboxExpanded)
        {
            layout.ToolboxColumnWidth = _toolboxExpandedWidth;
        }

        if (ColProperties.Width.IsStar)
        {
            layout.PropertiesColumnStarValue = ColProperties.Width.Value;
        }
        else if (!ViewModel.IsSignalBoxPropertiesExpanded)
        {
            layout.PropertiesColumnStarValue = _propertiesExpandedStarValue;
        }

        if (ColCanvas.Width.IsStar)
        {
            layout.CanvasColumnStarValue = ColCanvas.Width.Value;
        }
        else
        {
            layout.CanvasColumnStarValue = _canvasExpandedStarValue;
        }
    }

    private void LoadFromModel()
    {
        var project = ViewModel.SelectedProject?.Model;
        if (project == null) return;

        project.SignalBoxPlan ??= new SignalBoxPlan
        {
            Name = "Signal box",
            Grid = new(32, 18, 60)
        };

        if (_planViewModel == null)
        {
            _planViewModel = new SignalBoxPlanViewModel(project.SignalBoxPlan, ViewModel.Session, project);
            _planViewModel.PlanRefreshing += OnPlanViewModelRefreshing;
            _planViewModel.CommitPendingEditsRequested += OnPlanViewModelCommitPendingEditsRequested;
            _planViewModel.PropertyChanging += OnPlanViewModelPropertyChanging;
            _planViewModel.PropertyChanged += OnPlanViewModelPropertyChanged;
            _planViewModel.Elements.CollectionChanged += OnElementsCollectionChanged;
        }
        else
        {
            _planViewModel.Refresh();
        }

        if (CanvasControl != null)
        {
            CanvasControl.PlanViewModel = _planViewModel;
        }

        if (PropertiesControl != null)
        {
            _propertiesViewModel.SelectedElement = _planViewModel.SelectedElement;
        }

        UpdateElementCount();
    }

    private void UpdateElementCount()
    {
        if (ElementCountText == null)
        {
            return;
        }

        var count = _planViewModel?.Elements.Count ?? 0;
        ElementCountText.Text = $"Elements: {count}";
    }

    private void OnElementsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        UpdateElementCount();
    }

    private void OnPlanViewModelPropertyChanging(object? sender, PropertyChangingEventArgs args)
    {
        _ = sender;
        if (args.PropertyName == nameof(SignalBoxPlanViewModel.SelectedElement)
            && !ViewModel.Session.History.IsApplyingHistory)
        {
            PropertiesControl?.CommitPendingEdits();
        }
    }

    private void OnPlanViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SignalBoxPlanViewModel.SelectedElement))
        {
            return;
        }

        if (_planViewModel != null)
        {
            _propertiesViewModel.SelectedElement = _planViewModel.SelectedElement;
            InterlockingViewModel.SelectSignalBoxRepresentation(_planViewModel.SelectedElement?.Id);
        }
    }

    private void DetachPlanViewModel()
    {
        if (_planViewModel == null)
        {
            return;
        }

        _planViewModel.PlanRefreshing -= OnPlanViewModelRefreshing;
        _planViewModel.CommitPendingEditsRequested -= OnPlanViewModelCommitPendingEditsRequested;
        _planViewModel.PropertyChanging -= OnPlanViewModelPropertyChanging;
        _planViewModel.PropertyChanged -= OnPlanViewModelPropertyChanged;
        _planViewModel.Elements.CollectionChanged -= OnElementsCollectionChanged;
        _planViewModel.Dispose();
        _planViewModel = null;
        _pendingRestoreFocus = null;
        _propertiesViewModel.SelectedElement = null;
    }

    public void Dispose()
    {
        DetachPlanViewModel();
    }

    private void OnPlanViewModelCommitPendingEditsRequested(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (!ViewModel.Session.History.IsApplyingHistory)
        {
            PropertiesControl?.CommitPendingEdits();
        }
    }

    private void OnPlanViewModelRefreshing(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (_pendingRestoreFocus is null
            && ViewModel.Session.History.IsApplyingHistory
            && DispatcherQueue.HasThreadAccess
            && CanvasControl != null)
        {
            _pendingRestoreFocus = SignalBoxCanvasControl.GetFocusedElementTarget(
                CanvasControl.XamlRoot,
                CanvasControl.FocusTargetLayer);
        }
    }

    private void OnSignalBoxPlanHistoryApplied(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_planViewModel is null)
            {
                _pendingRestoreFocus = null;
                return;
            }

            var focusTargetLayer = CanvasControl.FocusTargetLayer;
            var focused = _pendingRestoreFocus
                ?? SignalBoxCanvasControl.GetFocusedElementTarget(CanvasControl.XamlRoot, focusTargetLayer);
            _pendingRestoreFocus = null;

            _planViewModel.Refresh();
            foreach (var element in _planViewModel.Elements.ToList())
            {
                _planViewModel.RefreshElementVisual(element);
            }

            _propertiesViewModel.SelectedElement = _planViewModel.SelectedElement;
            _propertiesViewModel.RefreshSelectedElement();
            UpdateElementCount();
            _pendingRestoreFocus = null;

            if (focused is { } target)
            {
                SignalBoxCanvasControl.RestoreElementFocus(focusTargetLayer, target.Element, target.State);
            }
        });
    }

    private void OnDeleteButtonClick(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        DeleteSelectedElement();
    }

    private void OnDeleteAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _ = sender;
        args.Handled = DeleteSelectedElement();
    }

    private bool DeleteSelectedElement()
    {
        var selected = _planViewModel?.SelectedElement;
        if (selected == null || _planViewModel == null)
        {
            return false;
        }

        PropertiesControl?.CommitPendingEdits();
        _planViewModel.RemoveElement(selected);
        if (StatusText != null)
        {
            StatusText.Text = "Element deleted.";
        }
        return true;
    }

    private void OnPropertyEditorElementChanged(
        object? sender,
        SignalBoxPropertyChangeEventArgs args)
    {
        _ = sender;

        if (args.RequiresVisualRefresh)
        {
            _planViewModel?.RefreshElementVisual(args.Element);
        }

        if (args.RequiresPersistence || args.RequiresSignalCommand)
        {
            ViewModel
                .ApplySignalBoxElementChangeAsync(args.Element, args.RequiresPersistence, args.RequiresSignalCommand)
                .Observe(LogSignalBoxChangeException);
        }
    }

    private void LogSignalBoxChangeException(Exception exception)
    {
        LogSignalBoxChangeFailure(_logger, exception);
    }

    private void OnPropertyEditorDeletionRequested(
        object? sender,
        SignalBoxElementEventArgs args)
    {
        _ = sender;
        PropertiesControl?.CommitPendingEdits();
        _planViewModel?.RemoveElement(args.Element);
    }
}
