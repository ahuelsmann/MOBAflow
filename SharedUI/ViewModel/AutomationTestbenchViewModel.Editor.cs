// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;

using System.Collections.ObjectModel;
using System.Globalization;

/// <summary>Selectable journey or workflow target option for an automation testbench scenario.</summary>
public sealed partial class AutomationTargetSelectionItem(
    Guid id,
    string name,
    bool isSelected,
    Func<bool> isLocked,
    Action<Guid, bool> onChanged) : ObservableObject
{
    private readonly Func<bool> _isLocked = isLocked ?? throw new ArgumentNullException(nameof(isLocked));
    private readonly Action<Guid, bool> _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
    private bool _isSelected = isSelected;
    private bool _suppressCallbacks;

    /// <summary>Gets the target entity identifier.</summary>
    public Guid Id { get; } = id;

    /// <summary>Gets the operator-visible entity name.</summary>
    public string Name { get; } = name;

    /// <summary>Gets or sets whether this target is selected in the active scenario.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_suppressCallbacks)
            {
                SetProperty(ref _isSelected, value);
                return;
            }

            if (_isLocked())
            {
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _isSelected, value))
            {
                _onChanged(Id, value);
            }
        }
    }

    internal void SyncSelected(bool selected)
    {
        _suppressCallbacks = true;
        try
        {
            SetProperty(ref _isSelected, selected, nameof(IsSelected));
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }
}

/// <summary>Selectable stop option for a journey's initial stop configuration.</summary>
public sealed record AutomationStopOption(Guid? StopId, int? Index, string DisplayText);

/// <summary>Editable initial activation and stop state row for one project journey.</summary>
public sealed partial class AutomationJourneyInitialStateEditorItem(
    Guid journeyId,
    string journeyName,
    bool isActive,
    IReadOnlyList<AutomationStopOption> stopOptions,
    AutomationStopOption? selectedStop,
    Func<bool> isLocked,
    Action<Guid, bool, Guid?, int?> onChanged) : ObservableObject
{
    private readonly Func<bool> _isLocked = isLocked ?? throw new ArgumentNullException(nameof(isLocked));
    private readonly Action<Guid, bool, Guid?, int?> _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
    private bool _isActive = isActive;
    private AutomationStopOption? _selectedStop = selectedStop;
    private bool _suppressCallbacks;

    /// <summary>Gets the referenced journey identifier.</summary>
    public Guid JourneyId { get; } = journeyId;

    /// <summary>Gets the journey display name.</summary>
    public string JourneyName { get; } = journeyName;

    /// <summary>Gets the ordered stop options for this journey.</summary>
    public IReadOnlyList<AutomationStopOption> StopOptions { get; } = stopOptions ?? throw new ArgumentNullException(nameof(stopOptions));

    /// <summary>Gets whether the journey contains at least one stop.</summary>
    public bool HasStops => StopOptions.Count > 0;

    /// <summary>Gets whether the journey contains zero stops.</summary>
    public bool IsEmptyJourney => !HasStops;

    /// <summary>Gets an explicit description when the journey has no stops.</summary>
    public string StopStatusHint => HasStops ? string.Empty : "Empty journey (no stops; fallback station index 1)";

    /// <summary>Gets or sets whether the journey starts active.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_suppressCallbacks)
            {
                SetProperty(ref _isActive, value);
                return;
            }

            if (_isLocked())
            {
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _isActive, value))
            {
                _onChanged(JourneyId, value, _selectedStop?.StopId, _selectedStop?.Index);
            }
        }
    }

    /// <summary>Gets or sets the selected initial stop option.</summary>
    public AutomationStopOption? SelectedStop
    {
        get => _selectedStop;
        set
        {
            if (_suppressCallbacks)
            {
                SetProperty(ref _selectedStop, value);
                return;
            }

            if (_isLocked())
            {
                OnPropertyChanged();
                return;
            }

            if (SetProperty(ref _selectedStop, value))
            {
                _onChanged(JourneyId, _isActive, value?.StopId, value?.Index);
            }
        }
    }

    internal void Sync(bool isActive, AutomationStopOption? selectedStop)
    {
        _suppressCallbacks = true;
        try
        {
            SetProperty(ref _isActive, isActive, nameof(IsActive));
            SetProperty(ref _selectedStop, selectedStop, nameof(SelectedStop));
        }
        finally
        {
            _suppressCallbacks = false;
        }
    }
}

/// <summary>Lookup item for selecting an optional project reference in expectation forms.</summary>
public sealed record AutomationLookupOption(Guid? Id, string DisplayText);

/// <summary>Selectable slot expectation item for building an <see cref="OrderedGroupExpectation"/>.</summary>
public sealed partial class AutomationOrderedSlotOption(Guid expectationId, string summaryText, bool isIncluded) : ObservableObject
{
    /// <summary>Gets the candidate expectation identifier.</summary>
    public Guid ExpectationId { get; } = expectationId;

    /// <summary>Gets the readable candidate expectation summary.</summary>
    public string SummaryText { get; } = summaryText;

    /// <summary>Gets or sets whether this slot is included in the ordered group draft.</summary>
    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = isIncluded;
}

public sealed partial class AutomationTestbenchViewModel
{
    private bool _isSyncingEditorDrafts;

