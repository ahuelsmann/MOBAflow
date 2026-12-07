// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;

using Domain;

using Interface;

using System.Collections.ObjectModel;
using System.Globalization;

/// <summary>
/// Read-only wrapper for a single <see cref="AutomationCounterSeed"/> entry.
/// Mutations must go through <see cref="Service.AutomationScenarioEditingService"/> so edits are undoable,
/// lock-guarded, and persisted cleanly.
/// </summary>
public sealed class AutomationCounterSeedViewModel : ObservableObject, IViewModelWrapper<AutomationCounterSeed>
{
    /// <summary>Initializes a new read-only wrapper around <paramref name="model"/>.</summary>
    public AutomationCounterSeedViewModel(AutomationCounterSeed model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public AutomationCounterSeed Model { get; }

    /// <summary>Gets the one-based feedback input port.</summary>
    public uint InPort => Model.InPort;

    /// <summary>Gets the isolated initial counter value.</summary>
    public ulong Count => Model.Count;

    /// <summary>Notifies bindings after the underlying model snapshot changes.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(InPort));
        OnPropertyChanged(nameof(Count));
    }
}

/// <summary>
/// Read-only wrapper for a single <see cref="JourneyInitialState"/> entry.
/// Mutations must go through <see cref="Service.AutomationScenarioEditingService"/>.
/// </summary>
public sealed class JourneyInitialStateViewModel : ObservableObject, IViewModelWrapper<JourneyInitialState>
{
    /// <summary>Initializes a new read-only wrapper around <paramref name="model"/>.</summary>
    public JourneyInitialStateViewModel(JourneyInitialState model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public JourneyInitialState Model { get; }

    /// <summary>Gets the referenced journey identifier.</summary>
    public Guid JourneyId => Model.JourneyId;

    /// <summary>Gets whether the journey starts active.</summary>
    public bool IsActive => Model.IsActive;

    /// <summary>Gets the initial current stop identifier, or <c>null</c> for an empty journey.</summary>
    public Guid? CurrentStopId => Model.CurrentStopId;

    /// <summary>Gets the initial zero-based stop index, or <c>null</c> for an empty journey.</summary>
    public int? CurrentStopIndex => Model.CurrentStopIndex;

    /// <summary>Notifies bindings after the underlying model snapshot changes.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(JourneyId));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CurrentStopId));
        OnPropertyChanged(nameof(CurrentStopIndex));
    }
}

/// <summary>
/// Read-only wrapper for a scheduled <see cref="FeedbackSyntheticInput"/> entry.
/// Mutations must go through <see cref="Service.AutomationScenarioEditingService"/>.
/// </summary>
public sealed class SyntheticInputViewModel : ObservableObject, IViewModelWrapper<FeedbackSyntheticInput>
{
    /// <summary>Initializes a new read-only wrapper around <paramref name="model"/>.</summary>
    public SyntheticInputViewModel(FeedbackSyntheticInput model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public FeedbackSyntheticInput Model { get; }

    /// <summary>Gets the scenario-owned input identifier.</summary>
    public Guid Id => Model.Id;

    /// <summary>Gets the scheduled virtual time offset in 100-nanosecond ticks.</summary>
    public long AtTicks => Model.AtTicks;

    /// <summary>Gets the readable millisecond presentation backed by integer <see cref="AtTicks"/>.</summary>
    public double AtMilliseconds => (double)Model.AtTicks / TimeSpan.TicksPerMillisecond;

    /// <summary>Gets the deterministic tie-breaker order for inputs at the same virtual tick.</summary>
    public int Order => Model.Order;

    /// <summary>Gets the one-based feedback input port.</summary>
    public uint InPort => Model.InPort;

    /// <summary>Gets whether the synthetic feedback transitions to active (<c>true</c>) or inactive (<c>false</c>).</summary>
    public bool IsActive => Model.IsActive;

    /// <summary>Gets a concise readable summary for operator lists.</summary>
    public string SummaryText => string.Format(
        CultureInfo.InvariantCulture,
        "@{0:0.###} ms (#{1}) InPort {2} -> {3}",
        AtMilliseconds,
        Order,
        InPort,
        IsActive ? "Active" : "Inactive");

    /// <summary>Notifies bindings after the underlying model snapshot changes.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(AtTicks));
        OnPropertyChanged(nameof(AtMilliseconds));
        OnPropertyChanged(nameof(Order));
        OnPropertyChanged(nameof(InPort));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(SummaryText));
    }
}

