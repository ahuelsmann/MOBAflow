// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using Common.Extension;

using Desktop.Service;

using Domain;

using Interface;

using System.Text.Json;

using ViewModel;

/// <summary>
/// Provides scenario creation, deep duplication (renewing owned IDs and remapping internal references),
/// explicit initial-state reconciliation, and undoable solution-history CRUD operations.
/// </summary>
public sealed class AutomationScenarioEditingService
{
    /// <summary>
    /// Generates a trimmed project-unique scenario name (case-insensitive ordinal comparison).
    /// </summary>
    public static string CreateUniqueName(
        Project project,
        string baseName,
        Guid? excludedScenarioId = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        return CreateUniqueName(project.AutomationScenarios, baseName, excludedScenarioId);
    }

    /// <summary>
    /// Generates a trimmed unique scenario name across <paramref name="siblingScenarios"/>.
    /// </summary>
    public static string CreateUniqueName(
        IEnumerable<AutomationScenario> siblingScenarios,
        string baseName,
        Guid? excludedScenarioId = null)
    {
        ArgumentNullException.ThrowIfNull(siblingScenarios);

        var trimmedBase = string.IsNullOrWhiteSpace(baseName) ? "New Scenario" : baseName.Trim();
        var usedNames = new HashSet<string>(
            siblingScenarios
                .Where(s => s is not null && (!excludedScenarioId.HasValue || s.Id != excludedScenarioId.Value))
                .Select(s => s.Name?.Trim() ?? string.Empty)
                .Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

        if (!usedNames.Contains(trimmedBase))
        {
            return trimmedBase;
        }

        var suffix = 2;
        while (true)
        {
            var candidate = $"{trimmedBase} {suffix++}";
            if (!usedNames.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// Creates a structurally valid default <see cref="AutomationScenario"/> for <paramref name="project"/>
    /// with explicit initial journey states (all inactive, stop 0 for non-empty journeys, null for empty journeys).
    /// </summary>
    public static AutomationScenario CreateDefaultScenario(Project project, string? baseName = null)
    {
        ArgumentNullException.ThrowIfNull(project);

        var scenario = new AutomationScenario
        {
            Id = Guid.NewGuid(),
            Name = CreateUniqueName(project, baseName ?? "New Scenario"),
            PlaybackSpeed = 1.0
        };

        foreach (var journey in project.Journeys)
        {
            scenario.InitialState.JourneyStates.Add(CreateDefaultJourneyState(journey));
        }

        return scenario;
    }

    /// <summary>
    /// Deeply duplicates <paramref name="source"/> using canonical Domain JSON serialization:
    /// assigns fresh scenario, input, expectation, and nested absence-target identifiers;
    /// remaps <see cref="OrderedGroupExpectation.SlotExpectationIds"/> to the new expectation identifiers;
    /// preserves project references; shares no mutable lists; and assigns a unique copy name.
    /// </summary>
    public static AutomationScenario Duplicate(
        AutomationScenario source,
        Project? project = null,
        IReadOnlyCollection<AutomationScenario>? siblingScenarios = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        var json = JsonSerializer.Serialize(source, JsonOptions.Compact);
        var copy = JsonSerializer.Deserialize<AutomationScenario>(json, JsonOptions.Compact)
            ?? throw new InvalidOperationException("Failed to deep-duplicate automation scenario.");

        copy.Id = Guid.NewGuid();

        var copyBaseName = string.IsNullOrWhiteSpace(source.Name)
            ? "Scenario Copy"
            : $"{source.Name.Trim()} Copy";

        var siblings = siblingScenarios ?? project?.AutomationScenarios;
        copy.Name = siblings is not null
            ? CreateUniqueName(siblings, copyBaseName)
            : copyBaseName;

        foreach (var input in copy.Inputs)
        {
            if (input is not null)
            {
                input.Id = Guid.NewGuid();
            }
        }

        var expectationIdMap = new Dictionary<Guid, Guid>();
        foreach (var expectation in copy.Expectations)
        {
            if (expectation is null)
            {
                continue;
            }

            var oldId = expectation.Id;
            var newId = Guid.NewGuid();
            expectation.Id = newId;

            if (oldId != Guid.Empty)
            {
                expectationIdMap[oldId] = newId;
            }

            if (expectation is AbsenceExpectation { Target: { } target })
            {
                target.Id = Guid.NewGuid();
            }
        }

        foreach (var group in copy.Expectations.OfType<OrderedGroupExpectation>())
        {
            for (var index = 0; index < group.SlotExpectationIds.Count; index++)
            {
                var oldSlotId = group.SlotExpectationIds[index];
                if (expectationIdMap.TryGetValue(oldSlotId, out var newSlotId))
                {
                    group.SlotExpectationIds[index] = newSlotId;
                }
            }
        }

        return copy;
    }

    /// <summary>
    /// Explicitly reconciles <paramref name="scenario"/> initial journey states against <paramref name="project"/>
    /// without inferring runtime state during execution.
    /// </summary>
    public static bool ReconcileInitialState(AutomationScenario scenario, Project project)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(project);

        var changed = false;
        var journeysById = new Dictionary<Guid, Journey>();
        foreach (var journey in project.Journeys)
        {
            journeysById.TryAdd(journey.Id, journey);
        }

        var existingByJourneyId = new Dictionary<Guid, JourneyInitialState>();
        for (var i = scenario.InitialState.JourneyStates.Count - 1; i >= 0; i--)
        {
            var state = scenario.InitialState.JourneyStates[i];
            if (state is null || !journeysById.ContainsKey(state.JourneyId) || !existingByJourneyId.TryAdd(state.JourneyId, state))
            {
                scenario.InitialState.JourneyStates.RemoveAt(i);
                changed = true;
            }
        }

        foreach (var journey in project.Journeys)
        {
            if (!existingByJourneyId.TryGetValue(journey.Id, out var state))
            {
                scenario.InitialState.JourneyStates.Add(CreateDefaultJourneyState(journey));
                changed = true;
                continue;
            }

            if (journey.Stations.Count == 0)
            {
                if (state.CurrentStopId is not null || state.CurrentStopIndex is not null)
                {
                    state.CurrentStopId = null;
                    state.CurrentStopIndex = null;
                    changed = true;
                }

                continue;
            }

            var matchingIndex = state.CurrentStopId is { } stopId
                ? FindStopIndex(journey, stopId)
                : -1;

            if (matchingIndex >= 0)
            {
                if (state.CurrentStopIndex != matchingIndex)
                {
                    state.CurrentStopIndex = matchingIndex;
                    changed = true;
                }
            }
            else if (state.CurrentStopIndex is { } idx && idx >= 0 && idx < journey.Stations.Count)
            {
                state.CurrentStopId = journey.Stations[idx].Id;
                changed = true;
            }
            else
            {
                state.CurrentStopId = journey.Stations[0].Id;
                state.CurrentStopIndex = 0;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Appends <paramref name="scenario"/> to <paramref name="project"/> as one undoable history step and saves once.
    /// </summary>
    public static AutomationScenarioViewModel AddScenario(
        ISolutionSession session,
        ProjectViewModel project,
        AutomationScenario scenario,
        string verb = "Add",
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scenario);

        var viewModel = ProjectViewModel.CreateAutomationScenarioViewModel(scenario);
        SolutionHistoryEdits.Add(
            session,
            $"{verb} scenario {scenario.Name}",
            project.Model,
            project.Model.AutomationScenarios,
            project.AutomationScenarios,
            scenario,
            viewModel,
            onSaveFailed: onSaveFailed);
        return viewModel;
    }

    /// <summary>
    /// Deep-duplicates <paramref name="source"/> and appends the duplicate to <paramref name="project"/> as one undoable step.
    /// </summary>
    public static AutomationScenarioViewModel DuplicateScenario(
        ISolutionSession session,
        ProjectViewModel project,
        AutomationScenario source,
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(source);

        var duplicate = Duplicate(source, project.Model);
        return AddScenario(session, project, duplicate, "Duplicate", onSaveFailed);
    }

    /// <summary>
    /// Deletes <paramref name="scenarioViewModel"/> from <paramref name="project"/> as one undoable step and saves once.
    /// </summary>
    public static bool DeleteScenario(
        ISolutionSession session,
        ProjectViewModel project,
        AutomationScenarioViewModel scenarioViewModel,
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scenarioViewModel);

        return SolutionHistoryEdits.Remove(
            session,
            $"Delete scenario {scenarioViewModel.Name}",
            project.Model,
            project.Model.AutomationScenarios,
            project.AutomationScenarios,
            scenarioViewModel.Model,
            scenarioViewModel,
            onSaveFailed: onSaveFailed);
    }

    /// <summary>
    /// Applies a structured mutation to <paramref name="scenarioViewModel"/> as one undoable history step and saves once.
    /// </summary>
    public static bool ApplyScenarioMutation(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        string description,
        Action<AutomationScenario> mutate,
        string? coalesceKey = null,
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scenarioViewModel);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(mutate);

        var target = scenarioViewModel.Model;
        var beforeJson = JsonSerializer.Serialize(target, JsonOptions.Compact);
        mutate(target);
        var afterJson = JsonSerializer.Serialize(target, JsonOptions.Compact);

        if (string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
        {
            return false;
        }

        scenarioViewModel.Refresh();

        if (!session.History.IsApplyingHistory)
        {
            session.History.Record(
                description,
                undo: () =>
                {
                    RestoreFromSnapshot(target, beforeJson);
                    scenarioViewModel.Refresh();
                },
                redo: () =>
                {
                    RestoreFromSnapshot(target, afterJson);
                    scenarioViewModel.Refresh();
                },
                canApply: () => session.Solution.Projects.Contains(project) && project.AutomationScenarios.Contains(target),
                coalesceKey: coalesceKey,
                owner: project);
        }

        if (!session.IsAutoSaveSuppressed)
        {
            session.NotifyProjectEdited(project);
            session.SaveSolutionInternalAsync().Observe(onSaveFailed);
        }

        return true;
    }

    private static JourneyInitialState CreateDefaultJourneyState(Journey journey) =>
        journey.Stations.Count > 0
            ? new JourneyInitialState
            {
                JourneyId = journey.Id,
                IsActive = false,
                CurrentStopId = journey.Stations[0].Id,
                CurrentStopIndex = 0
            }
            : new JourneyInitialState
            {
                JourneyId = journey.Id,
                IsActive = false,
                CurrentStopId = null,
                CurrentStopIndex = null
            };

    private static int FindStopIndex(Journey journey, Guid stopId)
    {
        for (var i = 0; i < journey.Stations.Count; i++)
        {
            if (journey.Stations[i].Id == stopId)
            {
                return i;
            }
        }

        return -1;
    }

    private static void RestoreFromSnapshot(AutomationScenario target, string json)
    {
        var snapshot = JsonSerializer.Deserialize<AutomationScenario>(json, JsonOptions.Compact)
            ?? throw new InvalidOperationException("Failed to deserialize automation scenario snapshot.");

        target.Name = snapshot.Name;
        target.PlaybackSpeed = snapshot.PlaybackSpeed;

        target.SelectedJourneyIds.Clear();
        foreach (var id in snapshot.SelectedJourneyIds)
        {
            target.SelectedJourneyIds.Add(id);
        }

        target.SelectedWorkflowIds.Clear();
        foreach (var id in snapshot.SelectedWorkflowIds)
        {
            target.SelectedWorkflowIds.Add(id);
        }

        target.InitialState = snapshot.InitialState;

        target.Inputs.Clear();
        foreach (var input in snapshot.Inputs)
        {
            target.Inputs.Add(input);
        }

        target.Expectations.Clear();
        foreach (var expectation in snapshot.Expectations)
        {
            target.Expectations.Add(expectation);
        }
    }
}
