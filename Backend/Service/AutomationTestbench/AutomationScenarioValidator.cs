// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Domain;

using Interface;

/// <summary>
/// Identifies the explicit execution target requested for an automation scenario run.
/// Isolated execution requires <see cref="IsolatedTestbench"/>; live targets are always rejected before effects.
/// </summary>
public sealed class AutomationExecutionTarget
{
    private AutomationExecutionTarget(bool isIsolated)
    {
        IsIsolated = isIsolated;
    }

    /// <summary>Gets the sole valid target representing isolated synthetic execution.</summary>
    public static AutomationExecutionTarget IsolatedTestbench { get; } = new(isIsolated: true);

    /// <summary>Gets whether this target identifies the isolated synthetic testbench.</summary>
    public bool IsIsolated { get; }

    /// <summary>
    /// Creates a target descriptor representing a live runtime handle, used to test and assert pre-run rejection.
    /// </summary>
    public static AutomationExecutionTarget ForLiveRuntime(object liveRuntime)
    {
        ArgumentNullException.ThrowIfNull(liveRuntime);
        return new AutomationExecutionTarget(isIsolated: false);
    }
}

/// <summary>
/// One structured validation issue detected before isolated scenario graph construction.
/// </summary>
/// <param name="Code">Stable machine-readable issue code.</param>
/// <param name="FieldPath">Field or logical reference path where validation failed.</param>
/// <param name="Message">Operator-readable safe validation message.</param>
public sealed record AutomationValidationIssue(string Code, string FieldPath, string Message);

/// <summary>
/// Outcome returned by <see cref="AutomationScenarioValidator"/>.
/// </summary>
public sealed class AutomationValidationResult
{
    /// <summary>Initializes a new <see cref="AutomationValidationResult"/>.</summary>
    public AutomationValidationResult(IReadOnlyList<AutomationValidationIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        Issues = issues;
    }

    /// <summary>Gets all detected validation issues.</summary>
    public IReadOnlyList<AutomationValidationIssue> Issues { get; }

    /// <summary>Gets whether validation succeeded without errors.</summary>
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Validates isolated target identity, domain definitions, project references, runnable workflow rules,
/// expectation predicates, and shared workflow/action payloads before any runtime graph is built.
/// </summary>
/// <param name="workflowValidator">Shared workflow validator.</param>
public sealed class AutomationScenarioValidator(IWorkflowValidator workflowValidator)
{
    private readonly IWorkflowValidator _workflowValidator = workflowValidator ?? throw new ArgumentNullException(nameof(workflowValidator));

    /// <summary>Initializes a new <see cref="AutomationScenarioValidator"/>.</summary>
    public AutomationScenarioValidator()
        : this(new WorkflowValidator())
    {
    }

    /// <summary>
    /// Validates a scenario definition and target against <paramref name="project"/> without constructing runtime state.
    /// </summary>
    public AutomationValidationResult Validate(
        Project project,
        AutomationScenario scenario,
        object? executionTarget,
        IReadOnlyCollection<AutomationScenario>? siblingScenarios = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scenario);

        var issues = new List<AutomationValidationIssue>();

        if (!ReferenceEquals(executionTarget, AutomationExecutionTarget.IsolatedTestbench))
        {
            issues.Add(new AutomationValidationIssue(
                "target.isolated_required",
                "executionTarget",
                "Automation scenario execution requires an explicit isolated testbench target; live targets are rejected."));
        }

        foreach (var definitionIssue in scenario.FindDefinitionIssues(project, siblingScenarios))
        {
            issues.Add(new AutomationValidationIssue("scenario.definition", "scenario", definitionIssue));
        }

        var journeysById = ToLookup(project.Journeys, j => j.Id, "journey", "project.journeys", issues);
        var workflowsById = ToLookup(project.Workflows, w => w.Id, "workflow", "project.workflows", issues);
        var locomotivesById = ToLookup(project.Locomotives, l => l.Id, "locomotive", "project.locomotives", issues);
        var initialJourneys = (scenario.InitialState?.JourneyStates ?? [])
            .Where(s => s is not null && s.JourneyId != Guid.Empty)
            .GroupBy(s => s.JourneyId)
            .ToDictionary(g => g.Key, g => g.First());

        var selectedJourneyIds = scenario.SelectedJourneyIds.ToHashSet();
        foreach (var journeyId in selectedJourneyIds)
        {
            if (!journeysById.ContainsKey(journeyId))
            {
                issues.Add(new AutomationValidationIssue(
                    "scenario.unknown_journey",
                    "selectedJourneyIds",
                    $"Selected journey {journeyId} does not exist in project."));
            }
        }

