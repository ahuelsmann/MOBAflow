// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Domain;

using Feedback;
using Interface;

using Microsoft.Extensions.Logging.Abstractions;

using ProjectRuntimes;

using Sound;

using Speech.Base;

/// <summary>
/// Constructs an isolated, zero-I/O execution runtime using <see cref="ProjectRuntimeComposition"/>
/// and private testbench collaborators (virtual clock, deterministic scheduler, synthetic feedback source,
/// private bus, null counter persistence, in-memory checkpoints, and recording effect boundaries).
/// </summary>
internal static class IsolatedAutomationRuntimeFactory
{
    public static IsolatedAutomationRuntime Create(
        Guid runId,
        AutomationCapturedProject captured,
        AutomationScenario scenario,
        int maxTraceEntries = 1_000_000) =>
        Create(runId, captured, scenario, maxTraceEntries, effectAdapterOverride: null);

    public static IsolatedAutomationRuntime Create(
        Guid runId,
        AutomationCapturedProject captured,
        AutomationScenario scenario,
        int maxTraceEntries,
        IWorkflowEffectAdapter? effectAdapterOverride)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(scenario);

        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        IsolatedAutomationRuntime? runtime = null;
        var recorder = new AutomationTraceRecorder(
            clock,
            maxTraceEntries,
            code => runtime?.RecordTestbenchFault(code));

        var bus = new AutomationPrivateEventBus(_ => runtime?.RecordTestbenchFault("testbench.subscriber_fault"));

        var loggers = NullLoggerFactory.Instance;
        var feedbackSource = new SyntheticFeedbackSource(bus, clock);
        var sourceComposer = new FeedbackSourceComposer(feedbackSource, captured.IsolatedSettings, []);
        var counters = ProjectRuntimeComposition.CreateCounterService(
            sourceComposer,
            captured.IsolatedSettings,
            clock,
            loggers,
            InPortCounterPersistence.InMemory,
            bus);

        foreach (var seed in scenario.InitialState.CounterSeeds)
        {
            counters.Set(seed.InPort, seed.Count);
        }

        var stopTransitionService = new JourneyStopTransitionService();
        var announcementService = new AnnouncementService(new NullSpeechOutput(), NullLogger<AnnouncementService>.Instance);
        var effectAdapter = effectAdapterOverride ?? new RecordingWorkflowEffectAdapter(recorder, corr => runtime?.ResolveInputId(corr));
        var actionExecutor = ProjectRuntimeComposition.CreateActionExecutor(
            effectAdapter,
            stopTransitionService,
            announcementService,
            loggers);

        var workflowDependencies = new WorkflowServiceDependencies
        {
            Validator = new WorkflowValidator(),
            EffectPlanner = new WorkflowEffectPlanner(),
            EventBus = bus,
            TraceStore = new IsolatedWorkflowTraceStore(),
            TimeProvider = clock,
            Logger = NullLogger<WorkflowService>.Instance,
            WorkScheduler = scheduler
        };

        var workflowService = ProjectRuntimeComposition.CreateWorkflowService(
            actionExecutor,
            workflowDependencies,
            bus,
            workflowDependencies.TraceStore,
            clock,
            scheduler);

        var journeyManagerFactory = ProjectRuntimeComposition.CreateJourneyManagerFactory(
            workflowService,
            stopTransitionService,
            captured.CheckpointStore,
            bus,
            clock,
            loggers,
            scheduler);

        var executionContext = ProjectRuntimeComposition.CreateActionExecutionContext(
            feedbackSource,
            new NullSpeechOutput(),
            new NullSoundPlayer());

        var journeyManager = journeyManagerFactory.Create(captured.ClonedProject, executionContext, counters);

        var whistleGateway = new RecordingLocomotiveFunctionCommandGateway(recorder, captured.ClonedProject, clock);
        var whistle = ProjectRuntimeComposition.CreateWhistleAutomationService(
            bus,
            whistleGateway,
            loggers,
            clock,
            scheduler);
        whistle.Activate(captured.ClonedProject);

        runtime = new IsolatedAutomationRuntime(
            runId,
            captured.ClonedProject,
            clock,
            scheduler,
            bus,
            feedbackSource,
            counters,
            journeyManager,
            whistle,
            whistleGateway,
            recorder);

        return runtime;
    }
}
