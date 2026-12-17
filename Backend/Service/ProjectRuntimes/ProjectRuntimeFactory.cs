// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.ProjectRuntimes;

using Common.Configuration;

using Domain;

using Feedback;
using Interface;
using Interlocking;
using Microsoft.Extensions.Logging;
using Moba.Feedback.Base;

using Simulation;

/// <summary>
/// Builds the runtime of one project: runtime service, journey and workflow execution, feedback counters,
/// interlocking and whistle automation on the connection of the project's Z21. Stateless workflow handlers,
/// stores and audio are shared by all project runtimes.
/// </summary>
public sealed class ProjectRuntimeFactory(Z21ConnectionRegistry connections, ProjectRuntimeServices services)
{
    private readonly Z21ConnectionRegistry _connections = connections ?? throw new ArgumentNullException(nameof(connections));
    private readonly ProjectRuntimeServices _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>
    /// Creates the runtime of a project. The runtime is activated with the project but not started.
    /// </summary>
    public ProjectRuntime Create(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return CreateCore(project, MobaRuntimeService.CloneForRuntime(project));
    }

    internal ProjectRuntime Create(Project identityProject, Project detachedSnapshot)
    {
        ArgumentNullException.ThrowIfNull(identityProject);
        ArgumentNullException.ThrowIfNull(detachedSnapshot);
        return CreateCore(identityProject, detachedSnapshot);
    }

    private ProjectRuntime CreateCore(Project identityProject, Project project)
    {
        var shared = _services;
        var lease = _connections.Acquire(project);
        InPortCounterService? counters = null;
        InterlockingRuntimeService? interlocking = null;
        MobaRuntimeService? runtime = null;
        LocomotiveWhistleAutomationService? whistle = null;
        try
        {
            var bus = lease.EventBus;
            var z21 = lease.Z21;
            var loggers = shared.LoggerFactory;

            var sourceComposer = new FeedbackSourceComposer(
                z21,
                shared.Settings,
                shared.FeedbackSourceProviders);
            counters = ProjectRuntimeComposition.CreateCounterService(
                sourceComposer,
                shared.Settings,
                shared.TimeProvider,
                loggers,
                shared.CounterPersistence(project.Id),
                bus,
                project);
            interlocking = new InterlockingRuntimeService(
                z21,
                bus,
                shared.TimeProvider,
                loggers.CreateLogger<InterlockingRuntimeService>());
            var workflowService = ProjectRuntimeComposition.CreateWorkflowService(
                shared.ActionExecutor,
                shared.WorkflowDependencies,
                bus);
            var executionContext = ProjectRuntimeComposition.CreateActionExecutionContext(
                z21,
                shared.SharedExecutionContext.SpeechOutput,
                shared.SharedExecutionContext.SoundPlayer);
            var unavailableReason = lease.ConflictProjectName is { } owner
                ? $"Z21 {Z21ConnectionRegistry.ToKey(project.Z21)} is already used by project '{owner}'"
                : null;
            runtime = new MobaRuntimeService(
                new MobaRuntimeServiceDependencies
                {
                    Z21 = z21,
                    ExecutionContextFactory = new ActionExecutionContextFactory(executionContext),
                    Settings = shared.Settings,
                    EventBus = bus,
                    JourneyManagerFactory = ProjectRuntimeComposition.CreateJourneyManagerFactory(
                        workflowService,
                        shared.StopTransitionService,
                        shared.RuntimeStateStore,
                        bus,
                        shared.TimeProvider,
                        loggers),
                    InterlockingRuntime = interlocking,
                    InPortCounterService = counters,
                    EndpointSource = new ProjectZ21EndpointSource(project, unavailableReason, shared.TransportPolicy)
                },
                loggers.CreateLogger<MobaRuntimeService>());
            whistle = ProjectRuntimeComposition.CreateWhistleAutomationService(
                bus,
                new MobaRuntimeLocomotiveFunctionCommandGateway(runtime),
                loggers,
                shared.TimeProvider);

            return new ProjectRuntime(identityProject, project, runtime, lease, counters, interlocking, whistle);
        }
        catch
        {
            whistle?.Dispose();
            runtime?.Dispose();
            counters?.Dispose();
            if (interlocking is not null)
            {
                _ = Task.Run(async () => await interlocking.DisposeAsync().ConfigureAwait(false));
            }

            lease.Release();
            throw;
        }
    }

    /// <summary>
    /// Disconnects the Z21 connections that no project runtime uses anymore.
    /// </summary>
    public Task DisconnectUnusedAsync() => _connections.DisconnectUnusedAsync();

    /// <summary>Keeps the Z21 owner name current after the project was renamed.</summary>
    public void RenameOwner(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        _connections.RenameOwner(project.Id, project.Name);
    }
}

/// <summary>
/// Services shared by all project runtimes of the application.
/// </summary>
public sealed class ProjectRuntimeServices
{
    /// <summary>Gets the application settings.</summary>
    public required AppSettings Settings { get; init; }

    /// <summary>Gets the action executor with the stateless workflow action handlers.</summary>
    public required IActionExecutor ActionExecutor { get; init; }