        foreach (var workflowId in scenario.SelectedWorkflowIds)
        {
            if (!workflowsById.ContainsKey(workflowId))
            {
                issues.Add(new AutomationValidationIssue(
                    "scenario.unknown_workflow",
                    "selectedWorkflowIds",
                    $"Selected workflow {workflowId} does not exist in project."));
                continue;
            }

            var isRunnableInSelectedActiveJourney = selectedJourneyIds
                .Select(id => journeysById.GetValueOrDefault(id))
                .Where(j => j is not null && initialJourneys.TryGetValue(j.Id, out var state) && state.IsActive)
                .Any(j => j!.EventPlan.Events.Any(evt => evt.Enabled && evt.WorkflowId == workflowId));

            if (!isRunnableInSelectedActiveJourney)
            {
                issues.Add(new AutomationValidationIssue(
                    "scenario.workflow_not_runnable",
                    "selectedWorkflowIds",
                    $"Selected workflow {workflowId} must be assigned to an enabled event entry of a selected, initially active journey."));
            }
        }

        foreach (var journey in project.Journeys)
        {
            foreach (var evt in journey.EventPlan.Events)
            {
                if (evt.WorkflowId is { } wfId && !workflowsById.ContainsKey(wfId))
                {
                    issues.Add(new AutomationValidationIssue(
                        "project.unresolved_journey_workflow",
                        $"journeys[{journey.Id}].eventPlan",
                        $"Journey '{journey.Name}' references unknown workflow {wfId}."));
                }
            }
        }

        var workflowsToValidate = scenario.SelectedWorkflowIds
            .Where(workflowsById.ContainsKey)
            .ToHashSet();

        if (workflowsToValidate.Count > 0)
        {
            var wfValidation = _workflowValidator.Validate(project);
            foreach (var wfIssue in wfValidation.Issues)
            {
                if (workflowsToValidate.Contains(wfIssue.WorkflowId) && wfIssue.Severity == WorkflowValidationSeverity.Error)
                {
                    issues.Add(new AutomationValidationIssue(wfIssue.Code, wfIssue.FieldPath, wfIssue.Message));
                }
            }
        }

        foreach (var expectation in scenario.Expectations.Where(e => e is not null))
        {
            ValidateExpectation(expectation, project, journeysById, workflowsById, locomotivesById, issues);
        }

        return new AutomationValidationResult(issues);
    }

    private static Dictionary<Guid, T> ToLookup<T>(
        IEnumerable<T> items,
        Func<T, Guid> idSelector,
        string kind,
        string fieldPath,
        List<AutomationValidationIssue> issues)
    {
        var lookup = new Dictionary<Guid, T>();
        foreach (var item in items)
        {
            var id = idSelector(item);
            if (!lookup.TryAdd(id, item))
            {
                issues.Add(new AutomationValidationIssue(
                    "project.duplicate_id",
                    fieldPath,
                    $"Project contains more than one {kind} with Id {id}."));
            }
        }

        return lookup;
    }

    private static void ValidateExpectation(
        AutomationExpectation expectation,
        Project project,
        IReadOnlyDictionary<Guid, Journey> journeysById,
        IReadOnlyDictionary<Guid, Workflow> workflowsById,
        IReadOnlyDictionary<Guid, Locomotive> locomotivesById,
        List<AutomationValidationIssue> issues)
    {
        switch (expectation)
        {
            case EffectExpectation effect:
                ValidateEffectExpectation(effect, project, journeysById, workflowsById, locomotivesById, issues);
                break;

            case InvocationExpectation invocation:
                ValidateInvocationExpectation(invocation, journeysById, workflowsById, issues);
                break;

            case StateExpectation state:
                ValidateStateExpectation(state, journeysById, issues);
                break;

            case AbsenceExpectation absence when absence.Target is not null:
                ValidateExpectation(absence.Target, project, journeysById, workflowsById, locomotivesById, issues);
                break;
        }
    }

    private static void ValidateEffectExpectation(
        EffectExpectation effect,
        Project project,
        IReadOnlyDictionary<Guid, Journey> journeysById,
        IReadOnlyDictionary<Guid, Workflow> workflowsById,
        IReadOnlyDictionary<Guid, Locomotive> locomotivesById,
        List<AutomationValidationIssue> issues)
    {
        if (effect.WorkflowId is { } wfId && !workflowsById.ContainsKey(wfId))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_workflow", "expectations.workflowId", $"Effect expectation references unknown workflow {wfId}."));
        }

        if (effect.ActionId is { } actionId)
        {
            var actionFound = effect.WorkflowId is { } targetWfId && workflowsById.TryGetValue(targetWfId, out var wf)
                ? wf.Actions.Any(a => a.Id == actionId)
                : project.Workflows.Any(candidate => candidate.Actions.Any(a => a.Id == actionId));
            if (!actionFound)
            {
                issues.Add(new AutomationValidationIssue("expectation.unknown_action", "expectations.actionId", $"Effect expectation references unknown action {actionId}."));
            }
        }

