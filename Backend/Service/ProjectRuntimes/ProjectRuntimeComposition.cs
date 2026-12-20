// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.ProjectRuntimes;

using AutomationScheduling;

using Common.Configuration;
using Common.Events;
using Feedback;

using Interface;

using Manager;

using Microsoft.Extensions.Logging;

using Sound;

using Speech.Base;

/// <summary>
/// Shared child-graph builder used by both <see cref="ProjectRuntimeFactory"/> and isolated automation execution.
/// Builds counters, workflow executors, journey managers, and whistle services without acquiring a live Z21 lease
/// or registering with the application runtime host.
/// </summary>
internal static class ProjectRuntimeComposition
{
    public static InPortCounterService CreateCounterService(
        IZ21 z21,
        AppSettings settings,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        InPortCounterPersistence persistence)
    {
        ArgumentNullException.ThrowIfNull(z21);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(persistence);

        // The counter owns the adapter: disposing the counter detaches it from the Z21. If the counter cannot be
        // built, nothing else holds the adapter, so it is released here.
        var source = new Z21OccupancyFeedbackSource(z21);
        try
        {
            return new InPortCounterService(
                source,
                settings,
                timeProvider,
                loggerFactory.CreateLogger<InPortCounterService>(),
                persistence);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    public static WorkflowService CreateWorkflowService(
        IActionExecutor actionExecutor,
        WorkflowServiceDependencies template,
        IEventBus eventBus,
        IWorkflowTraceStore? traceStore = null,
        TimeProvider? timeProvider = null,
        IAutomationWorkScheduler? workScheduler = null)
    {
        ArgumentNullException.ThrowIfNull(actionExecutor);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(eventBus);

        return new WorkflowService(
            actionExecutor,
            new WorkflowServiceDependencies
            {
                Validator = template.Validator,
                EffectPlanner = template.EffectPlanner,
                EventBus = eventBus,
                TraceStore = traceStore ?? template.TraceStore,
                TimeProvider = timeProvider ?? template.TimeProvider,
                Logger = template.Logger,
                WorkScheduler = workScheduler ?? template.WorkScheduler
            });
    }

    public static JourneyManagerFactory CreateJourneyManagerFactory(
        IWorkflowService workflowService,
        IJourneyStopTransitionService stopTransitionService,
        IJourneyRuntimeStateStore runtimeStateStore,
        IEventBus eventBus,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        IAutomationWorkScheduler? workScheduler = null)
    {
        ArgumentNullException.ThrowIfNull(workflowService);
        ArgumentNullException.ThrowIfNull(stopTransitionService);
        ArgumentNullException.ThrowIfNull(runtimeStateStore);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        return new JourneyManagerFactory(
            workflowService,
            stopTransitionService,
            runtimeStateStore,
            eventBus,
            timeProvider,
            loggerFactory)
        {
            WorkScheduler = workScheduler
        };
    }

    public static ActionExecutionContext CreateActionExecutionContext(
        IZ21 z21,
        ISpeechOutput? speechOutput,
        ISoundPlayer? soundPlayer)
    {
        ArgumentNullException.ThrowIfNull(z21);
        return new ActionExecutionContext
        {
            Z21 = z21,
            SpeechOutput = speechOutput,
            SoundPlayer = soundPlayer
        };
    }

    public static ActionExecutor CreateActionExecutor(
        IWorkflowEffectAdapter effectAdapter,
        IJourneyStopTransitionService stopTransitionService,
        IAnnouncementService announcementService,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(effectAdapter);
        ArgumentNullException.ThrowIfNull(stopTransitionService);
        ArgumentNullException.ThrowIfNull(announcementService);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        IWorkflowActionHandler[] handlers =
        [
            new CommandWorkflowActionHandler(loggerFactory.CreateLogger<CommandWorkflowActionHandler>(), effectAdapter),
            new AudioWorkflowActionHandler(effectAdapter),
            new AnnouncementWorkflowActionHandler(announcementService, loggerFactory.CreateLogger<AnnouncementWorkflowActionHandler>(), effectAdapter),
            new ExecuteScriptWorkflowActionHandler(effectAdapter),
            new SelectSignalAspectWorkflowActionHandler(effectAdapter),
            new TrainDestinationDisplayWorkflowActionHandler(loggerFactory.CreateLogger<TrainDestinationDisplayWorkflowActionHandler>(), effectAdapter),
            new ChangeJourneyStopWorkflowActionHandler(stopTransitionService)
        ];

        return new ActionExecutor(handlers, loggerFactory.CreateLogger<ActionExecutor>());
    }

    public static LocomotiveWhistleAutomationService CreateWhistleAutomationService(
        IEventBus eventBus,
        ILocomotiveFunctionCommandGateway gateway,
        ILoggerFactory loggerFactory,
        TimeProvider timeProvider,
        IAutomationWorkScheduler? workScheduler = null)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var resolvedScheduler = workScheduler ?? new ProductionAutomationWorkScheduler(timeProvider);
        return new LocomotiveWhistleAutomationService(
            eventBus,
            gateway,
            loggerFactory.CreateLogger<LocomotiveWhistleAutomationService>(),
            timeProvider,
            resolvedScheduler);
    }
}
