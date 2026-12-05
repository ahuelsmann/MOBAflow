// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Service;
using Backend.Service.Validation;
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
        foreach (var snapshot in locomotive.Decoder?.CvSnapshots
                     .OrderByDescending(snapshot => snapshot.CapturedAt)
                     .ThenBy(snapshot => snapshot.Id) ?? Enumerable.Empty<DecoderCvSnapshot>())
            DecoderSnapshots.Add(snapshot);
    }

    private void RefreshWhistleRules()
    {
        WhistleRules.Clear();
        if (_project is null)
            return;
        foreach (var rule in _project.LocomotiveWhistleRules
                     .Where(rule => _locomotive is null || rule.LocomotiveId == _locomotive.Id)
                     .OrderBy(rule => rule.InPort)
                     .ThenBy(rule => rule.Id))
            WhistleRules.Add(rule);
    }

    // A replayed step can remove the selected rule or restore rules in another order.
    private void OnWhistleRulesReplayed()
    {
        RefreshWhistleRules();
        if (SelectedWhistleRule is not null && !WhistleRules.Contains(SelectedWhistleRule))
            SelectedWhistleRule = null;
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
            _project.LocomotiveWhistleRules, WhistleRules, rule, rule, OnWhistleRulesReplayed, onSaveFailed: ReportSaveFailure);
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
            _project.LocomotiveWhistleRules, WhistleRules, rule, rule, OnWhistleRulesReplayed, onSaveFailed: ReportSaveFailure))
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
        if (_locomotive is null)
            return;
        try
        {
            var path = await _filePicker.BrowseForJsonFileAsync();
            if (path is null)
                return;
            var json = await File.ReadAllTextAsync(path);
            var decoder = _locomotive.Decoder;
            var protocol = decoder?.Protocol ?? DecoderProtocol.Dcc;
            var snapshot = _decoderCvService.Import(json, protocol);
            if (decoder is null)
            {
                decoder = new LocomotiveDecoderProfile { Protocol = protocol };
                _locomotive.Decoder = decoder;
            }
            decoder.CvSnapshots.Add(snapshot);
            DecoderSnapshots.Insert(0, snapshot);
            Passport = _libraryService.BuildPassport(_locomotive);
            await SaveChangesAsync();
            OperationStatus = "CV backup imported.";
        }
        catch (Exception exception)
        {
            OperationStatus = $"CV import failed: {exception.Message}";
        }
    }

    private Task SaveChangesAsync()
        => _session.SaveSolutionInternalAsync();

    private static string SafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(value.Where(character => !invalid.Contains(character)).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(safe) ? "locomotive" : safe;
    }
}
