// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Common.Extension;

using Configuration;

using CommunityToolkit.Mvvm.ComponentModel;
using Interface;
using Moba.SharedUI.Desktop.Service;
using CommunityToolkit.Mvvm.Input;
using Moba.SharedUI.Service;
using Microsoft.Extensions.Logging;

using Speech.Base;

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;

/// <summary>
/// Owns application settings presentation, speech testing and immediate persistence.
/// Automatically saves settings immediately after each change.
/// </summary>
public sealed partial class SettingsPageViewModel : ObservableObject
{
    private readonly UiSettings _settings;
    private readonly ISettingsService _settingsService;
    private readonly bool _z21SimulatorEnabledAtStart;
    private readonly LayoutPersistenceService _layout;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<SettingsPageViewModel> _logger;
    private readonly IFeatureTogglePageProvider _featureTogglePageProvider;
    private readonly ISpeechOutput _speechOutput;
    private readonly List<ISpeechProvider> _speechProviders;
    private readonly ISpeechCredentialStore _credentialStore;
    private readonly IDialogService _dialogService;
    private int _capabilityRequestVersion;

    /// <summary>Creates shared settings presentation state with host-provided persistence and speech integration.</summary>
    /// <param name="settings">The shared application settings this page edits.</param>
    /// <param name="settingsService">Persists every change immediately.</param>
    /// <param name="uiDispatcher">Marshals speech test results back to the UI thread.</param>
    /// <param name="logger">Logger for persistence and speech test failures.</param>
    /// <param name="featureTogglePageProvider">Pages that can be switched on and off in Settings.</param>
    /// <param name="speechOutput">Speaks the speech test message with the current provider and options.</param>
    /// <param name="dialogService">Confirms destructive feedback-point reductions; pass <see cref="NullDialogService"/> in non-interactive hosts.</param>
    /// <param name="speechProviders">Registered synthesis providers; null lists the built-in provider IDs without capability checks.</param>
    /// <param name="credentialStore">Operating-system store for the Azure subscription key; null disables key storage.</param>
    public SettingsPageViewModel(
        UiSettings settings,
        ISettingsService settingsService,
        LayoutPersistenceService layout,
        IUiDispatcher uiDispatcher,
        ILogger<SettingsPageViewModel> logger,
        IFeatureTogglePageProvider featureTogglePageProvider,
        ISpeechOutput speechOutput,
        IDialogService dialogService,
        IEnumerable<ISpeechProvider>? speechProviders = null,
        ISpeechCredentialStore? credentialStore = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(featureTogglePageProvider);
        ArgumentNullException.ThrowIfNull(speechOutput);
        ArgumentNullException.ThrowIfNull(dialogService);
        _settings = settings;
        _settingsService = settingsService;
        _z21SimulatorEnabledAtStart = settings.Z21.Simulator.Enabled;
        _layout = layout;
        _uiDispatcher = uiDispatcher;
        _logger = logger;
        _featureTogglePageProvider = featureTogglePageProvider;
        _speechOutput = speechOutput;
        _speechProviders = speechProviders?.ToList() ?? [];
        _credentialStore = credentialStore ?? new NullSpeechCredentialStore();
        _dialogService = dialogService;
        InitializeSpeechProviders(speechProviders is not null);
        InitializeFeatureToggleItems();
        RefreshAzureApiKeyState();
        if (_speechOutput is SpeechOutput output)
        {
            SubscribeToDiagnostics(output);
            ApplySpeechDiagnostic(output.LastDiagnostic, output.PendingSynthesisCount);
        }

        RefreshProviderCapabilitiesInBackground();
    }

    private void SubscribeToDiagnostics(SpeechOutput output)
    {
        var weakThis = new WeakReference<SettingsPageViewModel>(this);
        void Handler(object? sender, SpeechDiagnosticEventArgs e)
        {
            if (weakThis.TryGetTarget(out var target))
            {
                target.OnSpeechDiagnosticRecorded(sender, e);
            }
            else
            {
                output.DiagnosticRecorded -= Handler;
            }
        }
        output.DiagnosticRecorded += Handler;
    }

    /// <summary>Raised only after the configured feedback point count actually changes.</summary>
    public event EventHandler? FeedbackPointCountChanged;

    /// <summary>Raised when a settings reset begins so UI editors immediately cancel queued pre-reset edits.</summary>
    public event EventHandler? SettingsResetting;

    /// <summary>Raised when settings are reset to defaults so UI editors clear stale drafts and validation errors.</summary>
    public event EventHandler? SettingsResetToDefaults;

    /// <summary>True while <see cref="ResetToDefaultsCommand"/> is resetting persisted settings.</summary>
    public bool IsResettingToDefaults { get; private set; }

    private int _settingsResetGeneration;

    /// <summary>Raised when one or more toggleable pages change availability.</summary>
    public event EventHandler? FeatureTogglesChanged;

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool ShowSuccessMessage { get; set; }

    [ObservableProperty]
    public partial int SelectedThemeIndex { get; set; } = 1;

    /// <summary>Gets or sets the persisted shell theme.</summary>
    public bool IsDarkMode
    {
        get => _settings.Application.IsDarkMode;
        set => UpdateSetting(() => _settings.Application.IsDarkMode,
            updated => _settings.Application.IsDarkMode = updated, value, nameof(IsDarkMode));
    }

