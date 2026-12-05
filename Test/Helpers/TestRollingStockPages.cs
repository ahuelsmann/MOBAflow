// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Helpers;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Service.Validation;
using Moba.SharedUI.Configuration;
using Moba.Common.Events;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moq;

internal sealed partial class TestRollingStockPages : IDisposable
{
    private readonly List<IDisposable> _pages = [];

    // The test fixture owns this collection; returned pages stay alive until its teardown.
    public LocomotivesPageViewModel GetLocomotivesPage(
        ISolutionSession session, ISolutionIoService? files = null, ILocomotiveTrainRuntimeUsageReader? usageReader = null,
        IProjectRuntimeSnapshots? runtimeSnapshots = null)
    {
        var detector = new Mock<IDigitalAddressConflictDetector>();
        detector.Setup(service => service.Detect(It.IsAny<Moba.Domain.Project>()))
            .Returns(new DigitalAddressConflictReport([], []));
        var management = CreateManagement(detector.Object, session);
        var settings = new UiSettings();
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        var usage = CreateUsage(session, usageReader);
        _pages.Add(usage);
        var page = new LocomotivesPageViewModel(session, TestFileServices.Photos(files),
            TestLayouts.Create(persistence.Object), new LocomotivePageAnalysis(management, usage, CreateControl(runtimeSnapshots)),
            NullLogger<LocomotivesPageViewModel>.Instance, _ => { });
        _pages.Add(page);
        return page;
    }
    /// <summary>
    /// Creates the locomotive management state with the production passport renderer and CV service, a file
    /// picker that selects nothing and the given project context.
    /// </summary>
    internal static LocomotiveManagementViewModel CreateManagement(
        IDigitalAddressConflictDetector detector,
        ISolutionSession session,
        IDecoderCvService? decoderCvService = null,
        IFilePickerService? filePicker = null) =>
        new(detector, new LocomotiveLibraryService(), new LocomotivePassportHtmlRenderer(),
            decoderCvService ?? new DecoderCvService(), filePicker ?? new NullFilePickerService(), session,
            NullLogger<LocomotiveManagementViewModel>.Instance);

    private RuntimeLocomotiveControl CreateControl(IProjectRuntimeSnapshots? runtimeSnapshots = null)
    {
        var snapshots = new Mock<IProjectRuntimeSnapshots>();
        snapshots.SetupGet(value => value.Snapshots).Returns([]);
        var control = new RuntimeLocomotiveControl(runtimeSnapshots ?? snapshots.Object, new Mock<IUiDispatcher>().Object);
        _pages.Add(control);
        return control;
    }

    internal static LocomotiveTrainUsageViewModel CreateUsage(
        ISolutionSession session, ILocomotiveTrainRuntimeUsageReader? usageReader = null)
    {
        var reader = new Mock<ILocomotiveTrainRuntimeUsageReader>();
        reader.Setup(value => value.ReadAsync(It.IsAny<LocomotiveTrainUsageRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocomotiveTrainUsageRequest request, CancellationToken _) =>
                LocomotiveTrainRuntimeObservation.Unknown(request, LocomotiveTrainCoverageReason.OwnerUnavailable));
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        dispatcher.Setup(value => value.InvokeOnUiAsync(It.IsAny<Func<Task>>())).Returns<Func<Task>>(action => action());
        return new LocomotiveTrainUsageViewModel(session, new LocomotiveTrainReferenceAnalyzer(), usageReader ?? reader.Object,
            new Mock<IProjectRuntimeSnapshots>().Object, dispatcher.Object,
            NullLogger<LocomotiveTrainUsageViewModel>.Instance);
    }

    public WagonsPageViewModel GetWagonsPage(ISolutionSession session, ISolutionIoService? files = null)
    {
        var settings = new UiSettings();
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        var page = new WagonsPageViewModel(session, TestFileServices.Photos(files),
            TestLayouts.Create(persistence.Object),
            NullLogger<WagonsPageViewModel>.Instance, _ => { });
        _pages.Add(page);
        return page;
    }
    public TrainsPageViewModel GetTrainsPage(
        ISolutionSession session, IConnectionRuntime runtime, ISolutionIoService? files = null,
        ILocomotiveTrainRuntimeUsageReader? usageReader = null)
    {
        var settings = new UiSettings();
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        var page = new TrainsPageViewModel(session, runtime, TestLayouts.Create(persistence.Object),
            GetLocomotivesPage(session, files, usageReader), GetWagonsPage(session, files),
            NullLogger<TrainsPageViewModel>.Instance);
        _pages.Add(page);
        return page;
    }
    public StationsPageViewModel GetStationsPage(ISolutionSession session, IConnectionRuntime runtime,
        IEventBus eventBus, IDialogService? dialogs = null)
    {
        var settings = new UiSettings();
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        var library = TestWorkflowLibraries.Create(session, dialogs, eventBus: eventBus);
        _pages.Add(library);
        var page = new StationsPageViewModel(session, runtime, TestLayouts.Create(persistence.Object),
            library, NullLogger<StationsPageViewModel>.Instance);
        _pages.Add(page);
        return page;
    }
    public JourneysPageViewModel GetJourneysPage(ISolutionSession session,
        IRuntimeCommandGateway gateway, IUiDispatcher dispatcher)
    {
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(new UiSettings());
        persistence.Setup(service => service.SaveSettingsAsync(It.IsAny<UiSettings>())).Returns(Task.CompletedTask);
        var page = new JourneysPageViewModel(session, gateway, dispatcher, Mock.Of<ICityService>(),
            TestLayouts.Create(persistence.Object));
        _pages.Add(page);
        return page;
    }

    /// <summary>
    /// Creates the Messages pane state over the usage query of <paramref name="trainsPage"/>'s locomotive page,
    /// the instance the host shares. Without <paramref name="diagnostics"/> the service reports no findings.
    /// </summary>
    public ProjectDiagnosticsViewModel GetProjectDiagnostics(
        ISolutionSession session, TrainsPageViewModel trainsPage, IProjectDiagnosticsService? diagnostics = null)
    {
        if (diagnostics is null)
        {
            var service = new Mock<IProjectDiagnosticsService>();
            service.Setup(value => value.Analyze(It.IsAny<Moba.Domain.Project?>())).Returns([]);
            diagnostics = service.Object;
        }

        var page = new ProjectDiagnosticsViewModel(session, diagnostics, trainsPage.LocomotivesPage.Usage);
        _pages.Add(page);
        return page;
    }

    public SystemStatusViewModel GetSystemStatus(IEventBus eventBus, ISolutionSession session, SettingsPageViewModel settingsPage)
    {
        var status = new SystemStatusViewModel(eventBus, session, settingsPage, TimeProvider.System);
        _pages.Add(status);
        return status;
    }

    public void Dispose()
    {
        foreach (var page in _pages)
            page.Dispose();
        _pages.Clear();
    }
}
