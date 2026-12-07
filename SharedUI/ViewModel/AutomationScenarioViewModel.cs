// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;

using Domain;

using Interface;

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;

/// <summary>
/// Editable wrapper for a single <see cref="AutomationCounterSeed"/> entry.
/// </summary>
public sealed class AutomationCounterSeedViewModel : ObservableObject, IViewModelWrapper<AutomationCounterSeed>
{
    /// <summary>Initializes a new wrapper around <paramref name="model"/>.</summary>
    public AutomationCounterSeedViewModel(AutomationCounterSeed model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public AutomationCounterSeed Model { get; }

    /// <summary>Gets or sets the one-based feedback input port.</summary>
    public uint InPort
    {
        get => Model.InPort;
        set => SetProperty(Model.InPort, value, Model, static (m, v) => m.InPort = v);
    }

    /// <summary>Gets or sets the isolated initial counter value.</summary>
    public ulong Count
    {
        get => Model.Count;
        set => SetProperty(Model.Count, value, Model, static (m, v) => m.Count = v);
    }
}

/// <summary>
/// Editable wrapper for a single <see cref="JourneyInitialState"/> entry.
/// </summary>
public sealed class JourneyInitialStateViewModel : ObservableObject, IViewModelWrapper<JourneyInitialState>
{
    /// <summary>Initializes a new wrapper around <paramref name="model"/>.</summary>
    public JourneyInitialStateViewModel(JourneyInitialState model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public JourneyInitialState Model { get; }

    /// <summary>Gets or sets the referenced journey identifier.</summary>
    public Guid JourneyId
    {
        get => Model.JourneyId;
        set => SetProperty(Model.JourneyId, value, Model, static (m, v) => m.JourneyId = v);
    }

    /// <summary>Gets or sets whether the journey starts active.</summary>
    public bool IsActive
    {
        get => Model.IsActive;
        set => SetProperty(Model.IsActive, value, Model, static (m, v) => m.IsActive = v);
    }

    /// <summary>Gets or sets the initial current stop identifier, or <c>null</c> for an empty journey.</summary>
    public Guid? CurrentStopId
    {
        get => Model.CurrentStopId;
        set => SetProperty(Model.CurrentStopId, value, Model, static (m, v) => m.CurrentStopId = v);
    }

    /// <summary>Gets or sets the initial zero-based stop index, or <c>null</c> for an empty journey.</summary>
    public int? CurrentStopIndex
    {
        get => Model.CurrentStopIndex;
        set => SetProperty(Model.CurrentStopIndex, value, Model, static (m, v) => m.CurrentStopIndex = v);
    }
}

/// <summary>
/// Editable wrapper for a scheduled <see cref="FeedbackSyntheticInput"/> entry.
/// </summary>
public sealed class SyntheticInputViewModel : ObservableObject, IViewModelWrapper<FeedbackSyntheticInput>
{
    /// <summary>Initializes a new wrapper around <paramref name="model"/>.</summary>
    public SyntheticInputViewModel(FeedbackSyntheticInput model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public FeedbackSyntheticInput Model { get; }

    /// <summary>Gets the scenario-owned input identifier.</summary>
    public Guid Id => Model.Id;

    /// <summary>Gets or sets the scheduled virtual time offset in 100-nanosecond ticks.</summary>
    public long AtTicks
    {
        get => Model.AtTicks;
        set
        {
            if (SetProperty(Model.AtTicks, value, Model, static (m, v) => m.AtTicks = v))
            {
                OnPropertyChanged(nameof(AtMilliseconds));
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Gets or sets the readable millisecond presentation backed by integer <see cref="AtTicks"/>.</summary>
    public double AtMilliseconds
    {
        get => (double)Model.AtTicks / TimeSpan.TicksPerMillisecond;
        set
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            var scaled = value * TimeSpan.TicksPerMillisecond;
            if (scaled < long.MinValue || scaled > long.MaxValue)
            {
                return;
            }

            AtTicks = (long)Math.Round(scaled, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Gets or sets the deterministic tie-breaker order for inputs at the same virtual tick.</summary>
    public int Order
    {
        get => Model.Order;
        set
        {
            if (SetProperty(Model.Order, value, Model, static (m, v) => m.Order = v))
            {
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Gets or sets the one-based feedback input port.</summary>
    public uint InPort
    {
        get => Model.InPort;
        set
        {
            if (SetProperty(Model.InPort, value, Model, static (m, v) => m.InPort = v))
            {
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Gets or sets whether the synthetic feedback transitions to active (<c>true</c>) or inactive (<c>false</c>).</summary>
    public bool IsActive
    {
        get => Model.IsActive;
        set
        {
            if (SetProperty(Model.IsActive, value, Model, static (m, v) => m.IsActive = v))
            {
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Gets a concise readable summary for operator lists.</summary>
    public string SummaryText => string.Format(
        CultureInfo.InvariantCulture,
        "@{0:0.###} ms (#{1}) InPort {2} -> {3}",
        AtMilliseconds,
        Order,
        InPort,
        IsActive ? "Active" : "Inactive");
}

/// <summary>
/// Presentation and label wrapper for a typed <see cref="AutomationExpectation"/> definition.
/// </summary>
public sealed class AutomationExpectationViewModel : ObservableObject, IViewModelWrapper<AutomationExpectation>
{
    /// <summary>Initializes a new wrapper around <paramref name="model"/>.</summary>
    public AutomationExpectationViewModel(AutomationExpectation model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public AutomationExpectation Model { get; }

    /// <summary>Gets the scenario-owned expectation identifier.</summary>
    public Guid Id => Model.Id;

    /// <summary>Gets or sets the optional operator label.</summary>
    public string? Label
    {
        get => Model.Label;
        set
        {
            if (SetProperty(Model.Label, value, Model, static (m, v) => m.Label = v))
            {
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Gets the typed expectation category name.</summary>
    public string KindName => Model switch
    {
        EffectExpectation => "Effect",
        InvocationExpectation => "Invocation",
        StateExpectation => "State",
        AbsenceExpectation => "Absence",
        OrderedGroupExpectation => "OrderedGroup",
        _ => "Expectation"
    };

    /// <summary>Gets a concise operator summary of this expectation.</summary>
    public string SummaryText => Model switch
    {
        EffectExpectation effect => $"{LabelPrefix}Effect ({effect.Kind}, count {FormatCount(effect.Count)})",
        InvocationExpectation inv => $"{LabelPrefix}Invocation (count {FormatCount(inv.Count)})",
        StateExpectation state => $"{LabelPrefix}State ({state.Scope} {state.TargetKind})",
        AbsenceExpectation => $"{LabelPrefix}Absence (zero matches)",
        OrderedGroupExpectation group => $"{LabelPrefix}OrderedGroup ({group.SlotExpectationIds.Count} slots)",
        _ => $"{LabelPrefix}{KindName}"
    };

    private string LabelPrefix => string.IsNullOrWhiteSpace(Model.Label) ? string.Empty : $"{Model.Label}: ";

    private static string FormatCount(OccurrenceConstraint count) =>
        count.MinCount == count.MaxCount
            ? count.MinCount.ToString(CultureInfo.InvariantCulture)
            : $"{count.MinCount}..{count.MaxCount}";
}

/// <summary>
/// ViewModel wrapper for an <see cref="AutomationScenario"/> definition.
/// Contains only persisted scenario definition state — never isolated execution state or trace data.
/// </summary>
public sealed class AutomationScenarioViewModel : ObservableObject, IViewModelWrapper<AutomationScenario>
{
    private bool _isSyncing;
    private string _lastName;
    private double _lastPlaybackSpeed;
    private AutomationInitialState _lastInitialState;

    /// <summary>Initializes a new <see cref="AutomationScenarioViewModel"/> wrapping <paramref name="model"/>.</summary>
    public AutomationScenarioViewModel(AutomationScenario model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
        _lastName = model.Name;
        _lastPlaybackSpeed = model.PlaybackSpeed;
        _lastInitialState = model.InitialState;

        SelectedJourneyIds.CollectionChanged += OnSelectedJourneysChanged;
        SelectedWorkflowIds.CollectionChanged += OnSelectedWorkflowsChanged;
        CounterSeeds.CollectionChanged += OnCounterSeedsChanged;
        JourneyStates.CollectionChanged += OnJourneyStatesChanged;
        Inputs.CollectionChanged += OnInputsChanged;
        Expectations.CollectionChanged += OnExpectationsChanged;

        Refresh();
    }

    /// <inheritdoc />
    public AutomationScenario Model { get; }

    /// <summary>Gets the stable scenario identifier.</summary>
    public Guid Id => Model.Id;

    /// <summary>Gets or sets the scenario name (unique within its containing project).</summary>
    public string Name
    {
        get => Model.Name;
        set
        {
            if (SetProperty(Model.Name, value, Model, static (m, v) => m.Name = v))
            {
                _lastName = value;
            }
        }
    }

    /// <summary>Gets or sets the finite positive playback speed multiplier (default 1.0).</summary>
    public double PlaybackSpeed
    {
        get => Model.PlaybackSpeed;
        set
        {
            if (SetProperty(Model.PlaybackSpeed, value, Model, static (m, v) => m.PlaybackSpeed = v))
            {
                _lastPlaybackSpeed = value;
            }
        }
    }

    /// <summary>Gets or sets the explicit isolated initial state definition.</summary>
    public AutomationInitialState InitialState
    {
        get => Model.InitialState;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (SetProperty(Model.InitialState, value, Model, static (m, v) => m.InitialState = v))
            {
                _lastInitialState = value;
                SyncInitialStateCollections();
            }
        }
    }

    /// <summary>Gets the selected target journey identifiers.</summary>
    public ObservableCollection<Guid> SelectedJourneyIds { get; } = [];

    /// <summary>Gets the selected target workflow identifiers.</summary>
    public ObservableCollection<Guid> SelectedWorkflowIds { get; } = [];

    /// <summary>Gets the explicit counter seed wrappers.</summary>
    public ObservableCollection<AutomationCounterSeedViewModel> CounterSeeds { get; } = [];

    /// <summary>Gets the explicit journey initial-state wrappers.</summary>
    public ObservableCollection<JourneyInitialStateViewModel> JourneyStates { get; } = [];

    /// <summary>Gets the synthetic input wrappers.</summary>
    public ObservableCollection<SyntheticInputViewModel> Inputs { get; } = [];

    /// <summary>Gets the typed expectation wrappers.</summary>
    public ObservableCollection<AutomationExpectationViewModel> Expectations { get; } = [];

    /// <summary>
    /// Refreshes all scalar properties and child collections from <see cref="Model"/>.
    /// </summary>
    public void Refresh()
    {
        _isSyncing = true;
        try
        {
            if (!string.Equals(_lastName, Model.Name, StringComparison.Ordinal))
            {
                _lastName = Model.Name;
                OnPropertyChanged(nameof(Name));
            }

            if (!_lastPlaybackSpeed.Equals(Model.PlaybackSpeed))
            {
                _lastPlaybackSpeed = Model.PlaybackSpeed;
                OnPropertyChanged(nameof(PlaybackSpeed));
            }

            if (!ReferenceEquals(_lastInitialState, Model.InitialState))
            {
                _lastInitialState = Model.InitialState;
                OnPropertyChanged(nameof(InitialState));
            }

            SyncScalarCollection(SelectedJourneyIds, Model.SelectedJourneyIds);
            SyncScalarCollection(SelectedWorkflowIds, Model.SelectedWorkflowIds);
            SyncInitialStateCollectionsCore();
            SyncWrapperCollection(
                Inputs,
                Model.Inputs.OfType<FeedbackSyntheticInput>(),
                static vm => vm.Model,
                static m => new SyntheticInputViewModel(m));
            SyncWrapperCollection(
                Expectations,
                Model.Expectations,
                static vm => vm.Model,
                static m => new AutomationExpectationViewModel(m));
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void SyncInitialStateCollections()
    {
        _isSyncing = true;
        try
        {
            SyncInitialStateCollectionsCore();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void SyncInitialStateCollectionsCore()
    {
        var state = Model.InitialState ?? new AutomationInitialState();
        SyncWrapperCollection(
            CounterSeeds,
            state.CounterSeeds,
            static vm => vm.Model,
            static m => new AutomationCounterSeedViewModel(m));
        SyncWrapperCollection(
            JourneyStates,
            state.JourneyStates,
            static vm => vm.Model,
            static m => new JourneyInitialStateViewModel(m));
    }

    private void OnSelectedJourneysChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.SelectedJourneyIds.Clear();
        foreach (var id in SelectedJourneyIds)
        {
            Model.SelectedJourneyIds.Add(id);
        }
    }

    private void OnSelectedWorkflowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.SelectedWorkflowIds.Clear();
        foreach (var id in SelectedWorkflowIds)
        {
            Model.SelectedWorkflowIds.Add(id);
        }
    }

    private void OnCounterSeedsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.InitialState.CounterSeeds.Clear();
        foreach (var seed in CounterSeeds)
        {
            Model.InitialState.CounterSeeds.Add(seed.Model);
        }
    }

    private void OnJourneyStatesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.InitialState.JourneyStates.Clear();
        foreach (var state in JourneyStates)
        {
            Model.InitialState.JourneyStates.Add(state.Model);
        }
    }

    private void OnInputsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.Inputs.Clear();
        foreach (var input in Inputs)
        {
            Model.Inputs.Add(input.Model);
        }
    }

    private void OnExpectationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_isSyncing)
        {
            return;
        }

        Model.Expectations.Clear();
        foreach (var expectation in Expectations)
        {
            Model.Expectations.Add(expectation.Model);
        }
    }

    private static void SyncScalarCollection<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source)
        {
            target.Add(item);
        }
    }

    private static void SyncWrapperCollection<TViewModel, TModel>(
        ObservableCollection<TViewModel> target,
        IEnumerable<TModel> source,
        Func<TViewModel, TModel> modelSelector,
        Func<TModel, TViewModel> factory)
        where TViewModel : class
        where TModel : class
    {
        var existing = target.ToList();
        target.Clear();
        foreach (var model in source)
        {
            var reused = existing.FirstOrDefault(vm => ReferenceEquals(modelSelector(vm), model));
            target.Add(reused ?? factory(model));
        }
    }
}
