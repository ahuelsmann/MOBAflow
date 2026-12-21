// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using SharedUI.Configuration;
using Common.Extension;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Moba.MOBAflow.Converter;
using Moba.SharedUI.Desktop.ViewModel;
using Service;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

public sealed partial class MainWindow
{
    #region Fields
    public MainWindowViewModel ViewModel { get; }

    internal event EventHandler? ShutdownRequested;

    private readonly NavigationService _navigationService;
    // Host services behind the window: status polling, health checks, runtime observers and their shutdown.
    private readonly MainWindowLifecycleService _lifecycle;
    private readonly List<PageMetadata> _pages;
    private readonly MainWindowNavigationBootstrapper _navigationBootstrapper;
    private readonly ILogger<MainWindow> _logger;
    private bool _isClosing;
    private bool _deferredUiStartupStarted;

    // NEU: Window Activation Service für InputActivationListener
    private readonly WindowActivationService _windowActivationService;
    // ThemeSettings replaces AccessibilitySettings.HighContrastChanged, which throws 0x80070490 in WinUI 3 desktop windows.
    private ThemeSettings? _themeSettings;

    private const double Z21TrackPowerIconOpacityConnected = 1.0;
    private const double Z21TrackPowerIconOpacityDisconnected = 0.4;

    /// <summary>
    /// Application version string for display in TitleBar.
    /// </summary>
    public string AppVersion { get; } = GetAppVersion();
    #endregion

