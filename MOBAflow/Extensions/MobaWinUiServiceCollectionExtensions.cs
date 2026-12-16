// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.MOBAflow.Extensions;

using Backend.Data;
using Backend.Discovery;
using Backend.Interface;
using Backend.Network;
using Backend.Service;
using Backend.Service.AutomationTestbench;
using Backend.Service.ProjectRuntimes;
using Backend.Service.TrackPlan;
using Backend.Simulation;
using Common.Configuration;
using Common.Discovery;
using Common.Events;
using Common.Multiplex;
using MOBAdisplay.Rendering;
using MOBAdisplay.Runtime;
using MOBAdisplay.Transport;
using Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moba.Backend;
using Serilog;
using Service;
using SharedUI.Configuration;
using SharedUI.Extensions;
using SharedUI.Interface;
using SharedUI.Service;
using SharedUI.Desktop.Service;
using SharedUI.Desktop.Shell;
using SharedUI.TrainControl;
using SharedUI.Desktop.ViewModel;
using SharedUI.ViewModel;
using Sound;
using Speech.Azure;
using Speech.Base;
using Speech.Piper;
using Speech.SystemSpeech;
using System.Net.Http;
using TrackLibrary.Base;
using TrackLibrary.PikoA;
using TrackPlan.Editor;
using View;