    private void PersistSettingsSafely()
    {
        _settingsService.SaveSettingsAsync(_settings)
            .Observe(ex => LogPersistSettingsFailed(_logger, ex));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Persist settings failed")]
    private static partial void LogPersistSettingsFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech provider capabilities could not be read")]
    private static partial void LogProviderCapabilitiesFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Azure speech key storage failed: {ExceptionType}")]
    private static partial void LogAzureKeyStorageFailed(ILogger logger, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech cache operation failed")]
    private static partial void LogSpeechCacheFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech test failed")]
    private static partial void LogSpeechTestFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Speech test failed: {Reason}")]
    private static partial void LogSpeechTestUnsuccessful(ILogger logger, string reason);

    private readonly List<PiperVoiceOption> _availablePiperVoiceOptions = [];
    private string _selectedPiperLanguage = string.Empty;

    private void PersistSettings()
    {
        PersistSettingsSafely();
    }

    private bool UpdateSetting<T>(
        Func<T> currentValue,
        Action<T> applyValue,
        T newValue,
        string propertyName,
        params string[] additionalPropertyNames)
    {
        if (EqualityComparer<T>.Default.Equals(currentValue(), newValue))
        {
            return false;
        }

        applyValue(newValue);
        OnPropertyChanged(propertyName);
        foreach (var additionalPropertyName in additionalPropertyNames)
        {
            OnPropertyChanged(additionalPropertyName);
        }

        PersistSettings();
        return true;
    }

    // Seconds settings come from sliders; smaller differences are not a change.
    private const double SecondsSettingTolerance = 0.0001;

    #region Settings Properties
    /// <summary>
    /// Application settings - exposed for direct binding.
    /// Settings are stored in appsettings.json (not in Solution).
    /// </summary>
    public UiSettings Settings => _settings;

    // Wrapper properties for Settings page bindings
    /// <summary>
    /// Gets or sets the explicitly configured ESP32 display address.
    /// </summary>
    public string DisplayIpAddress
    {
        get => _settings.Display.Esp32IpAddress;
        set
        {
            var normalized = value?.Trim() ?? string.Empty;
            if (_settings.Display.Esp32IpAddress != normalized)
            {
                _settings.Display.Esp32IpAddress = normalized;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the UDP port for display protocol v1.0.
    /// </summary>
    public int DisplayPort
    {
        get => _settings.Display.Port;
        set
        {
            if (_settings.Display.Port != value)
            {
                _settings.Display.Port = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the retry interval in seconds for the automatic Z21 auto-connect logic.
    /// </summary>
    public double Z21AutoConnectRetryInterval
    {
        get => _settings.Z21.AutoConnectRetryIntervalSeconds;
        set
        {
            if (_settings.Z21.AutoConnectRetryIntervalSeconds != (int)value)
            {
                _settings.Z21.AutoConnectRetryIntervalSeconds = (int)value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the polling interval in seconds for Z21 system state updates.
    /// </summary>
    public double Z21SystemStatePollingInterval
    {
        get => _settings.Z21.SystemStatePollingIntervalSeconds;
        set
        {
            if (_settings.Z21.SystemStatePollingIntervalSeconds != (int)value)
            {
                _settings.Z21.SystemStatePollingIntervalSeconds = (int)value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the path to the local Piper executable.
    /// </summary>
    public string PiperExecutablePath
    {
        get => _settings.Speech.Piper.ExecutablePath;
        set
        {
            if (_settings.Speech.Piper.ExecutablePath != value)
            {
                _settings.Speech.Piper.ExecutablePath = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PiperConfigurationStatus));
                PersistSettings();
                RefreshProviderCapabilitiesInBackground();
            }
        }
    }

    /// <summary>
    /// Gets or sets the path to the local Piper voice model.
    /// </summary>
    public string PiperModelPath
    {
        get => _settings.Speech.Piper.ModelPath;
        set
        {
            if (_settings.Speech.Piper.ModelPath != value)
            {
                _settings.Speech.Piper.ModelPath = value ?? string.Empty;
                var configPath = $"{_settings.Speech.Piper.ModelPath}.json";
                _settings.Speech.Piper.ConfigPath = File.Exists(configPath) ? configPath : string.Empty;
                _settings.Speech.VoiceName = Path.GetFileNameWithoutExtension(_settings.Speech.Piper.ModelPath);
                RefreshPiperVoiceOptions();
                OnPropertyChanged();
                OnPropertyChanged(nameof(PiperConfigPath));
                OnPropertyChanged(nameof(VoiceName));
                OnPropertyChanged(nameof(SelectedPiperVoiceName));
                OnPropertyChanged(nameof(PiperConfigurationStatus));
                PersistSettings();
                RefreshProviderCapabilitiesInBackground();
            }
        }
    }

    /// <summary>
    /// Gets or sets the optional path to the Piper model configuration file.
    /// </summary>
    public string PiperConfigPath
    {
        get => _settings.Speech.Piper.ConfigPath;
        set
        {
            if (_settings.Speech.Piper.ConfigPath != value)
            {
                _settings.Speech.Piper.ConfigPath = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PiperConfigurationStatus));
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the speech rate used for synthesized announcements.
    /// </summary>
    public int SpeechRate
    {
        get => _settings.Speech.Rate;
        set
        {
            if (_settings.Speech.Rate != value)
            {
                _settings.Speech.Rate = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the optional pause inserted between Piper sentences.
    /// </summary>
    public double PiperSentenceSilenceSeconds
    {
        get => _settings.Speech.Piper.SentenceSilenceSeconds;
        set
        {
            var clampedValue = Math.Clamp(value, 0, 2);
            if (Math.Abs(_settings.Speech.Piper.SentenceSilenceSeconds - clampedValue) > SecondsSettingTolerance)
            {
                _settings.Speech.Piper.SentenceSilenceSeconds = clampedValue;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets whether the last Piper WAV is preserved for external playback diagnostics.
    /// </summary>
    public bool EnablePiperAudioDiagnostics
    {
        get => _settings.Speech.Piper.EnableAudioDiagnostics;
        set
        {
            if (_settings.Speech.Piper.EnableAudioDiagnostics != value)
            {
                _settings.Speech.Piper.EnableAudioDiagnostics = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Describes whether the Piper executable, voice model, and optional configuration are usable.
    /// </summary>
    public string PiperConfigurationStatus
    {
        get
        {
            if (!File.Exists(PiperExecutablePath))
            {
                return "Piper executable path is missing or invalid.";
            }

            if (!File.Exists(PiperModelPath))
            {
                return "Piper voice model path is missing or invalid.";
            }

            if (!string.IsNullOrWhiteSpace(PiperConfigPath) && !File.Exists(PiperConfigPath))
            {
                return "Optional Piper configuration path is invalid.";
            }

            return $"Piper is ready with voice model '{Path.GetFileNameWithoutExtension(PiperModelPath)}'.";
        }
    }

    /// <summary>
    /// Gets or sets the speech output volume as a percentage value.
    /// </summary>
    public double SpeechVolume
    {
        get => _settings.Speech.Volume;
        set
        {
            if (!double.IsFinite(value) || value < 0)
            {
                OnPropertyChanged();
                return;
            }

            if ((uint)value != _settings.Speech.Volume)
            {
                _settings.Speech.Volume = (uint)value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the voice/model name used for announcements.
    /// </summary>
    public string VoiceName
    {
        get => _settings.Speech.VoiceName;
        set
        {
            if (_settings.Speech.VoiceName != value)
            {
                _settings.Speech.VoiceName = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Available Piper languages derived from installed voice model file names.
    /// </summary>
    public ObservableCollection<string> AvailablePiperLanguages { get; } = [];

    /// <summary>
    /// Available Piper voices for the selected language.
    /// </summary>
    public ObservableCollection<string> AvailablePiperVoices { get; } = [];

    /// <summary>
    /// Currently selected Piper language, for example de_DE or en_US.
    /// </summary>
    public string SelectedPiperLanguage
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_selectedPiperLanguage))
            {
                _selectedPiperLanguage = GetLanguageFromVoiceName(VoiceName);
            }

            return _selectedPiperLanguage;
        }
        set
        {
            if (_selectedPiperLanguage == value)
            {
                return;
            }

            _selectedPiperLanguage = value ?? string.Empty;
            OnPropertyChanged();
            RefreshFilteredPiperVoices();
        }
    }

    /// <summary>
    /// Currently selected Piper voice option.
    /// </summary>
    public string SelectedPiperVoiceName
    {
        get
        {
            RefreshPiperVoiceOptionsIfNeeded();
            return _availablePiperVoiceOptions.FirstOrDefault(voice =>
                voice.ModelPath.Equals(PiperModelPath, StringComparison.OrdinalIgnoreCase))?.Name
                ?? VoiceName;
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value.Equals(VoiceName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var selectedVoice = _availablePiperVoiceOptions.FirstOrDefault(voice =>
                voice.Name.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (selectedVoice == null)
            {
                return;
            }

            _settings.Speech.Piper.ModelPath = selectedVoice.ModelPath;
            _settings.Speech.Piper.ConfigPath = selectedVoice.ConfigPath;
            _settings.Speech.VoiceName = selectedVoice.Name;
            _selectedPiperLanguage = selectedVoice.Language;

            RefreshFilteredPiperVoices();
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedPiperLanguage));
            OnPropertyChanged(nameof(PiperModelPath));
            OnPropertyChanged(nameof(PiperConfigPath));
            OnPropertyChanged(nameof(VoiceName));
            PersistSettings();
        }
    }

    /// <summary>
    /// Custom test message for speech synthesis test.
    /// User can modify this text in Settings UI.
    /// </summary>
    public string SpeechTestMessage
    {
        get => _settings.Speech.TestMessage;
        set
        {
            if (_settings.Speech.TestMessage != value)
            {
                _settings.Speech.TestMessage = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Registered speech providers for selection; the built-in IDs when the host registers none.
    /// </summary>
    public ObservableCollection<SpeechProviderOption> AvailableSpeechProviders { get; } = [];

    /// <summary>Local providers that can serve as fallback, plus an empty "None" option.</summary>
    public ObservableCollection<SpeechProviderOption> AvailableFallbackProviders { get; } = [];

    private const string SystemSpeechProviderId = "system-speech";
    private const string PiperProviderId = "piper";
    private const string AzureProviderId = "azure";

    private void InitializeSpeechProviders(bool hasRegisteredProviders)
    {
        AvailableSpeechProviders.Clear();
        AvailableFallbackProviders.Clear();
        AvailableFallbackProviders.Add(new SpeechProviderOption(string.Empty, "None"));
        if (hasRegisteredProviders)
        {
            foreach (var provider in _speechProviders)
            {
                AvailableSpeechProviders.Add(new SpeechProviderOption(provider.Id, provider.DisplayName));
                if (provider.IsLocal)
                {
                    AvailableFallbackProviders.Add(new SpeechProviderOption(provider.Id, provider.DisplayName));
                }
            }

            return;
        }

        AvailableSpeechProviders.Add(new SpeechProviderOption(SystemSpeechProviderId, "System Speech (Windows SAPI)"));
        AvailableSpeechProviders.Add(new SpeechProviderOption(PiperProviderId, "Piper TTS"));
        AvailableSpeechProviders.Add(new SpeechProviderOption(AzureProviderId, "Azure AI Speech"));
        AvailableFallbackProviders.Add(new SpeechProviderOption(SystemSpeechProviderId, "System Speech (Windows SAPI)"));
        AvailableFallbackProviders.Add(new SpeechProviderOption(PiperProviderId, "Piper TTS"));
    }

    /// <summary>Gets or sets the local provider used when the selected provider is unavailable; empty means none.</summary>
    public string SelectedFallbackProviderId
    {
        get => _settings.Speech.FallbackProviderId;
        set
        {
            var normalized = value ?? string.Empty;
            if (_settings.Speech.FallbackProviderId != normalized)
            {
                _settings.Speech.FallbackProviderId = normalized;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Currently selected speech provider ID.
    /// </summary>
    public string SelectedSpeechProviderId
    {
        get => _settings.Speech.ProviderId;
        set
        {
            if (_settings.Speech.ProviderId != value)
            {
                _settings.Speech.ProviderId = value;
                _settings.Speech.VoiceName = string.Empty;
                OnPropertyChanged(nameof(VoiceName));
                OnPropertyChanged(nameof(SelectedPiperVoiceName));
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsPiperSpeechProviderSelected));
                OnPropertyChanged(nameof(IsSystemSpeechProviderSelected));
                OnPropertyChanged(nameof(IsAzureSpeechProviderSelected));
                OnPropertyChanged(nameof(SelectedSpeechProviderName));
                PersistSettings();
                RefreshProviderCapabilitiesInBackground();
            }
        }
    }

    /// <summary>The readable name of the selected local provider.</summary>
    public string SelectedSpeechProviderName => AvailableSpeechProviders
        .FirstOrDefault(provider => provider.Id == SelectedSpeechProviderId)?.DisplayName ?? "System Speech (Windows SAPI)";

    /// <summary>
    /// Returns true if Piper TTS is selected.
    /// Used to show/hide Piper-specific settings.
    /// </summary>
    public bool IsPiperSpeechProviderSelected =>
        SelectedSpeechProviderId == PiperProviderId;

    /// <summary>Whether Windows speech options are displayed.</summary>
    public bool IsSystemSpeechProviderSelected =>
        SelectedSpeechProviderId == SystemSpeechProviderId;

    /// <summary>Whether Azure AI Speech options are displayed.</summary>
    public bool IsAzureSpeechProviderSelected =>
        SelectedSpeechProviderId == AzureProviderId;

    /// <summary>Windows voice used when the shared voice selection is empty.</summary>
    public string SystemSpeechDefaultVoiceName
    {
        get => _settings.Speech.SystemSpeech.DefaultVoiceName;
        set
        {
            if (SetProperty(_settings.Speech.SystemSpeech.DefaultVoiceName, value ?? string.Empty,
                _settings.Speech.SystemSpeech, static (model, voice) => model.DefaultVoiceName = voice))
            {
                OnPropertyChanged(nameof(SelectedSystemSpeechVoiceOption));
                PersistSettings();
            }
        }
    }

    /// <summary>Installed Windows voice matching <see cref="SystemSpeechDefaultVoiceName"/>, if present in <see cref="AvailableProviderVoices"/>.</summary>
    public string? SelectedSystemSpeechVoiceOption
    {
        get => AvailableProviderVoices.FirstOrDefault(voice =>
            string.Equals(voice, SystemSpeechDefaultVoiceName, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                SystemSpeechDefaultVoiceName = value;
            }
        }
    }

    /// <summary>
    /// Refreshes installed Piper voice options from the configured model directory.
    /// </summary>
    public void RefreshPiperVoiceOptions()
    {
        _availablePiperVoiceOptions.Clear();
        AvailablePiperLanguages.Clear();

        var modelDirectory = Path.GetDirectoryName(PiperModelPath);
        if (string.IsNullOrWhiteSpace(modelDirectory) || !Directory.Exists(modelDirectory))
        {
            AvailablePiperVoices.Clear();
            return;
        }

        foreach (var modelPath in Directory.EnumerateFiles(modelDirectory, "*.onnx").OrderBy(Path.GetFileName))
        {
            var name = Path.GetFileNameWithoutExtension(modelPath);
            var language = GetLanguageFromVoiceName(name);
            var configPath = $"{modelPath}.json";
            _availablePiperVoiceOptions.Add(new PiperVoiceOption(
                name,
                language,
                modelPath,
                File.Exists(configPath) ? configPath : string.Empty));
        }

        foreach (var language in _availablePiperVoiceOptions
            .Select(voice => voice.Language)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(language => language))
        {
            AvailablePiperLanguages.Add(language);
        }

        var currentLanguage = GetLanguageFromVoiceName(VoiceName);
        if (string.IsNullOrWhiteSpace(_selectedPiperLanguage) || !AvailablePiperLanguages.Contains(_selectedPiperLanguage))
        {
            _selectedPiperLanguage = AvailablePiperLanguages.Contains(currentLanguage)
                ? currentLanguage
                : AvailablePiperLanguages.FirstOrDefault() ?? string.Empty;
        }

        RefreshFilteredPiperVoices();
        OnPropertyChanged(nameof(SelectedPiperLanguage));
        OnPropertyChanged(nameof(SelectedPiperVoiceName));
    }

    private void RefreshPiperVoiceOptionsIfNeeded()
    {
        if (_availablePiperVoiceOptions.Count == 0)
        {
            RefreshPiperVoiceOptions();
        }
    }

    private void RefreshFilteredPiperVoices()
    {
        AvailablePiperVoices.Clear();

        foreach (var voice in _availablePiperVoiceOptions
            .Where(voice => string.IsNullOrWhiteSpace(_selectedPiperLanguage)
                || voice.Language.Equals(_selectedPiperLanguage, StringComparison.OrdinalIgnoreCase))
            .OrderBy(voice => voice.Name))
        {
            AvailablePiperVoices.Add(voice.Name);
        }
    }

    private static string GetLanguageFromVoiceName(string? voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
        {
            return string.Empty;
        }

        var firstDashIndex = voiceName.IndexOf('-', StringComparison.Ordinal);
        return firstDashIndex > 0
            ? voiceName[..firstDashIndex]
            : voiceName;
    }

    /// <summary>
    /// Gets or sets a value indicating whether the last used solution is automatically loaded on startup.
    /// </summary>
    public bool AutoLoadLastSolution
    {
        get => _settings.Application.AutoLoadLastSolution;
        set
        {
            if (_settings.Application.AutoLoadLastSolution != value)
            {
                _settings.Application.AutoLoadLastSolution = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the WebApp should be started automatically with the desktop app.
    /// </summary>
    public bool AutoStartWebApp
    {
        get => _settings.Application.AutoStartWebApp;
        set
        {
            if (_settings.Application.AutoStartWebApp != value)
            {
                _settings.Application.AutoStartWebApp = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    // REST API Settings
    /// <summary>
    /// Gets or sets the TCP port used by the REST API hosted by the WebApp.
    /// </summary>
    public int RestApiPort
    {
        get => _settings.RestApi.Port;
        set
        {
            if (_settings.RestApi.Port != value)
            {
                _settings.RestApi.Port = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the base folder for MOBAflow photos (e.g. OneDrive path). Empty = My Documents\MOBAflow\Photos.
    /// </summary>
    public string PhotoStoragePath
    {
        get => _settings.Application.PhotoStoragePath;
        set
        {
            var v = value;
            if (_settings.Application.PhotoStoragePath != v)
            {
                _settings.Application.PhotoStoragePath = v;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the periodic health check is enabled.
    /// </summary>
    public bool HealthCheckEnabled
    {
        get => _settings.HealthCheck.Enabled;
        set
        {
            if (_settings.HealthCheck.Enabled != value)
            {
                _settings.HealthCheck.Enabled = value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Gets or sets the interval in seconds between health check executions.
    /// </summary>
    public double HealthCheckIntervalSeconds
    {
        get => _settings.HealthCheck.IntervalSeconds;
        set
        {
            if (_settings.HealthCheck.IntervalSeconds != (int)value)
            {
                _settings.HealthCheck.IntervalSeconds = (int)value;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>
    /// Practical upper bound for configured feedback points to prevent excessive synchronous counter allocation.
    /// </summary>
    public const int MaxFeedbackPoints = 2048;

    /// <summary>
    /// Gets or sets the configured number of feedback points used for lap counting statistics.
    /// </summary>
    public double CountOfFeedbackPoints
    {
        get => _settings.Counter.CountOfFeedbackPoints;
        set
        {
            // A cleared NumberBox reports NaN, which would convert to zero and remove every saved counter;
            // overly large values would allocate millions of InPort counter entries synchronously.
            if (!double.IsFinite(value) || value < 0 || value > MaxFeedbackPoints || value != Math.Truncate(value))
            {
                OnPropertyChanged();
                return;
            }

            if (_settings.Counter.CountOfFeedbackPoints != (int)value)
            {
                _settings.Counter.CountOfFeedbackPoints = (int)value;
                OnPropertyChanged();
                PersistSettings();

                FeedbackPointCountChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// Updates <see cref="CountOfFeedbackPoints"/> from UI editors, asking for confirmation before
    /// lowering the global limit because active project counter stores immediately prune and save removed InPorts.
    /// </summary>
    public async Task<bool> TryUpdateFeedbackPointCountAsync(int newCount, IDialogService? dialogServiceOverride = null)
    {
        if (IsResettingToDefaults || newCount is < 0 or > MaxFeedbackPoints)
        {
            return false;
        }

        var resetGeneration = _settingsResetGeneration;
        var currentCount = (int)CountOfFeedbackPoints;
        if (newCount == currentCount)
        {
            return true;
        }

        if (newCount < currentCount)
        {
            var dialogService = dialogServiceOverride ?? _dialogService;
            var removedRange = currentCount == newCount + 1
                ? $"InPort {currentCount}"
                : $"InPorts {newCount + 1}–{currentCount}";
            var confirmed = await dialogService.ShowConfirmationAsync(
                "Reduce Feedback Points?",
                $"Lowering feedback points from {currentCount} to {newCount} updates the global InPort limit: active projects immediately delete saved lap counts and timing history for {removedRange}, and closed projects will prune those InPorts if reopened while the limit remains lowered. Continue?",
                confirmButtonText: "Delete & Update",
                cancelButtonText: "Cancel",
                isCancelDefault: true).ConfigureAwait(true);
            if (!confirmed
                || IsResettingToDefaults
                || resetGeneration != _settingsResetGeneration
                || (int)CountOfFeedbackPoints != currentCount)
            {
                return false;
            }
        }

        CountOfFeedbackPoints = newCount;
        return true;
    }

    #endregion

    #region Speech provider capabilities, Azure, cache and diagnostics

    /// <summary>Whether the selected provider honors the shared speech rate.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeechRateDescription))]
    public partial bool SupportsSpeechRate { get; private set; } = true;

    /// <summary>Whether the selected provider honors the shared speech volume.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeechVolumeDescription))]
    public partial bool SupportsSpeechVolume { get; private set; } = true;

    /// <summary>Helper description shown beneath the Speech Rate control.</summary>
    public string SpeechRateDescription => SupportsSpeechRate
        ? "Adjust speech speed (-10 = slowest, 0 = normal, 10 = fastest)"
        : "Not supported by the selected provider.";

    /// <summary>Helper description shown beneath the Speech Volume control.</summary>
    public string SpeechVolumeDescription => SupportsSpeechVolume
        ? "Adjust speech volume (0-100)"
        : "Not supported by the selected provider.";

    /// <summary>Whether the selected provider reports itself available.</summary>
    [ObservableProperty]
    public partial bool IsSelectedProviderAvailable { get; private set; } = true;

    /// <summary>Whether the selected provider reports itself unavailable.</summary>
    public bool IsSelectedProviderUnavailable => !IsSelectedProviderAvailable;

    /// <summary>Display-safe availability text of the selected provider.</summary>
    [ObservableProperty]
    public partial string SelectedProviderStatusMessage { get; private set; } = string.Empty;

    /// <summary>Voice names reported by the selected provider.</summary>
    public ObservableCollection<string> AvailableProviderVoices { get; } = [];

    /// <summary>Whether the selected provider reported at least one voice.</summary>
    public bool HasAvailableProviderVoices => AvailableProviderVoices.Count > 0;

    /// <summary>
    /// Reads the capabilities of the selected provider and applies them on the UI thread. A result for a provider
    /// that is no longer selected, or superseded by a newer request, is ignored.
    /// </summary>
    public async Task RefreshProviderCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        var requestVersion = Interlocked.Increment(ref _capabilityRequestVersion);
        var providerId = SelectedSpeechProviderId;
        // Without an await in between, the caller is still on its own (UI) thread and needs no dispatcher.
        if (_speechProviders.Count == 0)
        {
            ApplyCapabilities(requestVersion, providerId, null, string.Empty, true);
            return;
        }

        var provider = _speechProviders.FirstOrDefault(candidate => candidate.Id == providerId);
        if (provider is null)
        {
            ApplyCapabilities(requestVersion, providerId, null,
                "The selected provider is not registered; System Speech is used instead.", false);
            return;
        }

        SpeechCapabilities? capabilities;
        var failure = string.Empty;
        try
        {
            capabilities = await provider.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or NotSupportedException or Win32Exception or UnauthorizedAccessException or TimeoutException or HttpRequestException or OperationCanceledException)
        {
            LogProviderCapabilitiesFailed(_logger, ex);
            capabilities = null;
            failure = "The provider status could not be read.";
        }

        _uiDispatcher.InvokeOnUi(() => ApplyCapabilities(requestVersion, providerId, capabilities, failure, false));
    }

    private void RefreshProviderCapabilitiesInBackground() =>
        RefreshProviderCapabilitiesAsync().Observe(ex => LogProviderCapabilitiesFailed(_logger, ex));

    private void ApplyCapabilities(int requestVersion, string providerId, SpeechCapabilities? capabilities,
        string message, bool defaultsWithoutProviders)
    {
        if (requestVersion != Volatile.Read(ref _capabilityRequestVersion) || providerId != SelectedSpeechProviderId)
        {
            return;
        }

        AvailableProviderVoices.Clear();
        if (capabilities is null)
        {
            SupportsSpeechRate = defaultsWithoutProviders;
            SupportsSpeechVolume = defaultsWithoutProviders;
            IsSelectedProviderAvailable = defaultsWithoutProviders;
            SelectedProviderStatusMessage = message;
        }
        else
        {
            SupportsSpeechRate = capabilities.SupportsRate;
            SupportsSpeechVolume = capabilities.SupportsVolume;
            IsSelectedProviderAvailable = capabilities.IsAvailable;
            SelectedProviderStatusMessage = !string.IsNullOrWhiteSpace(capabilities.Reason)
                ? capabilities.Reason
                : capabilities.IsAvailable ? "Available." : "Unavailable.";
            foreach (var name in capabilities.Voices.Select(voice => voice.Name).Distinct(StringComparer.Ordinal))
            {
                AvailableProviderVoices.Add(name);
            }
        }

        OnPropertyChanged(nameof(HasAvailableProviderVoices));
        OnPropertyChanged(nameof(SelectedSystemSpeechVoiceOption));
        OnPropertyChanged(nameof(SelectedAzureVoiceOption));
        OnPropertyChanged(nameof(IsSelectedProviderUnavailable));
    }

    /// <summary>Gets or sets the Azure AI Speech resource region, for example germanywestcentral.</summary>
    public string AzureRegion
    {
        get => _settings.Speech.Azure.Region;
        set
        {
            if (SetProperty(_settings.Speech.Azure.Region, value?.Trim() ?? string.Empty,
                _settings.Speech.Azure, static (model, region) => model.Region = region))
            {
                PersistSettings();
                RefreshProviderCapabilitiesInBackground();
            }
        }
    }

    /// <summary>Gets or sets the Azure neural voice used when the shared voice is empty.</summary>
    public string AzureDefaultVoiceName
    {
        get => _settings.Speech.Azure.DefaultVoiceName;
        set
        {
            if (SetProperty(_settings.Speech.Azure.DefaultVoiceName, value ?? string.Empty,
                _settings.Speech.Azure, static (model, voice) => model.DefaultVoiceName = voice))
            {
                OnPropertyChanged(nameof(SelectedAzureVoiceOption));
                PersistSettings();
            }
        }
    }

    /// <summary>Suggested Azure voice matching <see cref="AzureDefaultVoiceName"/>, if present in <see cref="AvailableProviderVoices"/>.</summary>
    public string? SelectedAzureVoiceOption
    {
        get => AvailableProviderVoices.FirstOrDefault(voice =>
            string.Equals(voice, AzureDefaultVoiceName, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                AzureDefaultVoiceName = value;
            }
        }
    }

    /// <summary>Whether an Azure subscription key is stored in the credential store.</summary>
    [ObservableProperty]
    public partial bool HasAzureApiKey { get; private set; }

    /// <summary>Display-safe status of the stored Azure key; never contains the key.</summary>
    [ObservableProperty]
    public partial string AzureApiKeyStatus { get; private set; } = string.Empty;

    /// <summary>
    /// Stores the Azure subscription key in the credential store. The key never reaches the settings file or the log.
    /// </summary>
    /// <returns>True when a key is stored afterwards.</returns>
    public bool SaveAzureApiKey(string? apiKey)
    {
        var key = apiKey?.Trim() ?? string.Empty;
        if (key.Length == 0)
        {
            AzureApiKeyStatus = "Enter an API key to save.";
            return false;
        }

        try
        {
            _credentialStore.SetSecret(AzureProviderId, key);
        }
        catch (ArgumentException ex)
        {
            LogAzureKeyStorageFailed(_logger, ex.GetType().Name);
            AzureApiKeyStatus = "The API key is too long to be stored.";
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            LogAzureKeyStorageFailed(_logger, ex.GetType().Name);
            AzureApiKeyStatus = "The API key could not be saved to the Windows Credential Manager.";
            return false;
        }

        RefreshAzureApiKeyState();
        RefreshProviderCapabilitiesInBackground();
        return HasAzureApiKey;
    }

    [RelayCommand]
    private void ClearAzureApiKey()
    {
        try
        {
            _credentialStore.DeleteSecret(AzureProviderId);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            LogAzureKeyStorageFailed(_logger, ex.GetType().Name);
            AzureApiKeyStatus = "The API key could not be removed from the Windows Credential Manager.";
            return;
        }

        RefreshAzureApiKeyState();
        RefreshProviderCapabilitiesInBackground();
    }

    private void RefreshAzureApiKeyState()
    {
        try
        {
            HasAzureApiKey = !string.IsNullOrEmpty(_credentialStore.GetSecret(AzureProviderId));
            AzureApiKeyStatus = HasAzureApiKey
                ? "An API key is stored in the Windows Credential Manager."
                : "No API key is stored.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            LogAzureKeyStorageFailed(_logger, ex.GetType().Name);
            HasAzureApiKey = false;
            AzureApiKeyStatus = "The Windows Credential Manager is unavailable.";
        }
    }

    /// <summary>Gets or sets the retained speech audio limit in MiB; zero disables the cache.</summary>
    public double SpeechCacheSizeLimitMegabytes
    {
        get => _settings.Speech.CacheSizeLimitMegabytes;
        set
        {
            // A cleared NumberBox reports NaN; keep the stored limit instead of disabling the cache.
            if (!double.IsFinite(value) || value < 0)
            {
                OnPropertyChanged();
                return;
            }

            var megabytes = (int)Math.Min(value, int.MaxValue);
            if (_settings.Speech.CacheSizeLimitMegabytes != megabytes)
            {
                _settings.Speech.CacheSizeLimitMegabytes = megabytes;
                OnPropertyChanged();
                PersistSettings();
            }
        }
    }

    /// <summary>Formatted size of the retained speech audio.</summary>
    [ObservableProperty]
    public partial string SpeechCacheSizeDisplay { get; private set; } = "Not measured yet";

    [RelayCommand]
    private async Task RefreshSpeechCacheSizeAsync()
    {
        if (_speechOutput is not SpeechOutput output)
        {
            _uiDispatcher.InvokeOnUi(() => SpeechCacheSizeDisplay = "Cache not available");
            return;
        }

        try
        {
            var size = await output.GetCacheSizeAsync().ConfigureAwait(false);
            _uiDispatcher.InvokeOnUi(() =>
            {
                SpeechCacheSizeDisplay = FormatByteSize(size);
                PendingSpeechSynthesisCount = output.PendingSynthesisCount;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            LogSpeechCacheFailed(_logger, ex);
            _uiDispatcher.InvokeOnUi(() => SpeechCacheSizeDisplay = "Cache size unavailable");
        }
    }

    [RelayCommand]
    private async Task ClearSpeechCacheAsync()
    {
        if (_speechOutput is not SpeechOutput output)
        {
            _uiDispatcher.InvokeOnUi(() => SpeechCacheSizeDisplay = "Cache not available");
            return;
        }

        try
        {
            await output.ClearCacheAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            LogSpeechCacheFailed(_logger, ex);
            _uiDispatcher.InvokeOnUi(() => SpeechCacheSizeDisplay = "Cache could not be cleared");
            return;
        }

        await RefreshSpeechCacheSizeAsync().ConfigureAwait(false);
    }

    private static string FormatByteSize(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):F1} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F2} GB")
    };

    /// <summary>Most recent fallback, skipped announcement or other speech diagnostic; empty when none occurred.</summary>
    [ObservableProperty]
    public partial string LastSpeechDiagnosticMessage { get; private set; } = string.Empty;

    /// <summary>Whether a speech diagnostic has been recorded.</summary>
    [ObservableProperty]
    public partial bool HasSpeechDiagnostic { get; private set; }

    /// <summary>Number of announcements waiting for deferred synthesis.</summary>
    [ObservableProperty]
    public partial int PendingSpeechSynthesisCount { get; private set; }

    private void OnSpeechDiagnosticRecorded(object? sender, SpeechDiagnosticEventArgs e)
    {
        var pending = (sender as SpeechOutput)?.PendingSynthesisCount ?? 0;
        _uiDispatcher.InvokeOnUi(() => ApplySpeechDiagnostic(e.Diagnostic, pending));
    }

    private void ApplySpeechDiagnostic(SpeechDiagnostic? diagnostic, int pendingCount)
    {
        PendingSpeechSynthesisCount = pendingCount;
        if (diagnostic is null)
        {
            return;
        }

        var label = diagnostic.Kind switch
        {
            SpeechDiagnosticKind.FallbackUsed => "Fallback used",
            SpeechDiagnosticKind.AnnouncementSkipped => "Announcement skipped",
            SpeechDiagnosticKind.UnknownProvider => "Unknown provider",
            SpeechDiagnosticKind.CacheUnavailable => "Cache unavailable",
            _ => "Speech diagnostic"
        };
        LastSpeechDiagnosticMessage =
            $"{diagnostic.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {label}: {diagnostic.Message}";
        HasSpeechDiagnostic = true;
    }

    #endregion

    #region Feature Toggle Items (dynamisch aus NavigationRegistration)

    /// <summary>
    /// Collection of feature toggle entries for the dynamic Settings UI.
    /// Populated from IFeatureTogglePageProvider.
    /// </summary>
    public ObservableCollection<FeatureToggleItemViewModel> FeatureToggleItems { get; } = [];

    /// <summary>
    /// Initializes FeatureToggleItems from the provider. Called by the constructor.
    /// </summary>
    internal void InitializeFeatureToggleItems()
    {
        FeatureToggleRegistry.Normalize(_settings.FeatureToggles);
        FeatureToggleItems.Clear();
        foreach (var info in _featureTogglePageProvider.GetToggleablePages())
        {
            if (!FeatureToggleRegistry.IsToggleable(info.FeatureToggleKey))
            {
                continue;
            }

            var initial = GetFeatureToggleValue(info.FeatureToggleKey);
            var item = new FeatureToggleItemViewModel(info, initial);
            item.OnIsCheckedChangedCallback = OnFeatureToggleItemChanged;
            FeatureToggleItems.Add(item);
        }
    }

    private void OnFeatureToggleItemChanged(string key, bool value)
    {
        SetFeatureToggleValue(key, value);
    }

    /// <summary>
    /// Reads the feature toggle value from <see cref="FeatureToggleRegistry"/> (no reflection).
    /// </summary>
    internal bool GetFeatureToggleValue(string key)
    {
        if (FeatureToggleRegistry.TryGetPageAvailability(_settings.FeatureToggles, key, out var v))
            return v;
        return true;
    }

    /// <summary>
    /// Writes the feature toggle value via <see cref="FeatureToggleRegistry"/> and saves.
    /// </summary>
    internal void SetFeatureToggleValue(string key, bool value)
    {
        if (!FeatureToggleRegistry.IsToggleable(key))
            return;
        if (!FeatureToggleRegistry.TryGetPageAvailability(_settings.FeatureToggles, key, out var previous))
            return;
        if (previous == value)
            return;

        if (!FeatureToggleRegistry.TrySetPageAvailability(_settings.FeatureToggles, key, value))
            return;

        PersistSettings();
        FeatureTogglesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Updates all FeatureToggleItems after a reset (e.g. Reset to Defaults).
    /// </summary>
    internal void RefreshFeatureToggleItems()
    {
        foreach (var item in FeatureToggleItems)
        {
            item.SetChecked(GetFeatureToggleValue(item.FeatureToggleKey));
        }
    }

    private bool[] CaptureToggleablePageAvailabilities() =>
        FeatureToggleRegistry.ToggleablePageKeys
            .Select(GetFeatureToggleValue)
            .ToArray();

    #endregion

    #region Signal Box / Viessmann Multiplex Signals (binding for Settings page)

    /// <summary>Invert polarity for address 1 (e.g. 201).</summary>
    public bool InvertPolarityOffset0Setting { get => _settings.SignalBox.InvertPolarityOffset0; set => SetSignalBoxInvert(0, value); }

    /// <summary>Invert polarity for address 2 (e.g. 202).</summary>
    public bool InvertPolarityOffset1Setting { get => _settings.SignalBox.InvertPolarityOffset1; set => SetSignalBoxInvert(1, value); }

    /// <summary>Invert polarity for address 3 (e.g. 203).</summary>
    public bool InvertPolarityOffset2Setting { get => _settings.SignalBox.InvertPolarityOffset2; set => SetSignalBoxInvert(2, value); }

    /// <summary>Invert polarity for address 4 (e.g. 204).</summary>
    public bool InvertPolarityOffset3Setting { get => _settings.SignalBox.InvertPolarityOffset3; set => SetSignalBoxInvert(3, value); }

    #endregion

    #region Signal Box / Viessmann Multiplex-Signale

    private void SetSignalBoxInvert(int offset, bool value)
    {
        var sb = _settings.SignalBox;
        bool changed;
        string? propertyName;
        switch (offset)
        {
            case 0:
                changed = sb.InvertPolarityOffset0 != value;
                if (changed) sb.InvertPolarityOffset0 = value;
                propertyName = nameof(InvertPolarityOffset0Setting);
                break;
            case 1:
                changed = sb.InvertPolarityOffset1 != value;
                if (changed) sb.InvertPolarityOffset1 = value;
                propertyName = nameof(InvertPolarityOffset1Setting);
                break;
            case 2:
                changed = sb.InvertPolarityOffset2 != value;
                if (changed) sb.InvertPolarityOffset2 = value;
                propertyName = nameof(InvertPolarityOffset2Setting);
                break;
            case 3:
                changed = sb.InvertPolarityOffset3 != value;
                if (changed) sb.InvertPolarityOffset3 = value;
                propertyName = nameof(InvertPolarityOffset3Setting);
                break;
            default:
                changed = false;
                propertyName = null;
                break;
        }
        if (changed)
        {
            OnPropertyChanged(propertyName);
            PersistSettings();
        }
    }

    #endregion

    #region Settings Commands
    [RelayCommand]
    private async Task ResetToDefaultsAsync()
    {
        _settingsResetGeneration++;
        IsResettingToDefaults = true;
        SettingsResetting?.Invoke(this, EventArgs.Empty);
        try
        {
            ShowErrorMessage = false;
            var availabilityBeforeReset = CaptureToggleablePageAvailabilities();
            var feedbackPointCountBeforeReset = _settings.Counter.CountOfFeedbackPoints;
            await _settingsService.ResetToDefaultsAsync().ConfigureAwait(true);
            IsResettingToDefaults = false;

            // Notify all settings properties changed
            OnPropertyChanged(nameof(DisplayIpAddress));
            OnPropertyChanged(nameof(DisplayPort));
            OnPropertyChanged(nameof(Z21AutoConnectRetryInterval));
            OnPropertyChanged(nameof(Z21SystemStatePollingInterval));
            NotifyZ21SimulatorSettingChanged();
            OnPropertyChanged(nameof(PiperExecutablePath));
            OnPropertyChanged(nameof(PiperModelPath));
            OnPropertyChanged(nameof(PiperConfigPath));
            OnPropertyChanged(nameof(SpeechRate));
            OnPropertyChanged(nameof(SpeechVolume));
            OnPropertyChanged(nameof(VoiceName));
            RefreshPiperVoiceOptions();
            OnPropertyChanged(nameof(SelectedPiperLanguage));
            OnPropertyChanged(nameof(SelectedPiperVoiceName));
            OnPropertyChanged(nameof(SelectedSpeechProviderId));
            OnPropertyChanged(nameof(SelectedSpeechProviderName));
            OnPropertyChanged(nameof(IsSystemSpeechProviderSelected));
            OnPropertyChanged(nameof(SystemSpeechDefaultVoiceName));
            OnPropertyChanged(nameof(IsPiperSpeechProviderSelected));
            OnPropertyChanged(nameof(IsAzureSpeechProviderSelected));
            OnPropertyChanged(nameof(SelectedFallbackProviderId));
            OnPropertyChanged(nameof(AzureRegion));
            OnPropertyChanged(nameof(AzureDefaultVoiceName));
            OnPropertyChanged(nameof(SpeechCacheSizeLimitMegabytes));
            RefreshProviderCapabilitiesInBackground();
            OnPropertyChanged(nameof(AutoLoadLastSolution));
            OnPropertyChanged(nameof(AutoStartWebApp));
            OnPropertyChanged(nameof(RestApiPort));
            OnPropertyChanged(nameof(HealthCheckEnabled));
            OnPropertyChanged(nameof(HealthCheckIntervalSeconds));
            SettingsResetToDefaults?.Invoke(this, EventArgs.Empty);
            OnPropertyChanged(nameof(CountOfFeedbackPoints));
            if (_settings.Counter.CountOfFeedbackPoints != feedbackPointCountBeforeReset)
            {
                FeedbackPointCountChanged?.Invoke(this, EventArgs.Empty);
            }

            FeatureToggleRegistry.Normalize(_settings.FeatureToggles);
            RefreshFeatureToggleItems();
            if (!availabilityBeforeReset.SequenceEqual(CaptureToggleablePageAvailabilities()))
            {
                FeatureTogglesChanged?.Invoke(this, EventArgs.Empty);
            }

            ShowSuccessMessage = true;
            await Task.Delay(3000).ConfigureAwait(true);
            ShowSuccessMessage = false;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            ShowErrorMessage = true;
        }
        finally
        {
            IsResettingToDefaults = false;
        }
    }

    /// <summary>
    /// Command to select a speech provider from the UI.
    /// </summary>
    public IRelayCommand<string> SelectSpeechProviderCommand =>
        field ??= new RelayCommand<string>(engine => SelectedSpeechProviderId = engine ?? string.Empty);

    [RelayCommand]
    private async Task TestSpeechAsync()
    {
        try
        {
            // FIX: Reset error state on UI thread
            _uiDispatcher.InvokeOnUi(() =>
            {
                ShowErrorMessage = false;
                ErrorMessage = string.Empty;
            });

            // Use custom test message from settings (user can modify in UI)
            var result = await _speechOutput.SpeakAsync(SpeechTestMessage).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                LogSpeechTestUnsuccessful(_logger, result.Reason);
                ShowSpeechTestError(result.Reason);
                return;
            }

            _uiDispatcher.InvokeOnUi(() =>
            {
                ShowSuccessMessage = true;
                ShowErrorMessage = false;
            });
        }
        catch (Exception ex)
        {
            LogSpeechTestFailed(_logger, ex);
            ShowSpeechTestError(ex.Message);
        }
    }

    private void ShowSpeechTestError(string message) =>
        _uiDispatcher.InvokeOnUi(() =>
        {
            ErrorMessage = message;
            ShowErrorMessage = true;
        });

    #endregion
}

/// <summary>
/// A locally installed Piper voice model.
/// </summary>
public sealed record PiperVoiceOption(string Name, string Language, string ModelPath, string ConfigPath)
{
    /// <inheritdoc />
    public override string ToString()
    {
        return Name;
    }
}

/// <summary>A local provider choice with a stable persisted ID and a readable label.</summary>
public sealed record SpeechProviderOption(string Id, string DisplayName);
