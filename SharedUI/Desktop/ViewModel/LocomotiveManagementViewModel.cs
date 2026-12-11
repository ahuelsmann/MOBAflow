// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Service;
using Backend.Service.Validation;
using Common.Extension;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Domain;
using Desktop.Service;
using Interface;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;

public sealed record AddressFindingViewModel(
    string Id,
    string Message,
    DigitalAddressFindingKind Kind,
    IReadOnlyList<Guid> TargetIds);

/// <summary>
/// Presentation-only projection for locomotive quality, decoder and passport data.
/// All business rules remain in backend services.
/// </summary>
public sealed partial class LocomotiveManagementViewModel : ObservableObject
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "{OperationName} failed")]
    private static partial void LogSaveFailed(ILogger logger, string operationName, Exception exception);

    private readonly IDigitalAddressConflictDetector _conflictDetector;
    private readonly ILocomotiveLibraryService _libraryService;
    private readonly ILocomotivePassportHtmlRenderer _passportRenderer;
    private readonly IDecoderCvService _decoderCvService;
    private readonly IFilePickerService _filePicker;
    private readonly ISolutionSession _session;
    private readonly ILogger<LocomotiveManagementViewModel> _logger;
    private Project? _project;
    private Locomotive? _locomotive;

    public LocomotiveManagementViewModel(
        IDigitalAddressConflictDetector conflictDetector,
        ILocomotiveLibraryService libraryService,
        ILocomotivePassportHtmlRenderer passportRenderer,
        IDecoderCvService decoderCvService,
        IFilePickerService filePicker,
        ISolutionSession session,
        ILogger<LocomotiveManagementViewModel> logger)
    {
        _conflictDetector = conflictDetector ?? throw new ArgumentNullException(nameof(conflictDetector));
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        _passportRenderer = passportRenderer ?? throw new ArgumentNullException(nameof(passportRenderer));
        _decoderCvService = decoderCvService ?? throw new ArgumentNullException(nameof(decoderCvService));
        _filePicker = filePicker ?? throw new ArgumentNullException(nameof(filePicker));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ObservableCollection<AddressFindingViewModel> AddressFindings { get; } = [];

    public ObservableCollection<DecoderCvSnapshot> DecoderSnapshots { get; } = [];

    public ObservableCollection<LocomotiveWhistleRule> WhistleRules { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddressFindings))]
    [NotifyPropertyChangedFor(nameof(AddressFindingSummary))]
    private int _addressFindingCount;

    [ObservableProperty]
    private LocomotivePassport? _passport;

    [ObservableProperty]
    private string? _operationStatus;

    [ObservableProperty]
    private LocomotiveWhistleRule? _selectedWhistleRule;

    public bool HasAddressFindings => AddressFindingCount > 0;

    public string AddressFindingSummary => $"{AddressFindingCount} finding(s) require attention.";

    public string SelectedWhistleRuleName
    {
        get => SelectedWhistleRule?.Name ?? string.Empty;
        set => EditSelectedWhistleRule(nameof(SelectedWhistleRuleName),
            static r => r.Name, static (r, v) => r.Name = v, value ?? string.Empty, "whistle-name", refreshList: true);
    }

    public double SelectedWhistleRuleInPort
    {
        get => SelectedWhistleRule?.InPort ?? 1;
        set => EditSelectedWhistleRuleInt(nameof(SelectedWhistleRuleInPort),
            static r => r.InPort, static (r, v) => r.InPort = v, value, 1, int.MaxValue, "whistle-inport", refreshList: true);
    }

    public double SelectedWhistleRuleFunctionIndex
    {
        get => SelectedWhistleRule?.FunctionIndex ?? 2;
        set => EditSelectedWhistleRuleInt(nameof(SelectedWhistleRuleFunctionIndex),
            static r => r.FunctionIndex, static (r, v) => r.FunctionIndex = v, value, 0, Locomotive.MaxFunctionIndex, "whistle-fn", refreshList: true);
    }

    public double SelectedWhistleRuleDelayMilliseconds
    {
        get => SelectedWhistleRule?.DelayMilliseconds ?? 0;
        set => EditSelectedWhistleRuleInt(nameof(SelectedWhistleRuleDelayMilliseconds),
            static r => r.DelayMilliseconds, static (r, v) => r.DelayMilliseconds = v, value, 0, int.MaxValue, "whistle-delay");
    }

    public double SelectedWhistleRuleActiveDurationMilliseconds
    {
        get => SelectedWhistleRule?.ActiveDurationMilliseconds ?? 1000;
        set => EditSelectedWhistleRuleInt(nameof(SelectedWhistleRuleActiveDurationMilliseconds),
            static r => r.ActiveDurationMilliseconds, static (r, v) => r.ActiveDurationMilliseconds = v, value, 1, int.MaxValue, "whistle-duration");
    }

    public bool SelectedWhistleRuleEnabled
    {
        get => SelectedWhistleRule?.Enabled ?? false;
        set => EditSelectedWhistleRule(nameof(SelectedWhistleRuleEnabled),
            static r => r.Enabled, static (r, v) => r.Enabled = v, value, coalesceSuffix: null, refreshList: true);
    }

    partial void OnSelectedWhistleRuleChanged(LocomotiveWhistleRule? value) => NotifySelectedWhistleRuleChanged();

    public void SetContext(Project? project, Locomotive? locomotive)
    {
        AddressFindings.Clear();
        DecoderSnapshots.Clear();
        SelectedWhistleRule = null;
        Passport = null;
        _project = project;
        _locomotive = locomotive;

        if (project is not null)
        {
            foreach (var finding in _conflictDetector.Detect(project).Findings)
            {
                AddressFindings.Add(new AddressFindingViewModel(
                    finding.Id,
                    finding.Message,
                    finding.Kind,
                    finding.Owners.Select(owner => owner.Id).Distinct().ToArray()));
            }
        }
        AddressFindingCount = AddressFindings.Count;

        RefreshWhistleRules();

        if (locomotive is null)
            return;

        Passport = _libraryService.BuildPassport(locomotive);
        RefreshDecoderSnapshots(locomotive);
    }

    private void RefreshDecoderSnapshots(Locomotive locomotive)
    {
        DecoderSnapshots.Clear();
        foreach (var snapshot in locomotive.Decoder?.CvSnapshots
                     .OrderByDescending(snapshot => snapshot.CapturedAt)
                     .ThenBy(snapshot => snapshot.Id) ?? Enumerable.Empty<DecoderCvSnapshot>())
        {
            DecoderSnapshots.Add(snapshot);
        }
    }

    private void RefreshWhistleRules()
    {
        var selected = SelectedWhistleRule;
        WhistleRules.Clear();
        if (_project is null)
            return;
        foreach (var rule in _project.LocomotiveWhistleRules
                     .Where(rule => _locomotive is null || rule.LocomotiveId == _locomotive.Id)
                     .OrderBy(rule => rule.InPort)
                     .ThenBy(rule => rule.Id))
            WhistleRules.Add(rule);
        if (selected is not null && WhistleRules.Contains(selected))
            SelectedWhistleRule = selected;
    }

    // A replayed step can remove the selected rule or restore rules in another order.
    private Action ReplayedCallback()
    {
        var vmRef = new WeakReference<LocomotiveManagementViewModel>(this);
        return () => { if (vmRef.TryGetTarget(out var vm)) vm.OnWhistleRulesReplayed(); };
    }

    private void OnWhistleRulesReplayed()
    {
        RefreshWhistleRules();
        if (SelectedWhistleRule is not null && !WhistleRules.Contains(SelectedWhistleRule))
            SelectedWhistleRule = null;
        NotifySelectedWhistleRuleChanged();
    }

    private void NotifySelectedWhistleRuleChanged()
    {
        foreach (var p in new[] { nameof(SelectedWhistleRuleName), nameof(SelectedWhistleRuleInPort), nameof(SelectedWhistleRuleFunctionIndex), nameof(SelectedWhistleRuleDelayMilliseconds), nameof(SelectedWhistleRuleActiveDurationMilliseconds), nameof(SelectedWhistleRuleEnabled) })
            OnPropertyChanged(p);
    }

    private void EditSelectedWhistleRuleInt(
        string uiProperty,
        Func<LocomotiveWhistleRule, int> getter,
        Action<LocomotiveWhistleRule, int> setter,
        double raw,
        int min,
        int max,
        string coalesceSuffix,
        bool refreshList = false)
    {
        if (!double.IsFinite(raw))
            return;
        var clamped = (int)Math.Clamp(Math.Round(raw), min, max);
        EditSelectedWhistleRule(uiProperty, getter, setter, clamped, coalesceSuffix, refreshList);
    }

    private void EditSelectedWhistleRule<T>(
        string uiProperty,
        Func<LocomotiveWhistleRule, T> getter,
        Action<LocomotiveWhistleRule, T> setter,
        T newValue,
        string? coalesceSuffix,
        bool refreshList = false)
    {
        if (_project is null || SelectedWhistleRule is not { } rule || !IsProjectRuleInSolution(_session, _project, rule))
            return;

        var oldValue = getter(rule);
        if (EqualityComparer<T>.Default.Equals(oldValue, newValue))
            return;

        var project = _project;
        var session = _session;
        setter(rule, newValue);
        var vmRef = new WeakReference<LocomotiveManagementViewModel>(this);
        session.History?.Record(
            $"Edit whistle rule {rule.Name}",
            undo: () => ApplyWhistleRuleEdit(vmRef, rule, setter, oldValue, uiProperty, refreshList),
            redo: () => ApplyWhistleRuleEdit(vmRef, rule, setter, newValue, uiProperty, refreshList),
            canApply: () => IsProjectRuleInSolution(session, project, rule),
            coalesceKey: coalesceSuffix is null ? null : $"whistle:{rule.Id}:{coalesceSuffix}",
            owner: project);

        if (refreshList)
            RefreshWhistleRules();
        OnPropertyChanged(uiProperty);
        if (!session.IsAutoSaveSuppressed)
        {
            session.NotifyProjectEdited(project);
            session.SaveSolutionInternalAsync().Observe(ReportSaveFailure);
        }
    }

    private static bool IsProjectRuleInSolution(ISolutionSession session, Project project, LocomotiveWhistleRule rule) =>
        (session.Solution?.Projects.Contains(project) == true) && project.LocomotiveWhistleRules.Contains(rule);

    private static bool IsProjectLocomotiveInSolution(ISolutionSession session, Project project, Locomotive locomotive) =>
        (session.Solution?.Projects.Contains(project) == true) && project.Locomotives.Contains(locomotive);

    private static void ApplyWhistleRuleEdit<T>(
        WeakReference<LocomotiveManagementViewModel> vmRef,
        LocomotiveWhistleRule rule,
        Action<LocomotiveWhistleRule, T> setter,
        T value,
        string uiProperty,
        bool refreshList)
    {
        setter(rule, value);
        if (!vmRef.TryGetTarget(out var vm))
            return;

        if (refreshList && vm._project is not null)
            vm.RefreshWhistleRules();
        if (ReferenceEquals(vm.SelectedWhistleRule, rule))
            vm.OnPropertyChanged(uiProperty);
    }

    private void ReportSaveFailure(Exception exception) => LogSaveFailed(_logger, "Save whistle rules", exception);

    [RelayCommand]
    private void AddWhistleRule()
    {
        if (_project is null || _locomotive is null)
            return;
        var rule = new LocomotiveWhistleRule
        {
            Name = "Station whistle",
            LocomotiveId = _locomotive.Id,
            InPort = 1,
            FunctionIndex = 2,
            ActiveDurationMilliseconds = 1000,
            Enabled = false
        };
        SolutionHistoryEdits.Add(_session, $"Add whistle rule {rule.Name} of {_locomotive.Name}", _project,
            _project.LocomotiveWhistleRules, WhistleRules, rule, rule, ReplayedCallback(), onSaveFailed: ReportSaveFailure);
        SelectedWhistleRule = rule;
        OperationStatus = "Whistle rule added. Configure its feedback input and timing.";
    }

    [RelayCommand]
    private void DeleteSelectedWhistleRule()
    {
        if (_project is null || SelectedWhistleRule is null)
            return;
        var rule = SelectedWhistleRule;
        if (!SolutionHistoryEdits.Remove(_session, $"Delete whistle rule {rule.Name}", _project,
            _project.LocomotiveWhistleRules, WhistleRules, rule, rule, ReplayedCallback(), onSaveFailed: ReportSaveFailure))
        {
            OperationStatus = "The whistle rule could not be removed.";
            return;
        }

        SelectedWhistleRule = null;
        OperationStatus = "Whistle rule removed.";
    }

    [RelayCommand]
    private async Task ExportPassportAsync()
    {
        if (Passport is null)
            return;
        try
        {
            var path = await _filePicker.SaveHtmlFileAsync(SafeFileName(Passport.Name) + "-passport");
            if (path is null)
                return;
            await File.WriteAllTextAsync(path, _passportRenderer.Render(Passport));
            OperationStatus = "Locomotive passport exported.";
        }
        catch (Exception exception)
        {
            OperationStatus = $"Passport export failed: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportLatestCvSnapshotAsync()
    {
        var snapshot = DecoderSnapshots.FirstOrDefault();
        if (snapshot is null)
            return;
        try
        {
            var path = await _filePicker.SaveJsonFileAsync(SafeFileName(snapshot.Name) + "-cv-backup");
            if (path is null)
                return;
            await File.WriteAllTextAsync(path, _decoderCvService.Export(snapshot));
            OperationStatus = "CV backup exported.";
        }
        catch (Exception exception)
        {
            OperationStatus = $"CV export failed: {exception.Message}";
        }
    }

    [RelayCommand]
    private async Task ImportCvSnapshotAsync()
    {
        if (_locomotive is not { } locomotive)
            return;
        var project = _project;
        var session = _session;
        try
        {
            var path = await _filePicker.BrowseForJsonFileAsync();
            if (path is null)
                return;
            var json = await File.ReadAllTextAsync(path);
            var decoder = locomotive.Decoder;
            var createdProfile = decoder is null;
            var protocol = decoder?.Protocol ?? DecoderProtocol.Dcc;
            var snapshot = _decoderCvService.Import(json, protocol);
            if (project is null || !IsProjectLocomotiveInSolution(session, project, locomotive))
            {
                OperationStatus = "CV import cancelled: the locomotive is no longer in the solution.";
                return;
            }
            if (createdProfile)
            {
                decoder = new LocomotiveDecoderProfile { Protocol = protocol };
                locomotive.Decoder = decoder;
            }
            decoder!.CvSnapshots.Add(snapshot);
            if (ReferenceEquals(_locomotive, locomotive))
            {
                RefreshDecoderSnapshots(locomotive);
                Passport = _libraryService.BuildPassport(locomotive);
            }
            var vmRef = new WeakReference<LocomotiveManagementViewModel>(this);
            session.History?.Record(
                $"Import CV backup for {locomotive.Name}",
                undo: () => ApplyImportedCvSnapshot(vmRef, locomotive, createdProfile ? null : decoder, snapshot, add: false),
                redo: () => ApplyImportedCvSnapshot(vmRef, locomotive, decoder, snapshot, add: true),
                canApply: () => IsProjectLocomotiveInSolution(session, project, locomotive),
                owner: project);
            // From here on the snapshot is imported and the undo step is recorded: a failing save must not claim otherwise.
            // Suppressed auto-save (loading, batch edits) stays suppressed, like for every other history-recorded edit.
            if (!session.IsAutoSaveSuppressed)
            {
                try
                {
                    session.NotifyProjectEdited(project);
                    await session.SaveSolutionInternalAsync().ConfigureAwait(true);
                }
                catch (Exception saveException)
                {
                    LogSaveFailed(_logger, "Import CV backup", saveException);
                    OperationStatus = $"CV backup imported, but saving the solution failed: {saveException.Message}";
                    return;
                }
            }
            OperationStatus = "CV backup imported.";
        }
        catch (Exception exception)
        {
            OperationStatus = $"CV import failed: {exception.Message}";
        }
    }

    private static void ApplyImportedCvSnapshot(
        WeakReference<LocomotiveManagementViewModel> vmRef, Locomotive locomotive,
        LocomotiveDecoderProfile? decoder, DecoderCvSnapshot snapshot, bool add)
    {
        if (add)
        {
            locomotive.Decoder = decoder;
            if (decoder is not null && !decoder.CvSnapshots.Contains(snapshot))
                decoder.CvSnapshots.Add(snapshot);
        }
        else if (decoder is null)
            locomotive.Decoder = null;
        else
            decoder.CvSnapshots.Remove(snapshot);

        if (vmRef.TryGetTarget(out var vm) && ReferenceEquals(vm._locomotive, locomotive))
        {
            vm.RefreshDecoderSnapshots(locomotive);
            vm.Passport = vm._libraryService.BuildPassport(locomotive);
        }
    }

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(value.Where(character => !invalid.Contains(character)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "locomotive" : safe;
    }
}