/// <summary>
/// Dependency injection registrations for the MOBAflow WinUI host.
/// </summary>
public static class MobaWinUiServiceCollectionExtensions
{
    /// <summary>
    /// Registers configuration, the settings root (as <see cref="UiSettings"/> and <see cref="AppSettings"/>), and Serilog logging.
    /// </summary>
    public static IServiceCollection AddMobaWinUiConfiguration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(configuration);
        services.Configure<UiSettings>(configuration);
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<UiSettings>>().Value);
        services.AddSingleton<AppSettings>(sp => sp.GetRequiredService<UiSettings>());
        services.AddLogging(loggingBuilder => loggingBuilder.AddSerilog(Log.Logger, dispose: true));

        return services;
    }

    /// <summary>
    /// Registers UI dispatcher, EventBus, navigation pages, and feature toggle provider.
    /// </summary>
    public static IServiceCollection AddMobaWinUiPlatformServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // SharedUI's AddUiDispatcher() only registers the synchronous fallback dispatcher.
        // Register the WinUI dispatcher explicitly.
        services.AddSingleton<IUiDispatcher, UiDispatcher>();
        services.AddEventBusWithUiDispatch();

        var corePages = NavigationRegistration.RegisterPages(services);
        services.AddSingleton(corePages);

        services.AddSingleton<IFeatureTogglePageProvider>(sp =>
            new FeatureTogglePageProvider(
                sp.GetRequiredService<List<PageMetadata>>(),
                sp.GetRequiredService<UiSettings>()));

        return services;
    }

    private static readonly HttpClient AzureSpeechHttpClient = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(3),
        AllowAutoRedirect = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    /// <summary>
    /// Registers local and cloud synthesis providers, the shared speech output and the sound-effect player.
    /// </summary>
    public static IServiceCollection AddMobaWinUiSpeechServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ISpeechCredentialStore>(_ => new WindowsSpeechCredentialStore());
        services.AddSingleton<IPiperProcessRunner, PiperProcessRunner>();
        services.AddSingleton<ISpeechProvider, PiperSpeechProvider>();
        services.AddSingleton<ISpeechProvider>(sp => new SystemSpeechProvider(
            sp.GetRequiredService<AppSettings>(),
            SystemSpeechProvider.ReadWindowsDefaultVoice));
        services.AddSingleton<ISpeechProvider>(sp => new AzureSpeechProvider(
            sp.GetRequiredService<AppSettings>(),
            sp.GetRequiredService<ISpeechCredentialStore>(),
            AzureSpeechHttpClient,
            sp.GetRequiredService<ILogger<AzureSpeechProvider>>()));
        services.AddSingleton<IWavePlayer>(sp => new CancellableWavePlayer(
            CancellableWavePlayer.CreateNativeSession,
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAudioCache>(sp =>
        {
            var settings = sp.GetRequiredService<AppSettings>();
            return new AudioCache(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MOBAflow", "SpeechCache"),
                () => settings.Speech.CacheSizeLimitMegabytes * 1024L * 1024,
                sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton(sp => new SpeechOutput(
            sp.GetRequiredService<AppSettings>(),
            sp.GetServices<ISpeechProvider>(),
            sp.GetRequiredService<IWavePlayer>(),
            sp.GetRequiredService<ILogger<SpeechOutput>>(),
            sp.GetRequiredService<IAudioCache>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISpeechOutput>(sp => sp.GetRequiredService<SpeechOutput>());
        // Workflow actions play sound effects next to announcements; both outputs belong to the action context.
        services.AddSingleton<ISoundPlayer, WindowsSoundPlayer>();

        return services;
    }

    /// <summary>
    /// Registers shared backend services and announcement pipeline.
    /// </summary>
    public static IServiceCollection AddMobaWinUiBackendServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<Solution>();
        services.AddMobaWinUiProjectRuntimes();
        services.AddMobaBackendServices();
        services.AddSingleton<AutomationScenarioValidator>();
        services.AddSingleton(sp => new AutomationTestbenchService(
            sp.GetRequiredService<AutomationScenarioValidator>()));
        services.AddSingleton(sp => new AnnouncementService(
            sp.GetRequiredService<ISpeechOutput>(),
            sp.GetRequiredService<ILogger<AnnouncementService>>()));

        return services;
    }

    /// <summary>
    /// Registers one runtime per project. Each runtime borrows the connection of its project's Z21 and publishes
    /// to its own event bus; the bus of the selected project also forwards to the application bus. Pages and host
    /// services use the selected project's runtime and interlocking. Registered before the backend services so
    /// these registrations replace the single-runtime defaults.
    /// </summary>
    private static void AddMobaWinUiProjectRuntimes(this IServiceCollection services)
    {
        services.AddMobaWinUiZ21Transports();
        services.AddSingleton(sp =>
        {
            var loggers = sp.GetRequiredService<ILoggerFactory>();
            var applicationBus = sp.GetRequiredService<IEventBus>();
            var dispatcher = sp.GetRequiredService<IUiDispatcher>();
            // Created before the connections, so the container disposes the log file after them.
            sp.GetRequiredService<SimulatedZ21LogFile>();
            // Only application delivery waits for the UI thread; project runtimes handle feedback independently.
            // Check selection on delivery so queued events of a deselected project never reach the UI.
            return new Z21ConnectionRegistry(
                () => new ForwardingEventBus(
                    new EventBus(loggers.CreateLogger<EventBus>()),
                    applicationBus,
                    dispatcher.InvokeOnUiLowPriority),
                bus => new Z21(
                    CreateZ21Transport(sp, bus),
                    bus,
                    loggers.CreateLogger<Z21>(),
                    new Z21Monitor(loggers.CreateLogger<Z21Monitor>())));
        });
        services.AddSingleton(sp => new ProjectRuntimeServices
        {
            Settings = sp.GetRequiredService<AppSettings>(),
            ActionExecutor = sp.GetRequiredService<IActionExecutor>(),
            WorkflowDependencies = sp.GetRequiredService<WorkflowServiceDependencies>(),
            SharedExecutionContext = sp.GetRequiredService<ActionExecutionContext>(),
            StopTransitionService = sp.GetRequiredService<IJourneyStopTransitionService>(),
            RuntimeStateStore = sp.GetRequiredService<IJourneyRuntimeStateStore>(),
            TimeProvider = sp.GetRequiredService<TimeProvider>(),
            LoggerFactory = sp.GetRequiredService<ILoggerFactory>(),
            // Feedback counters are stored per project.
            CounterPersistence = projectId => InPortCounterPersistence.InStore(new FileInPortCounterStore(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MOBAflow", "inport-counters", $"{projectId:N}.json"))),
            TransportPolicy = sp.GetRequiredService<Z21TransportPolicy>()
        });
        services.AddSingleton<ProjectRuntimeFactory>();
        services.AddSingleton<ProjectRuntimeHost>();
        services.AddSingleton<IProjectRuntimeHost>(sp => sp.GetRequiredService<ProjectRuntimeHost>());
        services.AddSingleton<IProjectRuntimeSnapshots>(sp => sp.GetRequiredService<ProjectRuntimeHost>());
        services.AddSingleton<ILocomotiveTrainRuntimeUsageReader>(sp => sp.GetRequiredService<ProjectRuntimeHost>());
        services.AddSingleton<IMobaRuntime, SelectedProjectRuntime>();
        services.AddSingleton<IInterlockingRuntime, SelectedProjectInterlocking>();
        services.AddSingleton<ISelectedSimulatedZ21, SelectedProjectSimulator>();
    }

    /// <summary>
    /// Registers the startup Z21 transport policy (setting <c>Z21.Simulator.Enabled</c> or <c>--z21-simulator</c>;
    /// <c>--z21-simulator-only</c> wins), the transport selector every Z21 connection uses and the Z21 finder that
    /// lists the simulated Z21 only while the simulator is on. Registered before the backend defaults, which only
    /// fill in what is missing. The policy reads the setting through the settings service, so the settings file it
    /// loads (in DEBUG with a debugger also the project folder's) decides, not the configuration defaults it replaces.
    /// </summary>
    private static void AddMobaWinUiZ21Transports(this IServiceCollection services)
    {
        // Without the settings service (a partial composition) the configured settings are the loaded ones.
        services.AddSingleton(sp => Z21TransportPolicy.FromStartup(
            (sp.GetService<ISettingsService>()?.GetSettings() ?? sp.GetRequiredService<AppSettings>()).Z21.Simulator.Enabled,
            Environment.GetCommandLineArgs()));
        services.AddSingleton<SimulatedZ21Registry>();
        services.AddSingleton<SimulatedZ21LogFile>();
        services.AddSingleton<ISimulatedZ21LogFileStatus>(sp => sp.GetRequiredService<SimulatedZ21LogFile>());
        services.AddSingleton<IUdpClientWrapper>(sp => CreateZ21Transport(sp));
        services.AddSingleton<IZ21DiscoveryService>(sp => new SimulatedZ21DiscoveryService(
            sp.GetRequiredService<Z21TransportPolicy>(),
            new Z21DiscoveryService(sp.GetRequiredService<ILocalIpv4AddressSource>())));
    }

    /// <summary>
    /// Creates the transport of one Z21 connection. The real UDP transport and the simulator are only built when
    /// the selector needs them. The simulator of a project's connection is registered under the connection's bus, where
    /// the Monitor page finds it.
    /// </summary>
    private static Z21TransportSelector CreateZ21Transport(IServiceProvider sp, IEventBus? connectionBus = null)
    {
        var loggers = sp.GetRequiredService<ILoggerFactory>();
        var timeProvider = sp.GetRequiredService<TimeProvider>();
        var logFile = sp.GetRequiredService<SimulatedZ21LogFile>();
        return new Z21TransportSelector(
            sp.GetRequiredService<Z21TransportPolicy>(),
            () => new UdpWrapper(loggers.CreateLogger<UdpWrapper>()),
            () =>
            {
                var simulator = new SimulatedZ21Transport(
                    loggers.CreateLogger<SimulatedZ21Transport>(),
                    new SimulatedZ21Device(),
                    timeProvider,
                    captureSink: logFile.CreateSink());
                if (connectionBus is not null)
                {
                    sp.GetRequiredService<SimulatedZ21Registry>().Add(connectionBus, simulator);
                }

                return simulator;
            },
            loggers.CreateLogger<Z21TransportSelector>());
    }

    /// <summary>
    /// Registers file I/O, HTTP clients, REST API, photo hub, and runtime hub services.
    /// </summary>
    public static IServiceCollection AddMobaWinUiIoAndNetworkServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<WinUiWindowContext>();
        services.AddSingleton<ISolutionIoService, SolutionFileService>();
        services.AddSingleton<IFilePickerService, FilePickerService>();
        services.AddSingleton<IPhotoStorageService, PhotoStorageService>();
        services.AddSingleton<PhotoAssignmentService>();
        services.AddSingleton<IRecordingFileService, RecordingFileService>();
        services.AddSingletonWithInterface<PhotoHubClient, IPhotoHubClient>();
        services.AddSingleton<LocalMobApiClient>();
        services.AddSingleton<ProjectRuntimeCommandRouter>();
        services.AddSingletonWithInterface<RuntimeHubHostClient, IRuntimeHubHostClient>();
        services.AddSingleton<RestApiRuntimeHubService>();
        services.AddSingleton<RestApiRuntimeCommandConsumerService>();
        services.AddSingleton<LocalRuntimeCommandGateway>();
        // The explicit factory keeps the production command route as the decorator's concrete inner gateway.
        services.AddSingleton(sp => new RecordingRuntimeCommandGateway(
            sp.GetRequiredService<LocalRuntimeCommandGateway>(),
            sp.GetRequiredService<IRecordingSessionService>()));
        services.AddSingleton<IRuntimeCommandGateway>(sp => sp.GetRequiredService<RecordingRuntimeCommandGateway>());

        services.AddHttpClient();

        services.AddSingleton(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new RestApiStatusService(
                factory.CreateClient(),
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<RestApiProcessService>(),
                sp.GetRequiredService<IPhotoHubClient>(),
                sp.GetRequiredService<RestApiRuntimeHubService>(),
                sp.GetRequiredService<RestApiSolutionSyncService>(),
                sp.GetRequiredService<IRuntimeHubHostClient>(),
                sp.GetRequiredService<IMobaRuntime>(),
                sp.GetRequiredService<IEventBus>(),
                sp.GetRequiredService<ILogger<RestApiStatusService>>(),
                sp.GetRequiredService<TimeProvider>());
        });

        services.AddSingleton<RestApiProcessService>();
        services.AddSingleton<RestApiSolutionSyncService>();

        return services;
    }

    /// <summary>
    /// Registers domain-specific master data and settings services.
    /// </summary>
    public static IServiceCollection AddMobaWinUiDomainServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<ICityService>(sp => new CityService(
            sp.GetRequiredService<MasterDataStore>(),
            sp.GetRequiredService<ILogger<CityService>>()));

        services.AddSingleton<ILocomotiveService>(sp => new LocomotiveService(
            sp.GetRequiredService<MasterDataStore>(),
            sp.GetRequiredService<ILogger<LocomotiveService>>()));

        services.AddSingleton<IMultiplexerProvider, DefaultMultiplexerProvider>();
        services.AddSingleton<ISignalArticleCatalog>(sp =>
            new ViessmannSignalService(sp.GetRequiredService<MasterDataStore>()));
        services.AddTransient(sp => new SignalBoxPropertiesViewModel(
            sp.GetRequiredService<ISignalArticleCatalog>(),
            sp.GetRequiredService<IMultiplexerProvider>(),
            sp.GetRequiredService<ISolutionSession>()));

        services.AddSingleton<ISettingsService>(sp => new SettingsService(
            sp.GetRequiredService<UiSettings>(),
            sp.GetRequiredService<ILogger<SettingsService>>()));

        return services;
    }

    /// <summary>
    /// Registers navigation shell, dialog, health check, display, and track plan services.
    /// </summary>
    public static IServiceCollection AddMobaWinUiShellServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingletonWithInterface<AutomationTestbenchRunGuard, IAutomationTestbenchRunGuard>();
        services.AddSingletonWithInterface<NavigationService, INavigationService>();
        services.AddSingleton<IShellService, ShellService>();

        // DialogService resolves XamlRoot lazily to avoid startup deadlocks.
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingletonWithInterface<TrainCardBuilder, ITrainCardBuilder>();
        services.AddTransient<ITrainCardPrintService, TrainCardPrintService>();
        services.AddSingleton<IFunctionAppearancePicker, WinUiFunctionAppearancePicker>();
        // The desktop runs its runtimes itself; it has no remote MOBAflow session to route to.
        services.AddSingleton<IRuntimeRoutingState, NullRuntimeRoutingState>();

        services.AddSingleton<HealthCheckService>();

        services.AddSingleton<IFrameRenderer, SkiaFrameRenderer>();
        services.AddSingletonWithInterface<UdpDisplayFrameSender, IFrameSender>();
        services.AddSingletonWithInterface<UdpDisplayDeviceClient, IDisplayDeviceClient>();
        services.AddTransient<FrameLoopScheduler>();

        services.AddSingleton<ITrackCatalog, PikoATrackCatalog>();
        services.AddSingleton<SegmentPlacementGeometry>();
        services.AddSingleton<EditableTrackPlan>();
        services.AddSingleton<TrackPlanInteractionService>();
        services.AddSingleton<ITrackFeedbackLookup>(sp => sp.GetRequiredService<EditableTrackPlan>());
        services.AddSingleton<RailroadState>();
        services.AddSingleton<TrackPlanRailroadStateProjector>();
        services.AddSingleton<SelectionService>();
        services.AddSingleton<TrackPlanEditorService>();
        services.AddSingleton<TrackPlanSolutionBinder>();
        services.AddSingleton<TrackPlanFeedbackHighlighter>();

        services.AddSingleton(sp => new TrackPlanViewModel(
            sp.GetRequiredService<TrackPlanEditorService>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<LayoutPersistenceService>(),
            sp.GetRequiredService<ILogger<TrackPlanViewModel>>()));

        return services;
    }

    /// <summary>
    /// Registers ViewModels and the main application window.
    /// </summary>
    public static IServiceCollection AddMobaWinUiViewModelsAndWindow(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<LayoutColumnWidthsViewModel>();
        // The single path that persists the saved layout; page ViewModels and pages save through it.
        services.AddSingleton<LayoutPersistenceService>();
        services.AddSingleton<LocomotiveManagementViewModel>();
        services.AddSingleton<LocomotiveTrainUsageViewModel>();
        services.AddSingleton(sp => new RuntimeLocomotiveControl(
            sp.GetRequiredService<IProjectRuntimeSnapshots>(), sp.GetRequiredService<IUiDispatcher>()));
        services.AddSingleton(sp => new LocomotivesPageViewModel(
            sp.GetRequiredService<ISolutionSession>(),
            sp.GetRequiredService<PhotoAssignmentService>(),
            sp.GetRequiredService<LayoutPersistenceService>(),
            new LocomotivePageAnalysis(sp.GetRequiredService<LocomotiveManagementViewModel>(),
                sp.GetRequiredService<LocomotiveTrainUsageViewModel>(), sp.GetRequiredService<RuntimeLocomotiveControl>()),
            sp.GetRequiredService<ILogger<LocomotivesPageViewModel>>(),
            showPhotoInExplorer: fullPath => System.Diagnostics.Process.Start(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"/select,\"{fullPath}\"")));
        services.AddSingleton(sp => new WagonsPageViewModel(
            sp.GetRequiredService<ISolutionSession>(),
            sp.GetRequiredService<PhotoAssignmentService>(),
            sp.GetRequiredService<LayoutPersistenceService>(),
            sp.GetRequiredService<ILogger<WagonsPageViewModel>>(),
            showPhotoInExplorer: fullPath => System.Diagnostics.Process.Start(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                $"/select,\"{fullPath}\"")));
        services.AddSingleton(sp => new SolutionViewModelServices(
            sp.GetRequiredService<IFilePickerService>(),
            sp.GetRequiredService<ISoundPlayer>(),
            sp.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<ISolutionHistoryService>(_ => new SolutionHistoryService());
        services.AddSingleton(sp => new SolutionSession(
            sp.GetRequiredService<Solution>(),
            sp.GetRequiredService<ISolutionIoService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<IProjectRuntimeHost>(),
            sp.GetRequiredService<ILogger<SolutionSession>>(),
            sp.GetRequiredService<SolutionViewModelServices>(),
            sp.GetRequiredService<ISolutionHistoryService>(),
            sp.GetRequiredService<IAutomationTestbenchRunGuard>()));
        services.AddSingleton<ISolutionSession>(sp => sp.GetRequiredService<SolutionSession>());
        services.AddSingleton<IJourneySelectionContext>(sp => sp.GetRequiredService<SolutionSession>());
        services.AddSingleton<IProjectContext>(sp => sp.GetRequiredService<SolutionSession>());
        services.AddSingleton(sp => new SettingsPageViewModel(
            sp.GetRequiredService<UiSettings>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<LayoutPersistenceService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<ILogger<SettingsPageViewModel>>(),
            sp.GetRequiredService<IFeatureTogglePageProvider>(),
            sp.GetRequiredService<ISpeechOutput>(),
            sp.GetServices<ISpeechProvider>(),
            sp.GetRequiredService<ISpeechCredentialStore>())
        {
            ActiveZ21TransportPolicy = sp.GetRequiredService<Z21TransportPolicy>()
        });
        services.AddSingleton(sp => new WorkflowLibraryViewModel(
            sp.GetRequiredService<ISolutionSession>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<IWorkflowValidator>(),
            sp.GetRequiredService<IWorkflowDryRunService>(),
            sp.GetRequiredService<IWorkflowTraceStore>(),
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<ILogger<WorkflowLibraryViewModel>>()));
        services.AddSingleton<StationsPageViewModel>();
        services.AddSingleton<WorkflowsPageViewModel>();
        services.AddSingleton<JourneysPageViewModel>();
        services.AddSingleton<TrainsPageViewModel>();
        services.AddTransient<TrainCardViewModel>();
        // OverviewPage and the Event Manager share the counter state; MonitorPage owns the traffic monitor.
        // No shell surface binds either, so MainWindowLifecycleService disposes both at shutdown.
        services.AddSingleton<InPortCounterViewModel>();
        services.AddSingleton<MonitorPageViewModel>();
        services.AddSingleton<SimulatedZ21PanelViewModel>();
        // The Solution and Signal Box page states are created with the main window, so the signal-box runtime
        // projection runs from start-up; MainWindowLifecycleService disposes them too.
        services.AddSingleton<SolutionPageViewModel>();
        services.AddSingleton<SignalBoxPageViewModel>();
        // The main window binds the Messages pane and the status bar to these two; the shell exposes and disposes them.
        services.AddSingleton<ProjectDiagnosticsViewModel>();
        services.AddSingleton<SystemStatusViewModel>();
        services.AddSingleton(sp => new MainWindowViewModel(
            sp.GetRequiredService<IRuntimeSnapshotProvider>(),
            sp.GetRequiredService<IConnectionRuntime>(),
            sp.GetRequiredService<IRuntimeCommandGateway>(),
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<SettingsPageViewModel>(),
            sp.GetRequiredService<TrainsPageViewModel>(),
            sp.GetRequiredService<StationsPageViewModel>(),
            sp.GetRequiredService<JourneysPageViewModel>(),
            sp.GetRequiredService<ProjectDiagnosticsViewModel>(),
            sp.GetRequiredService<SystemStatusViewModel>(),
            sp.GetRequiredService<ISolutionSession>(),
            sp.GetRequiredService<ILogger<MainWindowViewModel>>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<IAutomationTestbenchRunGuard>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<Z21TransportPolicy>()));

        services.AddSingleton<IRecordingContextProvider, WinUiRecordingContextProvider>();
        services.AddTransient<InterlockingControlViewModel>();
        services.AddTransient<TrackPlanPageViewModels>();
        services.AddSingleton<JourneyMapViewModel>();
        services.AddSingleton<RecorderPageViewModel>();
        services.AddSingleton(sp => new AutomationTestbenchViewModel(
            sp.GetRequiredService<ISolutionSession>(),
            sp.GetRequiredService<IDialogService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<AutomationTestbenchService>(),
            sp.GetRequiredService<AutomationScenarioValidator>(),
            sp.GetRequiredService<ILogger<AutomationTestbenchViewModel>>()));

        services.AddSingleton(new TrainControlViewModelOptions
        {
            Host = TrainControlHost.WinUi
        });
        services.AddSingleton(sp => new TrainControlViewModel(
            sp.GetRequiredService<IRuntimeSnapshotProvider>(),
            sp.GetRequiredService<IRuntimeCommandGateway>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IProjectContext>(),
            sp.GetRequiredService<ILogger<TrainControlViewModel>>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<IFunctionAppearancePicker>(),
            sp.GetRequiredService<IRuntimeRoutingState>(),
            options: sp.GetRequiredService<TrainControlViewModelOptions>()));

        // The host work behind the main window; resolved with it, so the runtime observers exist from start-up.
        services.AddSingleton(sp => new MainWindowLifecycleService(
            new ShellShutdownWorkflow(
                sp.GetRequiredService<MainWindowViewModel>().PrepareForShutdownAsync,
                (IDisposable[])
                [
                    sp.GetRequiredService<InPortCounterViewModel>(),
                    sp.GetRequiredService<MonitorPageViewModel>(),
                    sp.GetRequiredService<SimulatedZ21PanelViewModel>(),
                    sp.GetRequiredService<SolutionPageViewModel>(),
                    sp.GetRequiredService<SignalBoxPageViewModel>(),
                    sp.GetRequiredService<AutomationTestbenchViewModel>()
                ]),
            sp.GetRequiredService<SystemStatusViewModel>(),
            sp.GetRequiredService<RestApiStatusService>(),
            sp.GetRequiredService<RestApiProcessService>(),
            sp.GetRequiredService<HealthCheckService>(),
            sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<ILogger<MainWindowLifecycleService>>()));
        services.AddSingleton(sp => new MainWindow(
            sp.GetRequiredService<MainWindowViewModel>(),
            sp.GetRequiredService<MainWindowLifecycleService>(),
            sp.GetRequiredService<NavigationService>(),
            sp.GetRequiredService<WinUiWindowContext>(),
            sp.GetRequiredService<List<PageMetadata>>(),
            sp.GetRequiredService<UiSettings>(),
            sp.GetRequiredService<ILogger<WindowActivationService>>(),
            sp.GetRequiredService<ILogger<MainWindow>>()));

        return services;
    }

    /// <summary>
    /// Registers deferred startup and speech health check services.
    /// </summary>
    public static IServiceCollection AddMobaWinUiStartupServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(sp =>
        {
            var lifecycle = sp.GetRequiredService<MainWindowLifecycleService>();
            // The lifecycle service owns attaching health events to the status bar; startup only invokes that action.
            return new PostStartupInitializationService(
                sp.GetRequiredService<IEventBus>(),
                lifecycle.InitializeHealthChecks,
                sp.GetRequiredService<JourneysPageViewModel>(),
                sp.GetRequiredService<AppSettings>(),
                sp.GetRequiredService<MasterDataStore>(),
                sp.GetRequiredService<RestApiProcessService>(),
                sp.GetRequiredService<ILogger<PostStartupInitializationService>>());
        });
        services.AddSingleton<SpeechHealthCheck>();

        return services;
    }
}