    /// <summary>Gets the available typed expectation categories.</summary>
    public IReadOnlyList<string> ExpectationKindNames { get; } =
        ["Effect", "Invocation", "State", "Absence", "OrderedGroup"];

    /// <summary>Gets the available intended effect families.</summary>
    public IReadOnlyList<string> EffectKindNames { get; } = Enum.GetNames<AutomationEffectKind>();

    /// <summary>Gets the available state expectation scopes.</summary>
    public IReadOnlyList<string> StateScopeNames { get; } = Enum.GetNames<AutomationStateScope>();

    /// <summary>Gets the available state expectation target kinds.</summary>
    public IReadOnlyList<string> StateTargetKindNames { get; } = Enum.GetNames<AutomationStateTargetKind>();

    /// <summary>Gets the available signal aspect filter options.</summary>
    public IReadOnlyList<string> SignalAspectNames { get; } = ["(Any)", .. Enum.GetNames<SignalAspect>()];

    /// <summary>Gets the available absence target predicate categories.</summary>
    public IReadOnlyList<string> AbsenceTargetKindNames { get; } =
        ["Effect", "Invocation", "Transition state"];

    /// <summary>Gets the available boolean activation filter options for journey state expectations.</summary>
    public IReadOnlyList<string> ExpectedActiveFilterOptions { get; } = ["(Any)", "Active", "Inactive"];

    /// <summary>Gets the selectable journeys under test for the selected project.</summary>
    public ObservableCollection<AutomationTargetSelectionItem> TargetJourneyOptions { get; } = [];

    /// <summary>Gets the selectable workflows under test for the selected project.</summary>
    public ObservableCollection<AutomationTargetSelectionItem> TargetWorkflowOptions { get; } = [];

    /// <summary>Gets the explicit initial-state editors for every journey in the selected project.</summary>
    public ObservableCollection<AutomationJourneyInitialStateEditorItem> JourneyInitialStateEditors { get; } = [];

    /// <summary>Gets optional journey picker entries for expectation forms.</summary>
    public ObservableCollection<AutomationLookupOption> ProjectJourneyOptions { get; } = [];

    /// <summary>Gets optional workflow picker entries for expectation forms.</summary>
    public ObservableCollection<AutomationLookupOption> ProjectWorkflowOptions { get; } = [];

    /// <summary>Gets optional locomotive picker entries for expectation forms.</summary>
    public ObservableCollection<AutomationLookupOption> ProjectLocomotiveOptions { get; } = [];

    /// <summary>Gets optional station picker entries for expectation forms.</summary>
    public ObservableCollection<AutomationLookupOption> ProjectStationOptions { get; } = [];

    /// <summary>Gets existing effect/invocation/transition expectations eligible as ordered-group slots.</summary>
    public ObservableCollection<AutomationOrderedSlotOption> OrderedGroupSlotOptions { get; } = [];

    /// <summary>Gets whether there are any pre-run or latest-run validation issues to display.</summary>
    public bool HasRunValidationIssues => RunValidationIssues.Count > 0;

    /// <summary>Gets whether there are any comparison outcomes to display.</summary>
    public bool HasComparisonOutcomes => ComparisonOutcomes.Count > 0;

    /// <summary>Gets whether there are any recorded trace entries to display.</summary>
    public bool HasTraceEntries => TraceEntries.Count > 0;

    /// <summary>Gets whether no trace entries have been recorded yet.</summary>
    public bool HasNoTraceEntries => !HasTraceEntries;

    /// <summary>Gets whether there are any live/final counter snapshots to display.</summary>
    public bool HasCurrentCounters => CurrentCounterSnapshots.Count > 0;

    /// <summary>Gets whether there are any live/final journey snapshots to display.</summary>
    public bool HasCurrentJourneys => CurrentJourneySnapshots.Count > 0;

    [ObservableProperty]
    public partial string DraftScenarioName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double DraftPlaybackSpeed { get; set; } = 1.0;

    [ObservableProperty]
    public partial double DraftCounterSeedPort { get; set; } = 1;

    [ObservableProperty]
    public partial string DraftCounterSeedCount { get; set; } = "0";

    [ObservableProperty]
    public partial double DraftInputTimeMs { get; set; }

    [ObservableProperty]
    public partial double DraftInputOrder { get; set; }

    [ObservableProperty]
    public partial double DraftInputInPort { get; set; } = 1;