    private static string GetAppVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            // Nur den SemVer-Teil ohne Build-Metadaten anzeigen
            var semVer = infoVersion.Split('+')[0];
            return $"v{semVer}";
        }

        var version = assembly.GetName().Version;
        return version is not null ? $"v{version.Major}.{version.Minor}.{version.Build}" : "v0.0.0";
    }

    internal MainWindow(
        MainWindowViewModel viewModel,
        MainWindowLifecycleService lifecycle,
        NavigationService navigationService,
        WinUiWindowContext windowContext,
        List<PageMetadata> pages,
        UiSettings appSettings,
        ILogger<WindowActivationService> windowActivationLogger,
        ILogger<MainWindow> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        try
        {
            var timer = Stopwatch.StartNew();
            ViewModel = viewModel;
            _lifecycle = lifecycle;
            _navigationService = navigationService;
            _pages = pages;
            var navigationItemFactory = new NavigationItemFactory(appSettings);
            _navigationBootstrapper = new MainWindowNavigationBootstrapper(
                _navigationService,
                _pages,
                navigationItemFactory,
                appSettings);

            InitializeComponent();
            _logger.LogInformation("[Startup] MainWindow XAML initialized in {ElapsedMs}ms", timer.ElapsedMilliseconds);

            // NEU: Window Activation Service initialisieren
            _windowActivationService = new WindowActivationService(AppWindow, windowActivationLogger);
            SubscribeWindowActivationEvents();

            ConfigureWindowChrome();
            ConfigureWindowIconAndSizing();
            windowContext.Initialize(AppWindow.Id, Content.XamlRoot);
            ApplyTheme(ViewModel.SettingsPage.IsDarkMode);
            ApplyOperatingStateBadgeThemeBrushes();
            ApplyZ21TrackPowerIconConnectedState();
            SubscribeWindowEvents();
            InitializeHistoryShortcuts();
            _logger.LogInformation("[Startup] MainWindow constructor completed in {ElapsedMs}ms", timer.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "MainWindow constructor failed");
            throw;
        }
    }

    public void ScheduleDeferredUiStartup()
    {
        if (_deferredUiStartupStarted)
        {
            return;
        }

        _deferredUiStartupStarted = true;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RunDeferredUiStartup))
        {
            RunDeferredUiStartup();
        }
    }

    private void RunDeferredUiStartup()
    {
        var timer = Stopwatch.StartNew();
        InitializeNavigation();
        _lifecycle.StartStatusPolling();
        _logger.LogInformation("[Startup] Deferred MainWindow UI startup completed in {ElapsedMs}ms", timer.ElapsedMilliseconds);
    }

    private void ConfigureWindowChrome()
    {
        // Set DataContext for Binding (needed for NavigationView.MenuItems which don't support x:Bind)
        RootGrid.DataContext = this;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Windows App SDK 2.0 TitleBar-Erweiterungen
        ConfigureTitleBarOptions();
    }

    private void ConfigureTitleBarOptions()
    {
        var titleBar = AppWindow.TitleBar;

        titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        // Icon mit System-Menü anzeigen
        titleBar.IconShowOptions = IconShowOptions.ShowIconAndSystemMenu;

        // Hintergrundfarbe auf transparent für Mica-Effekt
        titleBar.BackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.InactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
    }

    private void ConfigureWindowIconAndSizing()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "mobaflow-icon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        var appWindow = AppWindow;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1024;
            presenter.PreferredMinimumHeight = 768;
            presenter.Maximize();
        }
    }

    private void InitializeNavigation()
    {
        BuildNavigationFromRegistry();
        InitializeNavigationAsync().Observe(ex => _logger.LogWarning(ex, "Initialize navigation failed"));
        MainNavigation.SelectedItem = MainNavigation.MenuItems.FirstOrDefault();
    }

    /// <summary>
    /// Updates track-power status icon opacity: full when Z21 is connected, dimmed when not.
    /// </summary>
    private void ApplyZ21TrackPowerIconConnectedState()
    {
        if (_isClosing)
        {
            return;
        }

        Z21StatusIcon.Opacity = ViewModel.IsConnected
            ? Z21TrackPowerIconOpacityConnected
            : Z21TrackPowerIconOpacityDisconnected;
    }

    private void SubscribeWindowEvents()
    {
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.SettingsPage.PropertyChanged += SettingsPage_PropertyChanged;
        ViewModel.SettingsPage.FeatureTogglesChanged += SettingsPage_FeatureTogglesChanged;
        _navigationService.Navigated += OnNavigationServiceNavigated;
        RootGrid.ActualThemeChanged += OnRootGridActualThemeChanged;

        if (AppWindow is not null)
        {
            AppWindow.Closing += OnAppWindowClosing;
            _themeSettings = ThemeSettings.CreateForWindowId(AppWindow.Id);
            _themeSettings.Changed += OnThemeSettingsChanged;
        }
    }

    private void SubscribeWindowActivationEvents()
    {
        _windowActivationService.ActivationStateChanged += OnActivationStateChanged;
    }

    private void OnActivationStateChanged(object? sender, InputActivationStateChangedEventArgs e)
    {
        if (e.NewState == InputActivationState.Activated)
        {
            ViewModel.RefreshZ21StatusCommand.Execute(null);
            _lifecycle.ResumeStatusPolling();
        }
        else if (e.NewState == InputActivationState.Deactivated)
        {
            _lifecycle.PauseStatusPolling();
        }
    }

    /// <summary>
    /// Builds navigation items dynamically from discovered pages.
    /// Groups pages by Category with separators between groups.
    /// </summary>
    private void BuildNavigationFromRegistry()
    {
        _navigationBootstrapper.BuildMenu(MainNavigation);
    }

    /// <summary>
    /// Initializes navigation asynchronously and navigates to Overview page.
    /// </summary>
    private async Task InitializeNavigationAsync()
    {
        await _navigationBootstrapper.InitializeAsync(
            ContentFrame,
            pageTag => ViewModel.UpdateActivePhotoAssignmentPageTag(pageTag));
    }

    #region Event Handlers
    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsConnected))
        {
            ApplyZ21TrackPowerIconConnectedState();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.OperatingStateText))
        {
            FrameworkElementAutomationPeer.FromElement(OperatingStateBadgeText)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.TrackPowerAccessibleName))
        {
            // Enqueue so x:Bind updates AutomationProperties.Name before Narrator reads the live region.
            if (DispatcherQueue is { } dispatcherQueue)
            {
                dispatcherQueue.TryEnqueue(RaiseTrackPowerLiveRegionChanged);
            }
            else
            {
                RaiseTrackPowerLiveRegionChanged();
            }
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.Z21SimulatorAnnouncement))
        {
            AnnounceZ21Simulator(ViewModel.Z21SimulatorAnnouncement);
        }
    }

    // #476: one polite notification when the simulated Z21 connects; no hidden element stays in the scan order.
    private void RaiseTrackPowerLiveRegionChanged()
    {
        if (_isClosing)
        {
            return;
        }

        TryGetAutomationPeer(TrackPowerBadgeText)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void AnnounceZ21Simulator(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || TryGetAutomationPeer(MainNavigation) is not { } peer)
        {
            return;
        }

        peer.RaiseNotificationEvent(
            AutomationNotificationKind.Other,
            AutomationNotificationProcessing.MostRecent,
            text,
            "Z21Simulator");
    }

    private void OnRootGridActualThemeChanged(FrameworkElement sender, object args)
    {
        _ = sender;
        _ = args;
        ApplyOperatingStateBadgeThemeBrushes();
    }

    private void OnThemeSettingsChanged(ThemeSettings sender, object args)
    {
        _ = sender;
        _ = args;
        if (_isClosing || DispatcherQueue is not { } dispatcherQueue)
        {
            return;
        }

        if (!dispatcherQueue.HasThreadAccess)
        {
            dispatcherQueue.TryEnqueue(ApplyOperatingStateBadgeThemeBrushes);
            return;
        }

        ApplyOperatingStateBadgeThemeBrushes();
    }

    private void ApplyOperatingStateBadgeThemeBrushes()
    {
        if (_isClosing)
        {
            return;
        }

        var state = ViewModel.OperatingState;
        OperatingStateBadge.Background = ResolveOperatingStateBadgeBackground(state);
        OperatingStateBadge.BorderBrush = ResolveOperatingStateBadgeBorder(state);
        var foreground = ResolveOperatingStateBadgeForeground(state);
        OperatingStateBadgeIcon.Foreground = foreground;
        OperatingStateBadgeText.Foreground = foreground;

        var trackPowerState = ViewModel.TrackPowerState;
        TrackPowerBadge.Background = ResolveTrackPowerBadgeBackground(trackPowerState);
        TrackPowerBadge.BorderBrush = ResolveTrackPowerBadgeBorder(trackPowerState);
        var trackPowerForeground = ResolveTrackPowerBadgeForeground(trackPowerState);
        TrackPowerBadgeIcon.Foreground = trackPowerForeground;
        TrackPowerBadgeText.Foreground = trackPowerForeground;

        SpeechHealthFontIcon.Foreground = ResolveSpeechHealthBrush(ViewModel.SystemStatus.SpeechHealthColor);
    }

    private void SettingsPage_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_isClosing && e.PropertyName == nameof(SharedUI.Desktop.ViewModel.SettingsPageViewModel.IsDarkMode))
        {
            ApplyTheme(ViewModel.SettingsPage.IsDarkMode);
        }
    }

    private void SettingsPage_FeatureTogglesChanged(object? sender, EventArgs e)
    {
        if (_isClosing || DispatcherQueue is not { } dispatcherQueue)
        {
            return;
        }

        if (!dispatcherQueue.HasThreadAccess)
        {
            dispatcherQueue.TryEnqueue(ApplyFeatureTogglesToNavigation);
            return;
        }

        ApplyFeatureTogglesToNavigation();
    }

    private void ApplyFeatureTogglesToNavigation()
    {
        if (_isClosing)
        {
            return;
        }

        _navigationBootstrapper.RefreshMenuVisibility();

        var fallbackTag = _navigationBootstrapper.GetFallbackPageTagIfCurrentDisabled();
        if (!string.IsNullOrEmpty(fallbackTag))
        {
            _navigationService.NavigateToAsync(fallbackTag)
                .Observe(ex => LogFallbackNavigationFailed(_logger, fallbackTag, ex));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fallback navigation to {PageTag} failed")]
    private static partial void LogFallbackNavigationFailed(ILogger logger, string pageTag, Exception exception);

    private void ApplyTheme(bool isDarkMode)
    {
        if (_isClosing)
        {
            return;
        }

        // Do not gate on XamlRoot: during the window constructor it is often still null.
        RootGrid.RequestedTheme = isDarkMode ? ElementTheme.Dark : ElementTheme.Light;

        // The system draws the caption buttons outside XAML; without a preferred theme their glyphs follow the
        // Windows app mode instead of the app toggle and stay white on the light title bar.
        AppWindow.TitleBar.PreferredTheme = isDarkMode ? TitleBarTheme.Dark : TitleBarTheme.Light;
    }

    internal async Task<bool> PrepareForShutdownAsync()
    {
        if (_isClosing)
        {
            return true;
        }

        if (!await _lifecycle.ConfirmShutdownAsync().ConfigureAwait(true))
        {
            return false;
        }

        _isClosing = true;
        UnsubscribeWindowEvents();
        await _lifecycle.StopAsync().ConfigureAwait(true);
        DetachWindowBindings();
        return true;
    }

    private void UnsubscribeWindowEvents()
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.SettingsPage.PropertyChanged -= SettingsPage_PropertyChanged;
        ViewModel.SettingsPage.FeatureTogglesChanged -= SettingsPage_FeatureTogglesChanged;
        _navigationService.Navigated -= OnNavigationServiceNavigated;
        RootGrid.ActualThemeChanged -= OnRootGridActualThemeChanged;
        if (_themeSettings is not null)
        {
            _themeSettings.Changed -= OnThemeSettingsChanged;
            _themeSettings = null;
        }

        if (AppWindow is not null)
        {
            AppWindow.Closing -= OnAppWindowClosing;
        }

        // NEU: Window Activation Service cleanup
        _windowActivationService?.Dispose();
    }

    private void OnNavigationServiceNavigated(object? sender, SharedUI.Desktop.Shell.NavigationEventArgs e)
    {
        _ = sender;
        ViewModel.UpdateActivePhotoAssignmentPageTag(e.PageTag);
        _navigationBootstrapper.TrySelectNavigationItem(MainNavigation, e.PageTag);
    }

    private void DetachWindowBindings()
    {
        Bindings?.StopTracking();

        if (RootGrid is not null)
        {
            RootGrid.DataContext = null;
        }
    }

    // Window does not derive from FrameworkElement, so x:Bind Converter={StaticResource ...} fails CS1503 on
    // SetConverterLookupRoot(this); function bindings forward RootGrid directly to the theme-aware converters.
    private Brush ResolveOperatingStateBadgeBackground(OperatingStateKind state) =>
        OperatingStateToBrushConverter.ResolveBrush("Background", state, RootGrid);

    private Brush ResolveOperatingStateBadgeBorder(OperatingStateKind state) =>
        OperatingStateToBrushConverter.ResolveBrush("Border", state, RootGrid);

    private Brush ResolveOperatingStateBadgeForeground(OperatingStateKind state) =>
        OperatingStateToBrushConverter.ResolveBrush("Foreground", state, RootGrid);

    private Brush ResolveTrackPowerBadgeBackground(TrackPowerStateKind state) =>
        TrackPowerToBrushConverter.ResolveBrush("Background", state, RootGrid);

    private Brush ResolveTrackPowerBadgeBorder(TrackPowerStateKind state) =>
        TrackPowerToBrushConverter.ResolveBrush("Border", state, RootGrid);

    private Brush ResolveTrackPowerBadgeForeground(TrackPowerStateKind state) =>
        TrackPowerToBrushConverter.ResolveBrush("Foreground", state, RootGrid);

    private Brush ResolveSpeechHealthBrush(string? resourceKey) =>
        ThemeResourceResolver.ResolveBrush(
            RootGrid,
            string.IsNullOrWhiteSpace(resourceKey) ? "SystemFillColorCautionBrush" : resourceKey,
            Microsoft.UI.Colors.Orange);

    internal static InfoBarSeverity ResolveOperatingStateSeverity(OperatingStateKind state) =>
        OperatingStateToInfoBarSeverityConverter.ResolveSeverity(state);

    private void NavigationView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        _ = sender; // Suppress unused parameter warning
        HandleNavigationViewItemInvokedAsync(args).Observe(ex => _logger.LogWarning(ex, "Navigation item invoke failed"));
    }

    private async Task HandleNavigationViewItemInvokedAsync(NavigationViewItemInvokedEventArgs args)
    {
        try
        {
            if (args.InvokedItemContainer?.Tag is string tag)
            {
                await _navigationService.NavigateToPageAsync(tag);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Navigation item invoke failed");
        }
    }

    private void TrackPower_Toggled(object sender, RoutedEventArgs e)
    {
        _ = e; // Suppress unused parameter warning
        // The shell decides whether the position is an operator request or only the runtime synchronization.
        if (sender is ToggleSwitch toggleSwitch)
        {
            ViewModel.ApplyTrackPowerSwitchCommand.Execute(toggleSwitch.IsOn);
        }
    }

    private void ThemeToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ApplyTheme(ViewModel.SettingsPage.IsDarkMode);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        _ = sender;
        args.Cancel = true;
        RequestShutdown();
    }

    private void RequestShutdown()
    {
        ShutdownRequested?.Invoke(this, EventArgs.Empty);
    }
    #endregion

    #region Undo/Redo
    private void InitializeHistoryShortcuts()
    {
        ViewModel.HistoryAnnouncementRaised += OnHistoryAnnouncementRaised;

        // A committed text edit is one history step: focus entering or leaving a text input, and Enter, seal it.
        FocusManager.GotFocus += OnFocusManagerGotFocus;
        FocusManager.LostFocus += OnFocusManagerLostFocus;
        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), true);
        Closed += OnHistoryWindowClosed;
    }

    private void OnHistoryWindowClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnHistoryWindowClosed;
        ViewModel.HistoryAnnouncementRaised -= OnHistoryAnnouncementRaised;
        FocusManager.GotFocus -= OnFocusManagerGotFocus;
        FocusManager.LostFocus -= OnFocusManagerLostFocus;
    }

    // Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z sit on RootGrid (not invokable). Handled is false only when a focused text input keeps
    // the key for its own text undo; every other key press is owned by the shell, even when there is nothing to undo.
    private void OnUndoAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) =>
        args.Handled = ViewModel.TryHandleHistoryShortcut(HistoryShortcut.Undo, GetFocusedElement(), DialogService.IsContentDialogOpen(Content?.XamlRoot));

    private void OnRedoAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) =>
        args.Handled = ViewModel.TryHandleHistoryShortcut(HistoryShortcut.Redo, GetFocusedElement(), DialogService.IsContentDialogOpen(Content?.XamlRoot));

    private void OnFocusManagerGotFocus(object? sender, FocusManagerGotFocusEventArgs e) =>
        ViewModel.NotifyFocusChanged(null, e.NewFocusedElement);

    private void OnFocusManagerLostFocus(object? sender, FocusManagerLostFocusEventArgs e) =>
        ViewModel.NotifyFocusChanged(e.OldFocusedElement, null);

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            ViewModel.NotifyTextInputCommitted(GetFocusedElement());
        }
    }

    private object? GetFocusedElement() =>
        Content?.XamlRoot is { } root ? FocusManager.GetFocusedElement(root) : null;

    // Narrator reads an ActionCompleted notification once; the InfoBar covers skipped and failed steps.
    private void OnHistoryAnnouncementRaised(object? sender, HistoryAnnouncementEventArgs e)
    {
        if (_isClosing || string.IsNullOrWhiteSpace(e.Text))
        {
            return;
        }

        // WinUI 3 Grid (RootGrid) has no AutomationPeer and returns null from CreatePeerForElement;
        // MainNavigation (NavigationView) exposes a valid peer, and null-guarding prevents NRE when unloaded.
        if (TryGetAutomationPeer(MainNavigation) is { } peer)
        {
            peer.RaiseNotificationEvent(
                AutomationNotificationKind.ActionCompleted,
                AutomationNotificationProcessing.ImportantMostRecent,
                e.Text,
                "SolutionHistory");
        }
    }

    private static AutomationPeer? TryGetAutomationPeer(UIElement element)
    {
        if (FrameworkElementAutomationPeer.FromElement(element) is { } existing)
        {
            return existing;
        }

        // WinUI 3 CsWinRT metadata marks CreatePeerForElement non-nullable even though it can return null at runtime.
        object? created = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        return created as AutomationPeer;
    }
    #endregion
}
