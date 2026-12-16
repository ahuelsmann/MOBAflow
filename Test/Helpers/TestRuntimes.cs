// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Helpers;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Network;
using Moba.Backend.Service;
using Moba.Backend.Service.Feedback;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Feedback.Base;

using Moq;

/// <summary>Collaborators a test may replace when it creates a <see cref="MobaRuntimeService"/>.</summary>
internal sealed class TestRuntimeOptions
{
    public AppSettings? Settings { get; init; }

    public IWorkflowService? WorkflowService { get; init; }

    public IEventBus? EventBus { get; init; }

    public IInterlockingRuntime? InterlockingRuntime { get; init; }

    public IZ21EndpointSource? EndpointSource { get; init; }

    public ILogger<MobaRuntimeService>? Logger { get; init; }
}

/// <summary>
/// Creates runtimes and journey managers with explicit test collaborators: a local event bus, a mocked
/// interlocking runtime, production stop transitions, no runtime checkpoints and, unless the test passes an
/// endpoint source for its project, no Z21 to connect to. Counters the helper creates are
/// disposed with it, so a fixture owns one instance and disposes it after its tests.
/// </summary>
internal sealed partial class TestRuntimes : IDisposable
{
    private readonly List<IDisposable> _owned = [];

    /// <summary>An endpoint source without a project, for tests that never connect: resolving it reports no Z21.</summary>
    public static IZ21EndpointSource NoZ21 { get; } = new ProjectZ21EndpointSource(() => null);

    /// <summary>A runtime over <paramref name="z21"/> whose InPort counters this helper owns.</summary>
    public MobaRuntimeService Create(IZ21 z21, TestRuntimeOptions? options = null)
    {
        var settings = options?.Settings ?? new AppSettings();
        return Create(z21, Own(Counters(z21, settings, eventBus: options?.EventBus)), options);
    }

    /// <summary>A runtime over <paramref name="z21"/> and the test's own <paramref name="counters"/>.</summary>
    public static MobaRuntimeService Create(IZ21 z21, InPortCounterService counters, TestRuntimeOptions? options = null)
    {
        options ??= new TestRuntimeOptions();
        var settings = options.Settings ?? new AppSettings();
        var eventBus = options.EventBus ?? new EventBus(NullLogger<EventBus>.Instance);
        return new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21 }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = JourneyManagers(options.WorkflowService ?? Mock.Of<IWorkflowService>(), eventBus),
                InterlockingRuntime = options.InterlockingRuntime ?? Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = options.EndpointSource ?? NoZ21
            },
            options.Logger ?? NullLogger<MobaRuntimeService>.Instance);
    }

    /// <summary>
    /// InPort counters over <paramref name="z21"/> with the system clock unless the test passes its own, and
    /// without persistence unless the test passes a store or a per-project store factory.
    /// </summary>
    public static InPortCounterService Counters(
        IZ21 z21,
        AppSettings settings,
        TimeProvider? clock = null,
        IInPortCounterStore? store = null,
        Func<Guid, IInPortCounterStore>? projectStoreFactory = null,
        IEventBus? eventBus = null,
        IEnumerable<IFeedbackSourceProvider>? providers = null)
    {
        var persistence = store is not null
            ? InPortCounterPersistence.InStore(store)
            : projectStoreFactory is not null
                ? InPortCounterPersistence.PerProject(projectStoreFactory)
                : InPortCounterPersistence.InMemory;
        var composer = new FeedbackSourceComposer(z21, settings, providers ?? []);
        return new InPortCounterService(
            composer,
            settings,
            clock ?? TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            persistence,
            eventBus ?? new EventBus(NullLogger<EventBus>.Instance));
    }

    /// <summary>A Z21 over <paramref name="udp"/> with its own traffic monitor unless the test passes one.</summary>
    public static Z21 CreateZ21(IUdpClientWrapper udp, IEventBus eventBus, Z21Monitor? trafficMonitor = null) =>
        new(udp, eventBus, NullLogger<Z21>.Instance, trafficMonitor ?? new Z21Monitor(NullLogger<Z21Monitor>.Instance));
    /// <summary>A journey manager factory with production stop transitions and no runtime checkpoints.</summary>
    public static JourneyManagerFactory JourneyManagers(IWorkflowService workflowService, IEventBus? eventBus = null) =>
        new(workflowService, new JourneyStopTransitionService(), new NullJourneyRuntimeStateStore(),
            eventBus ?? new EventBus(NullLogger<EventBus>.Instance), TimeProvider.System, NullLoggerFactory.Instance);

    /// <summary>
    /// Journey manager collaborators around <paramref name="counters"/>; the manager disposes the coordinator,
    /// which defaults to a production coordinator over <paramref name="workflowService"/>.
    /// </summary>
    public static JourneyManagerDependencies JourneyDependencies(
        InPortCounterService counters,
        IWorkflowService? workflowService = null,
        IWorkflowExecutionCoordinator? coordinator = null,
        IJourneyRuntimeStateStore? runtimeStateStore = null,
        IEventBus? eventBus = null) => new()
        {
            StopTransitionService = new JourneyStopTransitionService(),
            RuntimeStateStore = runtimeStateStore ?? new NullJourneyRuntimeStateStore(),
            EventBus = eventBus ?? new EventBus(NullLogger<EventBus>.Instance),
            ExecutionCoordinator = coordinator
                ?? new WorkflowExecutionCoordinator(workflowService ?? Mock.Of<IWorkflowService>(), TimeProvider.System),
            InPortCounterService = counters
        };

    /// <summary>A journey manager for <paramref name="project"/> with a fresh execution context.</summary>
    public static JourneyManager JourneyManager(IZ21 z21, Moba.Domain.Project project, JourneyManagerDependencies dependencies) =>
        new(project, new ActionExecutionContext { Z21 = z21 }, dependencies, NullLogger<JourneyManager>.Instance);

    public void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
        _owned.Clear();
    }

    private T Own<T>(T disposable) where T : IDisposable
    {
        _owned.Add(disposable);
        return disposable;
    }
}