    /// <summary>Gets the workflow dependencies; each runtime replaces the event bus with its own.</summary>
    public required WorkflowServiceDependencies WorkflowDependencies { get; init; }

    /// <summary>Gets the audio services shared by the workflow contexts.</summary>
    public required ActionExecutionContext SharedExecutionContext { get; init; }

    /// <summary>Gets the journey stop transition rules.</summary>
    public required IJourneyStopTransitionService StopTransitionService { get; init; }

    /// <summary>Gets the journey checkpoint store, keyed by project and journey.</summary>
    public required IJourneyRuntimeStateStore RuntimeStateStore { get; init; }

    /// <summary>Gets the clock.</summary>
    public required TimeProvider TimeProvider { get; init; }

    /// <summary>Gets the logger factory.</summary>
    public required ILoggerFactory LoggerFactory { get; init; }

    /// <summary>Gets where the feedback counters of a project are kept.</summary>
    public required Func<Guid, InPortCounterPersistence> CounterPersistence { get; init; }

    /// <summary>
    /// Gets the startup Z21 transport policy; null in a host without simulator support, where every address of the
    /// simulation range is unavailable.
    /// </summary>
    public Z21TransportPolicy? TransportPolicy { get; init; }

    /// <summary>Gets host-registered feedback source providers instantiated per project runtime.</summary>
    public IEnumerable<IFeedbackSourceProvider> FeedbackSourceProviders { get; init; } = [];
}

/// <summary>
/// The runtime of one project and the services it owns.
/// </summary>
public sealed class ProjectRuntime : IAsyncDisposable
{
    private readonly Project _project;
    private volatile Project _snapshot;
    private readonly MobaRuntimeService _service;
    private readonly InPortCounterService _counters;
    private readonly LocomotiveWhistleAutomationService _whistle;
    private int _disposed;

    internal ProjectRuntime(
        Project project,
        Project snapshot,
        MobaRuntimeService runtime,
        Z21ConnectionLease connection,
        InPortCounterService counters,
        InterlockingRuntimeService interlocking,
        LocomotiveWhistleAutomationService whistle)
    {
        _project = project;
        _snapshot = snapshot;
        _service = runtime;
        Z21Key = Z21ConnectionRegistry.ToKey(snapshot.Z21);
        Runtime = runtime;
        Connection = connection;
        _counters = counters;
        Interlocking = interlocking;
        _whistle = whistle;
    }

    /// <summary>Gets the project this runtime executes.</summary>
    public Guid ProjectId => _project.Id;

    /// <summary>Gets the Z21 the project was assigned when the runtime was created; null when none.</summary>
    public string? Z21Key { get; }

    internal Project Project => _project;

    internal Project ProjectSnapshot => _snapshot;

    internal InPortCounterService Counters => _counters;

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal async Task<LocomotiveTrainRuntimeCapture?> CaptureLocomotiveTrainUsageAsync(
        ILocomotiveTrainReferenceAnalyzer analyzer, Guid? locomotiveId, CancellationToken cancellationToken)
    {
        if (IsDisposed)
            return null;
        var captured = await _service.CaptureLocomotiveTrainUsageAsync(analyzer, ProjectId, locomotiveId, cancellationToken)
            .ConfigureAwait(false);
        return IsDisposed ? null : captured;
    }

    internal async Task<bool> IsLocomotiveTrainUsageCurrentAsync(
        LocomotiveTrainUsageReceipt receipt, CancellationToken cancellationToken)
    {
        if (IsDisposed)
            return false;
        var current = await _service.IsLocomotiveTrainUsageCurrentAsync(receipt, cancellationToken).ConfigureAwait(false);
        return current && !IsDisposed;
    }

    /// <summary>Gets the runtime service.</summary>
    public IMobaRuntime Runtime { get; }

    /// <summary>Gets the interlocking of the project.</summary>
    public IInterlockingRuntime Interlocking { get; }

    /// <summary>Gets the Z21 connection the runtime borrows.</summary>
    public Z21ConnectionLease Connection { get; }

    /// <summary>
    /// Activates the project and starts the connection to its Z21 (or takes over an open one).
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = _snapshot;
        _whistle.Activate(snapshot);
        await Runtime.ActivateProjectAsync(snapshot, cancellationToken).ConfigureAwait(false);
        await Runtime.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gets a value indicating whether the runtime is connected to its Z21.</summary>
    public bool IsConnected => Runtime.Current.IsConnected;

    /// <summary>Sets every known locomotive on the project's Z21 to speed 0.</summary>
    public Task StopLocomotivesAsync(CancellationToken cancellationToken = default) =>
        _service.StopAllLocomotivesAsync(cancellationToken);

    /// <summary>Refreshes the project's saved definitions while keeping running commands.</summary>
    public async Task UpdateAsync(Project project, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = MobaRuntimeService.CloneForRuntime(project);
        _snapshot = snapshot;
        _whistle.UpdateDefinitions(snapshot);
        await Runtime.UpdateProjectAsync(snapshot, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _whistle.Dispose();
        _service.Dispose();
        await Interlocking.DisposeAsync().ConfigureAwait(false);
        // Flushes a pending counter save before the runtime goes away.
        await _counters.DisposeAsync().ConfigureAwait(false);
        Connection.Release();
    }
}