        if (effect.JourneyId is { } journeyId && !journeysById.ContainsKey(journeyId))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_journey", "expectations.journeyId", $"Effect expectation references unknown journey {journeyId}."));
        }

        if (effect.LocomotiveId is { } locoId && !locomotivesById.ContainsKey(locoId))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_locomotive", "expectations.locomotiveId", $"Effect expectation references unknown locomotive {locoId}."));
        }

        ValidateEffectFieldLegality(effect, issues);
    }

    private static void ValidateEffectFieldLegality(EffectExpectation effect, List<AutomationValidationIssue> issues)
    {
        if ((effect.Speed is not null || effect.Direction is not null)
            && effect.Kind is not (AutomationEffectKind.Command or AutomationEffectKind.Drive))
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.speed", $"Speed/Direction fields are invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.FunctionIndex is not null && effect.Kind is not (AutomationEffectKind.Function or AutomationEffectKind.Whistle))
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.functionIndex", $"FunctionIndex field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.SignalAspect is not null && effect.Kind != AutomationEffectKind.SignalAspect)
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.signalAspect", $"SignalAspect field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.TextContains is not null && effect.Kind != AutomationEffectKind.Announcement)
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.textContains", $"TextContains field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.PathContains is not null && effect.Kind is not (AutomationEffectKind.Audio or AutomationEffectKind.Script))
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.pathContains", $"PathContains field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.DisplayDeviceId is not null && effect.Kind != AutomationEffectKind.Display)
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.displayDeviceId", $"DisplayDeviceId field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.TargetStationId is not null && effect.Kind != AutomationEffectKind.ChangeJourneyStop)
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.targetStationId", $"TargetStationId field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.Address is not null
            && effect.Kind is not (AutomationEffectKind.Command
                or AutomationEffectKind.Drive
                or AutomationEffectKind.Function
                or AutomationEffectKind.Turnout
                or AutomationEffectKind.SignalAspect
                or AutomationEffectKind.Whistle))
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.address", $"Address field is invalid for effect kind '{effect.Kind}'."));
        }

        if (effect.LocomotiveId is not null
            && effect.Kind is not (AutomationEffectKind.Command
                or AutomationEffectKind.Drive
                or AutomationEffectKind.Function
                or AutomationEffectKind.Whistle))
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.locomotiveId", $"LocomotiveId field is invalid for effect kind '{effect.Kind}'."));
        }
    }

    private static void ValidateInvocationExpectation(
        InvocationExpectation invocation,
        IReadOnlyDictionary<Guid, Journey> journeysById,
        IReadOnlyDictionary<Guid, Workflow> workflowsById,
        List<AutomationValidationIssue> issues)
    {
        if (invocation.WorkflowId is { } wfId && !workflowsById.ContainsKey(wfId))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_workflow", "expectations.workflowId", $"Invocation expectation references unknown workflow {wfId}."));
        }

        if (invocation.JourneyId is { } journeyId && !journeysById.ContainsKey(journeyId))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_journey", "expectations.journeyId", $"Invocation expectation references unknown journey {journeyId}."));
        }
    }

    private static void ValidateStateExpectation(
        StateExpectation state,
        IReadOnlyDictionary<Guid, Journey> journeysById,
        List<AutomationValidationIssue> issues)
    {
        if (state.TargetKind == AutomationStateTargetKind.Counter)
        {
            if (state.JourneyId is not null
                || state.ExpectedIsActive is not null
                || state.ExpectedCurrentStopId is not null
                || state.ExpectedCurrentStopIndex is not null)
            {
                issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.state", "Counter StateExpectation cannot specify journey state fields."));
            }

            return;
        }

        if (state.InPort is not null || state.ExpectedCount is not null)
        {
            issues.Add(new AutomationValidationIssue("expectation.illegal_field", "expectations.state", "Journey StateExpectation cannot specify counter state fields."));
        }

        if (state.JourneyId is not { } journeyId)
        {
            return;
        }

        if (!journeysById.TryGetValue(journeyId, out var journey))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_journey", "expectations.journeyId", $"State expectation references unknown journey {journeyId}."));
            return;
        }

        if (journey.Stations.Count == 0)
        {
            if (state.ExpectedCurrentStopId is not null || state.ExpectedCurrentStopIndex is not null)
            {
                issues.Add(new AutomationValidationIssue("expectation.invalid_stop", "expectations.expectedCurrentStopId", $"Empty journey '{journey.Name}' cannot assert a non-null stop."));
            }

            return;
        }

        if (state.ExpectedCurrentStopIndex is { } idx && (idx < 0 || idx >= journey.Stations.Count))
        {
            issues.Add(new AutomationValidationIssue("expectation.invalid_stop_index", "expectations.expectedCurrentStopIndex", $"Stop index {idx} is out of range for journey '{journey.Name}'."));
        }

        if (state.ExpectedCurrentStopId is { } sid && journey.Stations.All(s => s.Id != sid))
        {
            issues.Add(new AutomationValidationIssue("expectation.unknown_stop", "expectations.expectedCurrentStopId", $"Stop {sid} does not belong to journey '{journey.Name}'."));
        }

        if (state.ExpectedCurrentStopIndex is { } bothIdx && state.ExpectedCurrentStopId is { } bothId
            && bothIdx >= 0 && bothIdx < journey.Stations.Count && journey.Stations[bothIdx].Id != bothId)
        {
            issues.Add(new AutomationValidationIssue("expectation.mismatched_stop", "expectations.expectedCurrentStopId", $"Stop index {bothIdx} does not match stop {bothId} on journey '{journey.Name}'."));
        }
    }
}
