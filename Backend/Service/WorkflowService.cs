// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service;

using AutomationScheduling;

using Common.Events;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;

/// <summary>Groups the collaborators used by workflow sequence execution.</summary>
public sealed class WorkflowServiceDependencies
{
    /// <summary>Gets the action-sequence validator.</summary>
    public required IWorkflowValidator Validator { get; init; }

    /// <summary>Gets the dry-run effect planner.</summary>
    public required IWorkflowEffectPlanner EffectPlanner { get; init; }

    /// <summary>Gets the lifecycle event bus.</summary>
    public required IEventBus EventBus { get; init; }

    /// <summary>Gets the retained workflow trace store.</summary>
    public required IWorkflowTraceStore TraceStore { get; init; }

    /// <summary>Gets the execution time source.</summary>
    public required TimeProvider TimeProvider { get; init; }

    /// <summary>Gets the workflow logger.</summary>
    public required ILogger<WorkflowService> Logger { get; init; }

    internal IAutomationWorkScheduler? WorkScheduler { get; init; }
}

/// <summary>Validates, executes, dry-runs, and traces workflow sequences.</summary>
public partial class WorkflowService : IWorkflowService
{
    private readonly IActionExecutor _actionExecutor;
    private readonly IWorkflowValidator _workflowValidator;
    private readonly IWorkflowEffectPlanner _effectPlanner;
    private readonly IEventBus _eventBus;
    private readonly IWorkflowTraceStore _traceStore;
    private readonly TimeProvider _timeProvider;
    private readonly IAutomationWorkScheduler _workScheduler;
    private readonly ILogger<WorkflowService> _logger;

    /// <summary>Creates the Workflow 2.0 execution service.</summary>
    public WorkflowService(
        IActionExecutor actionExecutor,
        WorkflowServiceDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(actionExecutor);
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(dependencies.Validator);
        ArgumentNullException.ThrowIfNull(dependencies.EffectPlanner);
        ArgumentNullException.ThrowIfNull(dependencies.TraceStore);
        ArgumentNullException.ThrowIfNull(dependencies.TimeProvider);
        ArgumentNullException.ThrowIfNull(dependencies.EventBus);
        ArgumentNullException.ThrowIfNull(dependencies.Logger);
        _actionExecutor = actionExecutor;
        _workflowValidator = dependencies.Validator;
        _effectPlanner = dependencies.EffectPlanner;
        _eventBus = dependencies.EventBus;
        _traceStore = dependencies.TraceStore;
        _timeProvider = dependencies.TimeProvider;
        _workScheduler = dependencies.WorkScheduler ?? new ProductionAutomationWorkScheduler(dependencies.TimeProvider);
        _logger = dependencies.Logger;
    }

    /// <inheritdoc />
    public Task ExecuteAsync(
        Workflow workflow,
        ActionExecutionContext context,
        WorkflowExecutionOptions options = default) =>
        ExecuteAsync(workflow, context, options, CancellationToken.None);

    /// <inheritdoc />
    public async Task ExecuteAsync(
        Workflow workflow,
        ActionExecutionContext context,
        WorkflowExecutionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(context);
        _ = options;

        var project = context.CurrentProject ?? new Project { Workflows = [workflow] };
        var result = await ExecuteAsync(
                new WorkflowExecutionRequest
                {
                    Project = project,
                    Workflow = workflow,
                    Context = context,
                    Mode = WorkflowRunMode.Live
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (result.Status == WorkflowExecutionStatus.Cancelled)
            throw new OperationCanceledException("Workflow execution was cancelled.", cancellationToken);
        if (result.Status is WorkflowExecutionStatus.Failed or WorkflowExecutionStatus.NotStarted)
            throw new InvalidOperationException(result.FailureDetail ?? "Workflow validation or execution failed.");
    }
}