    [ObservableProperty]
    public partial bool DraftInputIsActive { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEffectExpectationDraft))]
    [NotifyPropertyChangedFor(nameof(IsInvocationExpectationDraft))]
    [NotifyPropertyChangedFor(nameof(IsStateExpectationDraft))]
    [NotifyPropertyChangedFor(nameof(IsAbsenceExpectationDraft))]
    [NotifyPropertyChangedFor(nameof(IsOrderedGroupExpectationDraft))]
    [NotifyPropertyChangedFor(nameof(ShowEffectPredicateFields))]
    [NotifyPropertyChangedFor(nameof(ShowInvocationOrCommonPredicateFields))]
    [NotifyPropertyChangedFor(nameof(ShowStatePredicateFields))]
    [NotifyPropertyChangedFor(nameof(ShowCountConstraintFields))]
    [NotifyPropertyChangedFor(nameof(ShowTimeWindowFields))]
    public partial int DraftExpectationKindIndex { get; set; }

    [ObservableProperty]
    public partial string DraftExpectationLabel { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DraftEffectKindIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEffectPredicateFields))]
    [NotifyPropertyChangedFor(nameof(ShowInvocationOrCommonPredicateFields))]
    [NotifyPropertyChangedFor(nameof(ShowStatePredicateFields))]
    public partial int DraftAbsenceTargetKindIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCountConstraintFields))]
    [NotifyPropertyChangedFor(nameof(ShowTimeWindowFields))]
    public partial int DraftStateScopeIndex { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCounterStateDraft))]
    [NotifyPropertyChangedFor(nameof(IsJourneyStateDraft))]
    public partial int DraftStateTargetKindIndex { get; set; }

    [ObservableProperty]
    public partial AutomationLookupOption? SelectedDraftJourneyOption { get; set; }

    [ObservableProperty]
    public partial AutomationLookupOption? SelectedDraftWorkflowOption { get; set; }

    [ObservableProperty]
    public partial AutomationLookupOption? SelectedDraftLocomotiveOption { get; set; }

    [ObservableProperty]
    public partial AutomationLookupOption? SelectedDraftStationOption { get; set; }

    [ObservableProperty]
    public partial string DraftExpectationActionIdText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationInPortText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationAddressText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationFunctionIndexText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationSpeedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationDirection { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DraftExpectationSignalAspectIndex { get; set; }

    [ObservableProperty]
    public partial string DraftExpectationTextContains { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationPathContains { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationDisplayDeviceIdText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationFromMsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationToMsText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftExpectationMinCountText { get; set; } = "1";

    [ObservableProperty]
    public partial string DraftExpectationMaxCountText { get; set; } = "1";

    [ObservableProperty]
    public partial string DraftStateExpectedCountText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int DraftStateExpectedIsActiveIndex { get; set; }

    [ObservableProperty]
    public partial string DraftStateExpectedStopIdText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftStateExpectedStopIndexText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DraftAbsenceForbiddenCountText { get; set; } = string.Empty;

    /// <summary>Gets whether the expectation editor is creating an <see cref="EffectExpectation"/>.</summary>
    public bool IsEffectExpectationDraft => DraftExpectationKindIndex == 0;

    /// <summary>Gets whether the expectation editor is creating an <see cref="InvocationExpectation"/>.</summary>
    public bool IsInvocationExpectationDraft => DraftExpectationKindIndex == 1;

    /// <summary>Gets whether the expectation editor is creating a <see cref="StateExpectation"/>.</summary>
    public bool IsStateExpectationDraft => DraftExpectationKindIndex == 2;

    /// <summary>Gets whether the expectation editor is creating an <see cref="AbsenceExpectation"/>.</summary>
    public bool IsAbsenceExpectationDraft => DraftExpectationKindIndex == 3;

    /// <summary>Gets whether the expectation editor is creating an <see cref="OrderedGroupExpectation"/>.</summary>
    public bool IsOrderedGroupExpectationDraft => DraftExpectationKindIndex == 4;

    /// <summary>Gets whether effect-specific predicate fields are active.</summary>
    public bool ShowEffectPredicateFields =>
        IsEffectExpectationDraft || (IsAbsenceExpectationDraft && DraftAbsenceTargetKindIndex == 0);

    /// <summary>Gets whether workflow/journey/InPort predicate fields are active.</summary>
    public bool ShowInvocationOrCommonPredicateFields =>
        ShowEffectPredicateFields
        || IsInvocationExpectationDraft
        || (IsAbsenceExpectationDraft && DraftAbsenceTargetKindIndex == 1);

    /// <summary>Gets whether state expectation fields are active.</summary>
    public bool ShowStatePredicateFields =>
        IsStateExpectationDraft || (IsAbsenceExpectationDraft && DraftAbsenceTargetKindIndex == 2);

    /// <summary>Gets whether the state expectation targets a counter.</summary>
    public bool IsCounterStateDraft => DraftStateTargetKindIndex == 0;

    /// <summary>Gets whether the state expectation targets a journey.</summary>
    public bool IsJourneyStateDraft => DraftStateTargetKindIndex == 1;

    /// <summary>Gets whether occurrence count bounds are applicable to the current expectation kind.</summary>
    public bool ShowCountConstraintFields =>
        IsEffectExpectationDraft
        || IsInvocationExpectationDraft
        || (IsStateExpectationDraft && DraftStateScopeIndex == (int)AutomationStateScope.Transition);

    /// <summary>Gets whether virtual-time window bounds are applicable to the current expectation kind.</summary>
    public bool ShowTimeWindowFields =>
        IsEffectExpectationDraft
        || IsInvocationExpectationDraft
        || IsAbsenceExpectationDraft
        || (IsStateExpectationDraft && DraftStateScopeIndex == (int)AutomationStateScope.Transition);

    /// <summary>Applies <see cref="DraftScenarioName"/> to the selected scenario.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void ApplyScenarioName() => TryRenameSelectedScenario(DraftScenarioName);

    /// <summary>Applies <see cref="DraftPlaybackSpeed"/> to the runner and saved scenario (when unlocked).</summary>
    [RelayCommand]
    public void ApplyDraftPlaybackSpeed() => SetPlaybackSpeed(DraftPlaybackSpeed);

    /// <summary>Adds or updates a counter seed from the editor draft fields.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void AddOrUpdateCounterSeed()
    {
        if (!double.IsFinite(DraftCounterSeedPort) || DraftCounterSeedPort < 1 || DraftCounterSeedPort > uint.MaxValue)
        {
            SetControlError("scenario.invalid_counter_seed", "Counter seed InPort must be a positive integer.");
            return;
        }

        if (!ulong.TryParse(DraftCounterSeedCount?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            SetControlError("scenario.invalid_counter_seed", "Counter seed Count must be a non-negative integer.");
            return;
        }

        var port = (uint)Math.Truncate(DraftCounterSeedPort);
        TrySetCounterSeed(port, count);
    }

    /// <summary>Removes an existing counter seed from the selected scenario.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void RemoveCounterSeed(AutomationCounterSeedViewModel? seed)
    {
        if (seed is not null)
        {
            TryRemoveCounterSeed(seed.InPort);
        }
    }

    /// <summary>Adds a synthetic feedback input from the editor draft fields.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void AddOrUpdateFeedbackInput()
    {
        if (!double.IsFinite(DraftInputTimeMs) || DraftInputTimeMs < 0)
        {
            SetControlError("scenario.invalid_input", "Synthetic input virtual time (ms) must be finite and non-negative.");
            return;
        }

        if (!double.IsFinite(DraftInputOrder) || DraftInputOrder < 0 || DraftInputOrder > int.MaxValue)
        {
            SetControlError("scenario.invalid_input", "Synthetic input order must be a non-negative integer.");
            return;
        }

        if (!double.IsFinite(DraftInputInPort) || DraftInputInPort < 1 || DraftInputInPort > uint.MaxValue)
        {
            SetControlError("scenario.invalid_input", "Synthetic input InPort must be a positive integer.");
            return;
        }

        long ticks;
        try
        {
            checked
            {
                ticks = (long)Math.Round(DraftInputTimeMs * TimeSpan.TicksPerMillisecond);
            }
        }
        catch (OverflowException)
        {
            SetControlError("scenario.invalid_input", "Synthetic input virtual time exceeds the supported range.");
            return;
        }

        if (!AutomationVirtualClockBounds.IsValidRelativeTicks(ticks))
        {
            SetControlError("scenario.invalid_input", "Synthetic input virtual time exceeds the virtual clock range.");
            return;
        }

        var input = new FeedbackSyntheticInput
        {
            Id = Guid.NewGuid(),
            AtTicks = ticks,
            Order = (int)Math.Truncate(DraftInputOrder),
            InPort = (uint)Math.Truncate(DraftInputInPort),
            IsActive = DraftInputIsActive
        };

        TryAddOrUpdateFeedbackInput(input);
    }

    /// <summary>Removes an existing synthetic input from the selected scenario.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void RemoveFeedbackInput(SyntheticInputViewModel? input)
    {
        if (input is not null)
        {
            TryRemoveInput(input.Id);
        }
    }

    /// <summary>Adds a typed expectation constructed from the current expectation draft fields.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void AddExpectation()
    {
        var label = string.IsNullOrWhiteSpace(DraftExpectationLabel) ? null : DraftExpectationLabel.Trim();

        AutomationExpectation? created = DraftExpectationKindIndex switch
        {
            0 => TryBuildEffectExpectation(label, includeTimeWindow: true, includeCount: true),
            1 => TryBuildInvocationExpectation(label, includeTimeWindow: true, includeCount: true),
            2 => TryBuildStateExpectation(label, forceTransitionScope: false),
            3 => TryBuildAbsenceExpectation(label),
            4 => TryBuildOrderedGroupExpectation(label),
            _ => null
        };

        if (created is not null)
        {
            TryAddOrUpdateExpectation(created);
        }
    }

    /// <summary>Moves an ordered-group slot candidate earlier in the drafted execution order.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void MoveOrderedSlotUp(AutomationOrderedSlotOption? option)
    {
        if (option is null || IsEditingLocked)
        {
            return;
        }

        var index = OrderedGroupSlotOptions.IndexOf(option);
        if (index > 0)
        {
            OrderedGroupSlotOptions.Move(index, index - 1);
        }
    }

    /// <summary>Moves an ordered-group slot candidate later in the drafted execution order.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void MoveOrderedSlotDown(AutomationOrderedSlotOption? option)
    {
        if (option is null || IsEditingLocked)
        {
            return;
        }

        var index = OrderedGroupSlotOptions.IndexOf(option);
        if (index >= 0 && index < OrderedGroupSlotOptions.Count - 1)
        {
            OrderedGroupSlotOptions.Move(index, index + 1);
        }
    }

    /// <summary>Removes an expectation from the selected scenario.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public void RemoveExpectation(AutomationExpectationViewModel? expectation)
    {
        if (expectation is not null)
        {
            TryRemoveExpectation(expectation.Id);
        }
    }

    private void SyncEditorState()
    {
        _isSyncingEditorDrafts = true;
        try
        {
            SyncScenarioDrafts();
            SyncTargetSelections();
            SyncJourneyInitialStateEditors();
            SyncProjectLookupOptions();
            SyncOrderedGroupSlotOptions();
            NotifyProjectionCollectionFlags();
        }
        finally
        {
            _isSyncingEditorDrafts = false;
        }
    }

    private void SyncScenarioDrafts()
    {
        DraftScenarioName = SelectedScenario?.Name ?? string.Empty;
        DraftPlaybackSpeed = PlaybackSpeed;
    }

    private void SyncTargetSelections()
    {
        var project = _attachedProject?.Model;
        var selectedScenario = SelectedScenario?.Model;
        if (project is null)
        {
            TargetJourneyOptions.Clear();
            TargetWorkflowOptions.Clear();
            return;
        }

        var selectedJourneys = selectedScenario?.SelectedJourneyIds.ToHashSet() ?? [];
        SyncTargetOptionCollection(
            TargetJourneyOptions,
            project.Journeys.Select(j => (j.Id, string.IsNullOrWhiteSpace(j.Name) ? j.Id.ToString("D") : j.Name)),
            selectedJourneys,
            (id, isSelected) =>
            {
                if (!_isSyncingEditorDrafts)
                {
                    TrySetJourneySelected(id, isSelected);
                }
            });

        var selectedWorkflows = selectedScenario?.SelectedWorkflowIds.ToHashSet() ?? [];
        SyncTargetOptionCollection(
            TargetWorkflowOptions,
            project.Workflows.Select(w => (w.Id, string.IsNullOrWhiteSpace(w.Name) ? w.Id.ToString("D") : w.Name)),
            selectedWorkflows,
            (id, isSelected) =>
            {
                if (!_isSyncingEditorDrafts)
                {
                    TrySetWorkflowSelected(id, isSelected);
                }
            });
    }

    private void SyncTargetOptionCollection(
        ObservableCollection<AutomationTargetSelectionItem> target,
        IEnumerable<(Guid Id, string Name)> source,
        HashSet<Guid> selectedIds,
        Action<Guid, bool> onChanged)
    {
        var items = source.ToList();
        var matchesExisting = target.Count == items.Count
            && target.Zip(items, static (item, entry) => item.Id == entry.Id && string.Equals(item.Name, entry.Name, StringComparison.Ordinal))
                .All(static match => match);

        if (matchesExisting)
        {
            foreach (var item in target)
            {
                item.SyncSelected(selectedIds.Contains(item.Id));
            }

            return;
        }

        target.Clear();
        foreach (var (id, name) in items)
        {
            target.Add(new AutomationTargetSelectionItem(
                id,
                name,
                selectedIds.Contains(id),
                () => IsEditingLocked || SelectedScenario is null,
                onChanged));
        }
    }

    private void SyncJourneyInitialStateEditors()
    {
        var project = _attachedProject?.Model;
        var scenario = SelectedScenario?.Model;
        if (project is null || scenario is null)
        {
            JourneyInitialStateEditors.Clear();
            return;
        }

        var statesByJourney = scenario.InitialState.JourneyStates
            .Where(s => s is not null)
            .GroupBy(s => s.JourneyId)
            .ToDictionary(g => g.Key, g => g.First());

        JourneyInitialStateEditors.Clear();
        foreach (var journey in project.Journeys)
        {
            var stops = journey.Stations
                .Select((station, index) => new AutomationStopOption(
                    station.Id,
                    index,
                    $"#{index + 1} - {(string.IsNullOrWhiteSpace(station.Name) ? station.Id.ToString("D") : station.Name)}"))
                .ToList();

            statesByJourney.TryGetValue(journey.Id, out var state);
            var isActive = state?.IsActive ?? false;
            var selectedStop = stops.FirstOrDefault(s =>
                (state?.CurrentStopId.HasValue == true && s.StopId == state.CurrentStopId.Value)
                || (state?.CurrentStopIndex.HasValue == true && s.Index == state.CurrentStopIndex.Value))
                ?? stops.FirstOrDefault();

            JourneyInitialStateEditors.Add(new AutomationJourneyInitialStateEditorItem(
                journey.Id,
                string.IsNullOrWhiteSpace(journey.Name) ? journey.Id.ToString("D") : journey.Name,
                isActive,
                stops,
                selectedStop,
                () => IsEditingLocked || SelectedScenario is null,
                (journeyId, active, stopId, stopIndex) =>
                {
                    if (!_isSyncingEditorDrafts)
                    {
                        TrySetJourneyInitialState(journeyId, active, stopId, stopIndex);
                    }
                }));
        }
    }

    private void SyncProjectLookupOptions()
    {
        var project = _attachedProject?.Model;
        SyncLookupCollection(
            ProjectJourneyOptions,
            project?.Journeys.Select(j => new AutomationLookupOption(j.Id, string.IsNullOrWhiteSpace(j.Name) ? j.Id.ToString("D") : j.Name)) ?? [],
            SelectedDraftJourneyOption,
            option => SelectedDraftJourneyOption = option);
        SyncLookupCollection(
            ProjectWorkflowOptions,
            project?.Workflows.Select(w => new AutomationLookupOption(w.Id, string.IsNullOrWhiteSpace(w.Name) ? w.Id.ToString("D") : w.Name)) ?? [],
            SelectedDraftWorkflowOption,
            option => SelectedDraftWorkflowOption = option);
        SyncLookupCollection(
            ProjectLocomotiveOptions,
            project?.Locomotives.Select(l => new AutomationLookupOption(l.Id, string.IsNullOrWhiteSpace(l.Name) ? l.Id.ToString("D") : l.Name)) ?? [],
            SelectedDraftLocomotiveOption,
            option => SelectedDraftLocomotiveOption = option);
        SyncLookupCollection(
            ProjectStationOptions,
            project?.Stations.Select(s => new AutomationLookupOption(s.Id, string.IsNullOrWhiteSpace(s.Name) ? s.Id.ToString("D") : s.Name)) ?? [],
            SelectedDraftStationOption,
            option => SelectedDraftStationOption = option);
    }

    private static void SyncLookupCollection(
        ObservableCollection<AutomationLookupOption> target,
        IEnumerable<AutomationLookupOption> items,
        AutomationLookupOption? currentSelection,
        Action<AutomationLookupOption?> assignSelection)
    {
        var anyOption = new AutomationLookupOption(null, "(Any)");
        var currentId = currentSelection?.Id;

        target.Clear();
        target.Add(anyOption);
        foreach (var item in items)
        {
            target.Add(item);
        }

        var match = currentId.HasValue
            ? target.FirstOrDefault(option => option.Id == currentId.Value) ?? anyOption
            : anyOption;
        assignSelection(match);
    }

    private void SyncOrderedGroupSlotOptions()
    {
        var previousOrder = OrderedGroupSlotOptions
            .Select((item, index) => (item.ExpectationId, item.IsIncluded, index))
            .ToDictionary(entry => entry.ExpectationId, entry => (entry.IsIncluded, entry.index));

        OrderedGroupSlotOptions.Clear();
        if (SelectedScenario is not { } selected)
        {
            return;
        }

        var candidates = selected.Expectations
            .Where(expectation => expectation.Model is EffectExpectation or InvocationExpectation or StateExpectation { Scope: AutomationStateScope.Transition })
            .OrderBy(expectation => previousOrder.TryGetValue(expectation.Id, out var prev) ? prev.index : int.MaxValue)
            .ToList();

        foreach (var expectation in candidates)
        {
            var isIncluded = previousOrder.TryGetValue(expectation.Id, out var prev) && prev.IsIncluded;
            OrderedGroupSlotOptions.Add(new AutomationOrderedSlotOption(
                expectation.Id,
                expectation.SummaryText,
                isIncluded));
        }
    }

    private void NotifyEditorEditLockCommandsChanged()
    {
        ApplyScenarioNameCommand.NotifyCanExecuteChanged();
        AddOrUpdateCounterSeedCommand.NotifyCanExecuteChanged();
        RemoveCounterSeedCommand.NotifyCanExecuteChanged();
        AddOrUpdateFeedbackInputCommand.NotifyCanExecuteChanged();
        RemoveFeedbackInputCommand.NotifyCanExecuteChanged();
        AddExpectationCommand.NotifyCanExecuteChanged();
        RemoveExpectationCommand.NotifyCanExecuteChanged();
        MoveOrderedSlotUpCommand.NotifyCanExecuteChanged();
        MoveOrderedSlotDownCommand.NotifyCanExecuteChanged();
    }

    private void NotifyProjectionCollectionFlags()
    {
        OnPropertyChanged(nameof(HasRunValidationIssues));
        OnPropertyChanged(nameof(HasComparisonOutcomes));
        OnPropertyChanged(nameof(HasTraceEntries));
        OnPropertyChanged(nameof(HasNoTraceEntries));
        OnPropertyChanged(nameof(HasCurrentCounters));
        OnPropertyChanged(nameof(HasCurrentJourneys));
    }

    private EffectExpectation? TryBuildEffectExpectation(string? label, bool includeTimeWindow, bool includeCount)
    {
        if (!TryParseOptionalGuid(DraftExpectationActionIdText, "Action ID", out var actionId)
            || !TryParseOptionalPositiveUInt(DraftExpectationInPortText, "InPort", out var inPort)
            || !TryParseOptionalInt(DraftExpectationAddressText, "Address", out var address)
            || !TryParseOptionalInt(DraftExpectationFunctionIndexText, "Function index", out var functionIndex)
            || !TryParseOptionalInt(DraftExpectationSpeedText, "Speed", out var speed)
            || !TryParseOptionalGuid(DraftExpectationDisplayDeviceIdText, "Display device ID", out var displayId))
        {
            return null;
        }

        AutomationTimeWindow? window = null;
        if (includeTimeWindow && !TryBuildTimeWindow(out window))
        {
            return null;
        }

        var count = OccurrenceConstraint.Exact(1);
        if (includeCount && !TryBuildCountConstraint(out count))
        {
            return null;
        }

        var effectKinds = Enum.GetValues<AutomationEffectKind>();
        var effectKind = DraftEffectKindIndex >= 0 && DraftEffectKindIndex < effectKinds.Length
            ? effectKinds[DraftEffectKindIndex]
            : AutomationEffectKind.Command;

        SignalAspect? signalAspect = null;
        if (DraftExpectationSignalAspectIndex > 0)
        {
            var aspects = Enum.GetValues<SignalAspect>();
            var aspectIndex = DraftExpectationSignalAspectIndex - 1;
            if (aspectIndex < aspects.Length)
            {
                signalAspect = aspects[aspectIndex];
            }
        }

        return new EffectExpectation
        {
            Id = Guid.NewGuid(),
            Label = label,
            Kind = effectKind,
            WorkflowId = SelectedDraftWorkflowOption?.Id,
            ActionId = actionId,
            JourneyId = SelectedDraftJourneyOption?.Id,
            LocomotiveId = SelectedDraftLocomotiveOption?.Id,
            InPort = inPort,
            Address = address,
            FunctionIndex = functionIndex,
            Speed = speed,
            Direction = string.IsNullOrWhiteSpace(DraftExpectationDirection) ? null : DraftExpectationDirection.Trim(),
            SignalAspect = signalAspect,
            TextContains = string.IsNullOrWhiteSpace(DraftExpectationTextContains) ? null : DraftExpectationTextContains.Trim(),
            PathContains = string.IsNullOrWhiteSpace(DraftExpectationPathContains) ? null : DraftExpectationPathContains.Trim(),
            DisplayDeviceId = displayId,
            TargetStationId = SelectedDraftStationOption?.Id,
            TimeWindow = window,
            Count = count
        };
    }

    private InvocationExpectation? TryBuildInvocationExpectation(string? label, bool includeTimeWindow, bool includeCount)
    {
        if (!TryParseOptionalPositiveUInt(DraftExpectationInPortText, "InPort", out var inPort))
        {
            return null;
        }

        AutomationTimeWindow? window = null;
        if (includeTimeWindow && !TryBuildTimeWindow(out window))
        {
            return null;
        }

        var count = OccurrenceConstraint.Exact(1);
        if (includeCount && !TryBuildCountConstraint(out count))
        {
            return null;
        }

        return new InvocationExpectation
        {
            Id = Guid.NewGuid(),
            Label = label,
            WorkflowId = SelectedDraftWorkflowOption?.Id,
            JourneyId = SelectedDraftJourneyOption?.Id,
            InPort = inPort,
            TimeWindow = window,
            Count = count
        };
    }

    private StateExpectation? TryBuildStateExpectation(string? label, bool forceTransitionScope, bool includeTimeWindow = true)
    {
        var scopes = Enum.GetValues<AutomationStateScope>();
        var scope = forceTransitionScope
            ? AutomationStateScope.Transition
            : (DraftStateScopeIndex >= 0 && DraftStateScopeIndex < scopes.Length ? scopes[DraftStateScopeIndex] : AutomationStateScope.Final);

        AutomationTimeWindow? window = null;
        if (scope == AutomationStateScope.Transition && includeTimeWindow && !TryBuildTimeWindow(out window))
        {
            return null;
        }

        var targets = Enum.GetValues<AutomationStateTargetKind>();
        var targetKind = DraftStateTargetKindIndex >= 0 && DraftStateTargetKindIndex < targets.Length
            ? targets[DraftStateTargetKindIndex]
            : AutomationStateTargetKind.Counter;

        uint? inPort = null;
        ulong? expectedCount = null;
        Guid? journeyId = null;
        bool? expectedIsActive = null;
        Guid? expectedStopId = null;
        int? expectedStopIndex = null;

        if (targetKind == AutomationStateTargetKind.Counter)
        {
            if (!TryParseOptionalPositiveUInt(DraftExpectationInPortText, "InPort", out inPort) || inPort is null)
            {
                SetControlError("scenario.invalid_expectation", "Counter state expectation requires a positive InPort.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(DraftStateExpectedCountText))
            {
                if (!ulong.TryParse(DraftStateExpectedCountText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedCount))
                {
                    SetControlError("scenario.invalid_expectation", "Expected count must be a non-negative integer.");
                    return null;
                }

                expectedCount = parsedCount;
            }
        }
        else
        {
            journeyId = SelectedDraftJourneyOption?.Id;
            if (journeyId is null || journeyId == Guid.Empty)
            {
                SetControlError("scenario.invalid_expectation", "Journey state expectation requires selecting a journey.");
                return null;
            }

            expectedIsActive = DraftStateExpectedIsActiveIndex switch
            {
                1 => true,
                2 => false,
                _ => null
            };

            if (!TryParseOptionalGuid(DraftStateExpectedStopIdText, "Expected stop ID", out expectedStopId)
                || !TryParseOptionalInt(DraftStateExpectedStopIndexText, "Expected stop index", out expectedStopIndex))
            {
                return null;
            }
        }

        OccurrenceConstraint? transitionCount = null;
        if (scope == AutomationStateScope.Transition && !forceTransitionScope && TryBuildCountConstraint(out var parsedTransitionCount))
        {
            transitionCount = parsedTransitionCount;
        }
        else if (scope == AutomationStateScope.Transition && !forceTransitionScope)
        {
            return null;
        }

        return new StateExpectation
        {
            Id = Guid.NewGuid(),
            Label = label,
            Scope = scope,
            TargetKind = targetKind,
            InPort = inPort,
            ExpectedCount = expectedCount,
            JourneyId = journeyId,
            ExpectedIsActive = expectedIsActive,
            ExpectedCurrentStopId = expectedStopId,
            ExpectedCurrentStopIndex = expectedStopIndex,
            TimeWindow = scope == AutomationStateScope.Transition ? window : null,
            Count = transitionCount
        };
    }

    private AbsenceExpectation? TryBuildAbsenceExpectation(string? label)
    {
        if (!TryBuildTimeWindow(out var window))
        {
            return null;
        }

        AutomationExpectation? target = DraftAbsenceTargetKindIndex switch
        {
            0 => TryBuildEffectExpectation(null, includeTimeWindow: false, includeCount: false),
            1 => TryBuildInvocationExpectation(null, includeTimeWindow: false, includeCount: false),
            2 => TryBuildStateExpectation(null, forceTransitionScope: true, includeTimeWindow: false),
            _ => null
        };

        if (target is null)
        {
            return null;
        }

        OccurrenceConstraint? forbiddenCount = null;
        if (!string.IsNullOrWhiteSpace(DraftAbsenceForbiddenCountText))
        {
            if (!int.TryParse(DraftAbsenceForbiddenCountText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedForbidden))
            {
                SetControlError("scenario.invalid_expectation", "Absence forbidden count override must be an integer.");
                return null;
            }

            forbiddenCount = OccurrenceConstraint.Exact(parsedForbidden);
        }

        return new AbsenceExpectation
        {
            Id = Guid.NewGuid(),
            Label = label,
            Target = target,
            TimeWindow = window,
            ForbiddenCount = forbiddenCount
        };
    }

    private OrderedGroupExpectation? TryBuildOrderedGroupExpectation(string? label)
    {
        var selectedSlots = OrderedGroupSlotOptions
            .Where(option => option.IsIncluded)
            .Select(option => option.ExpectationId)
            .ToList();

        if (selectedSlots.Count == 0)
        {
            SetControlError("scenario.invalid_expectation", "Select at least one existing effect, invocation, or transition expectation slot for the ordered group.");
            return null;
        }

        var group = new OrderedGroupExpectation
        {
            Id = Guid.NewGuid(),
            Label = label
        };
        foreach (var slotId in selectedSlots)
        {
            group.SlotExpectationIds.Add(slotId);
        }

        return group;
    }

    private bool TryBuildTimeWindow(out AutomationTimeWindow? window)
    {
        window = null;
        var hasFrom = !string.IsNullOrWhiteSpace(DraftExpectationFromMsText);
        var hasTo = !string.IsNullOrWhiteSpace(DraftExpectationToMsText);
        if (!hasFrom && !hasTo)
        {
            return true;
        }

        long? fromTicks = null;
        long? toTicks = null;

        if (hasFrom)
        {
            if (!double.TryParse(DraftExpectationFromMsText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var fromMs)
                || !double.IsFinite(fromMs)
                || fromMs < 0)
            {
                SetControlError("scenario.invalid_expectation", "Time window From (ms) must be a finite non-negative number.");
                return false;
            }

            fromTicks = (long)Math.Round(fromMs * TimeSpan.TicksPerMillisecond);
        }

        if (hasTo)
        {
            if (!double.TryParse(DraftExpectationToMsText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var toMs)
                || !double.IsFinite(toMs)
                || toMs < 0)
            {
                SetControlError("scenario.invalid_expectation", "Time window To (ms) must be a finite non-negative number.");
                return false;
            }

            toTicks = (long)Math.Round(toMs * TimeSpan.TicksPerMillisecond);
        }

        window = new AutomationTimeWindow
        {
            FromTicks = fromTicks,
            ToTicks = toTicks
        };
        return true;
    }

    private bool TryBuildCountConstraint(out OccurrenceConstraint count)
    {
        count = OccurrenceConstraint.Exact(1);
        if (!int.TryParse(DraftExpectationMinCountText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minCount)
            || minCount < 0)
        {
            SetControlError("scenario.invalid_expectation", "Minimum occurrence count must be a non-negative integer.");
            return false;
        }

        if (!int.TryParse(DraftExpectationMaxCountText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxCount)
            || maxCount < minCount)
        {
            SetControlError("scenario.invalid_expectation", "Maximum occurrence count must be greater than or equal to minimum.");
            return false;
        }

        count = OccurrenceConstraint.Range(minCount, maxCount);
        return true;
    }

    private bool TryParseOptionalGuid(string? text, string fieldName, out Guid? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!Guid.TryParse(text.Trim(), out var parsed))
        {
            SetControlError("scenario.invalid_expectation", $"{fieldName} must be a valid GUID.");
            return false;
        }

        value = parsed;
        return true;
    }

    private bool TryParseOptionalPositiveUInt(string? text, string fieldName, out uint? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
        {
            SetControlError("scenario.invalid_expectation", $"{fieldName} must be a positive integer.");
            return false;
        }

        value = parsed;
        return true;
    }

    private bool TryParseOptionalInt(string? text, string fieldName, out int? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            SetControlError("scenario.invalid_expectation", $"{fieldName} must be a valid integer.");
            return false;
        }

        value = parsed;
        return true;
    }
}