/// <summary>
/// Read-only presentation wrapper for a typed <see cref="AutomationExpectation"/> definition.
/// Mutations must go through <see cref="Service.AutomationScenarioEditingService"/>.
/// </summary>
public sealed class AutomationExpectationViewModel : ObservableObject, IViewModelWrapper<AutomationExpectation>
{
    /// <summary>Initializes a new read-only wrapper around <paramref name="model"/>.</summary>
    public AutomationExpectationViewModel(AutomationExpectation model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
    }

    /// <inheritdoc />
    public AutomationExpectation Model { get; }

    /// <summary>Gets the scenario-owned expectation identifier.</summary>
    public Guid Id => Model.Id;

    /// <summary>Gets the optional operator label.</summary>
    public string? Label => Model.Label;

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

    /// <summary>Notifies bindings after the underlying model snapshot changes.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(KindName));
        OnPropertyChanged(nameof(SummaryText));
    }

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
    private readonly ObservableCollection<Guid> _selectedJourneyIds = [];
    private readonly ObservableCollection<Guid> _selectedWorkflowIds = [];
    private readonly ObservableCollection<AutomationCounterSeedViewModel> _counterSeeds = [];
    private readonly ObservableCollection<JourneyInitialStateViewModel> _journeyStates = [];
    private readonly ObservableCollection<SyntheticInputViewModel> _inputs = [];
    private readonly ObservableCollection<AutomationExpectationViewModel> _expectations = [];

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

        SelectedJourneyIds = new ReadOnlyObservableCollection<Guid>(_selectedJourneyIds);
        SelectedWorkflowIds = new ReadOnlyObservableCollection<Guid>(_selectedWorkflowIds);
        CounterSeeds = new ReadOnlyObservableCollection<AutomationCounterSeedViewModel>(_counterSeeds);
        JourneyStates = new ReadOnlyObservableCollection<JourneyInitialStateViewModel>(_journeyStates);
        Inputs = new ReadOnlyObservableCollection<SyntheticInputViewModel>(_inputs);
        Expectations = new ReadOnlyObservableCollection<AutomationExpectationViewModel>(_expectations);

        Refresh();
    }

    /// <inheritdoc />
    public AutomationScenario Model { get; }

    /// <summary>Gets the stable scenario identifier.</summary>
    public Guid Id => Model.Id;

    internal Func<bool>? EditLockPredicate { get; set; }

    internal Func<string, bool>? NameRejectionPredicate { get; set; }

    internal Action<string, string>? EditBlockedCallback { get; set; }

    internal Func<IDisposable>? SuppressTrackingScopeFactory { get; set; }

    /// <summary>Gets or sets the scenario name (trimmed, non-empty, unique within its containing project).</summary>
    public string Name
    {
        get => Model.Name;
        set
        {
            if (EditLockPredicate?.Invoke() == true)
            {
                EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
                SnapBackBinding(nameof(Name));
                return;
            }

            var trimmed = value?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                EditBlockedCallback?.Invoke("scenario.invalid_name", "Scenario name must not be empty.");
                SnapBackBinding(nameof(Name));
                return;
            }

            if (NameRejectionPredicate?.Invoke(trimmed) == true)
            {
                EditBlockedCallback?.Invoke("scenario.duplicate_name", $"Scenario name '{trimmed}' already exists in this project.");
                SnapBackBinding(nameof(Name));
                return;
            }

            if (SetProperty(Model.Name, trimmed, Model, static (m, v) => m.Name = v))
            {
                _lastName = trimmed;
            }
        }
    }

    /// <summary>Gets or sets the finite positive playback speed multiplier (default 1.0).</summary>
    public double PlaybackSpeed
    {
        get => Model.PlaybackSpeed;
        set
        {
            if (EditLockPredicate?.Invoke() == true)
            {
                EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
                SnapBackBinding(nameof(PlaybackSpeed));
                return;
            }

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
            if (EditLockPredicate?.Invoke() == true)
            {
                EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
                SnapBackBinding(nameof(InitialState));
                return;
            }

            if (SetProperty(Model.InitialState, value, Model, static (m, v) => m.InitialState = v))
            {
                _lastInitialState = value;
                SyncInitialStateCollections();
            }
        }
    }

    /// <summary>Gets the read-only projection of selected target journey identifiers.</summary>
    public ReadOnlyObservableCollection<Guid> SelectedJourneyIds { get; }

    /// <summary>Gets the read-only projection of selected target workflow identifiers.</summary>
    public ReadOnlyObservableCollection<Guid> SelectedWorkflowIds { get; }

    /// <summary>Gets the read-only projection of explicit counter seed wrappers.</summary>
    public ReadOnlyObservableCollection<AutomationCounterSeedViewModel> CounterSeeds { get; }

    /// <summary>Gets the read-only projection of explicit journey initial-state wrappers.</summary>
    public ReadOnlyObservableCollection<JourneyInitialStateViewModel> JourneyStates { get; }

    /// <summary>Gets the read-only projection of synthetic input wrappers.</summary>
    public ReadOnlyObservableCollection<SyntheticInputViewModel> Inputs { get; }

    /// <summary>Gets the read-only projection of typed expectation wrappers.</summary>
    public ReadOnlyObservableCollection<AutomationExpectationViewModel> Expectations { get; }

    /// <summary>
    /// Refreshes all scalar properties and read-only child projections from <see cref="Model"/>.
    /// </summary>
    public void Refresh()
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

        SyncScalarCollection(_selectedJourneyIds, Model.SelectedJourneyIds);
        SyncScalarCollection(_selectedWorkflowIds, Model.SelectedWorkflowIds);
        SyncInitialStateCollections();
        SyncWrapperCollection(
            _inputs,
            Model.Inputs.OfType<FeedbackSyntheticInput>(),
            static vm => vm.Model,
            static m => new SyntheticInputViewModel(m),
            static vm => vm.Refresh());
        SyncWrapperCollection(
            _expectations,
            Model.Expectations,
            static vm => vm.Model,
            static m => new AutomationExpectationViewModel(m),
            static vm => vm.Refresh());
    }

    private void SnapBackBinding(string propertyName)
    {
        using (SuppressTrackingScopeFactory?.Invoke())
        {
            OnPropertyChanged(propertyName);
        }
    }

    private void SyncInitialStateCollections()
    {
        var state = Model.InitialState ?? new AutomationInitialState();
        SyncWrapperCollection(
            _counterSeeds,
            state.CounterSeeds,
            static vm => vm.Model,
            static m => new AutomationCounterSeedViewModel(m),
            static vm => vm.Refresh());
        SyncWrapperCollection(
            _journeyStates,
            state.JourneyStates,
            static vm => vm.Model,
            static m => new JourneyInitialStateViewModel(m),
            static vm => vm.Refresh());
    }

    private static void SyncScalarCollection(ObservableCollection<Guid> target, Collection<Guid> source)
    {
        if (target.Count == source.Count && target.SequenceEqual(source))
        {
            return;
        }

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
        Func<TModel, TViewModel> factory,
        Action<TViewModel> refreshItem)
        where TViewModel : class
        where TModel : class
    {
        var sourceList = source.ToList();
        var existing = target.ToList();
        target.Clear();
        foreach (var model in sourceList)
        {
            var reused = existing.FirstOrDefault(vm => ReferenceEquals(modelSelector(vm), model));
            if (reused is not null)
            {
                refreshItem(reused);
                target.Add(reused);
            }
            else
            {
                target.Add(factory(model));
            }
        }
    }
}
