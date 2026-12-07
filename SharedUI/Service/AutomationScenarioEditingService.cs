// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Service;

using Common.Extension;

using Domain;

using Interface;

using System.Text.Json;

using ViewModel;

/// <summary>
/// Provides scenario creation, deep duplication (renewing owned IDs and remapping internal references),
/// explicit initial-state reconciliation, and undoable solution-history CRUD and nested definition mutations.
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
        var usedNames = BuildUsedNameSet(siblingScenarios, excludedScenarioId);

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
    /// Returns whether <paramref name="candidateName"/> conflicts with another scenario in <paramref name="project"/>
    /// (case-insensitive ordinal comparison after trimming) or is blank.
    /// </summary>
    public static bool IsNameInvalidOrDuplicate(Project project, string? candidateName, Guid excludedScenarioId)
    {
        ArgumentNullException.ThrowIfNull(project);
        var trimmed = candidateName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return true;
        }

        return BuildUsedNameSet(project.AutomationScenarios, excludedScenarioId).Contains(trimmed);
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

        if (project.AutomationScenarios.FirstOrDefault(s => s.EditLockPredicate?.Invoke() == true) is { } lockedVm)
        {
            lockedVm.EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            throw new InvalidOperationException("Scenario definitions are locked while a testbench run is active.");
        }

        if (project.Model.AutomationScenarios.Contains(scenario))
        {
            throw new ArgumentException("The scenario is already part of the project.", nameof(scenario));
        }

        var viewModel = ProjectViewModel.CreateAutomationScenarioViewModel(scenario);
        RecordScenarioListEdit(
            session,
            $"{verb} scenario {scenario.Name}",
            project,
            scenario,
            viewModel,
            project.Model.AutomationScenarios.Count,
            project.AutomationScenarios.Count,
            add: true,
            onSaveFailed);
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

        if (scenarioViewModel.EditLockPredicate?.Invoke() == true)
        {
            scenarioViewModel.EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            return false;
        }

        var modelIndex = project.Model.AutomationScenarios.IndexOf(scenarioViewModel.Model);
        var viewIndex = project.AutomationScenarios.IndexOf(scenarioViewModel);
        if (modelIndex < 0 || viewIndex < 0)
        {
            return false;
        }

        RecordScenarioListEdit(
            session,
            $"Delete scenario {scenarioViewModel.Name}",
            project,
            scenarioViewModel.Model,
            scenarioViewModel,
            modelIndex,
            viewIndex,
            add: false,
            onSaveFailed);
        return true;
    }

    /// <summary>Updates whether <paramref name="journeyId"/> is selected in the scenario as one undoable step.</summary>
    public static bool SetJourneySelected(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        Guid journeyId,
        bool isSelected,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            isSelected ? "Select scenario journey" : "Deselect scenario journey",
            model => SetGuidSelection(model.SelectedJourneyIds, journeyId, isSelected),
            onSaveFailed: onSaveFailed);

    /// <summary>Updates whether <paramref name="workflowId"/> is selected in the scenario as one undoable step.</summary>
    public static bool SetWorkflowSelected(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        Guid workflowId,
        bool isSelected,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            isSelected ? "Select scenario workflow" : "Deselect scenario workflow",
            model => SetGuidSelection(model.SelectedWorkflowIds, workflowId, isSelected),
            onSaveFailed: onSaveFailed);

    /// <summary>Adds or updates a counter seed for <paramref name="inPort"/> as one undoable step.</summary>
    public static bool SetCounterSeed(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        uint inPort,
        ulong count,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            $"Set counter seed InPort {inPort}",
            model =>
            {
                var existing = model.InitialState.CounterSeeds.FirstOrDefault(s => s.InPort == inPort);
                if (existing is not null)
                {
                    existing.Count = count;
                }
                else
                {
                    model.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = inPort, Count = count });
                }
            },
            onSaveFailed: onSaveFailed);

    /// <summary>Removes the counter seed for <paramref name="inPort"/> as one undoable step.</summary>
    public static bool RemoveCounterSeed(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        uint inPort,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            $"Remove counter seed InPort {inPort}",
            model =>
            {
                for (var i = model.InitialState.CounterSeeds.Count - 1; i >= 0; i--)
                {
                    if (model.InitialState.CounterSeeds[i].InPort == inPort)
                    {
                        model.InitialState.CounterSeeds.RemoveAt(i);
                    }
                }
            },
            onSaveFailed: onSaveFailed);

    /// <summary>Adds or updates the initial activation and stop state of <paramref name="journeyId"/> as one undoable step.</summary>
    public static bool SetJourneyInitialState(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        Guid journeyId,
        bool isActive,
        Guid? currentStopId,
        int? currentStopIndex,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            "Update journey initial state",
            model =>
            {
                var existing = model.InitialState.JourneyStates.FirstOrDefault(s => s.JourneyId == journeyId);
                if (existing is not null)
                {
                    existing.IsActive = isActive;
                    existing.CurrentStopId = currentStopId;
                    existing.CurrentStopIndex = currentStopIndex;
                }
                else
                {
                    model.InitialState.JourneyStates.Add(new JourneyInitialState
                    {
                        JourneyId = journeyId,
                        IsActive = isActive,
                        CurrentStopId = currentStopId,
                        CurrentStopIndex = currentStopIndex
                    });
                }
            },
            onSaveFailed: onSaveFailed);

    /// <summary>Adds or updates a <see cref="FeedbackSyntheticInput"/> as one undoable step.</summary>
    public static bool AddOrUpdateFeedbackInput(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        FeedbackSyntheticInput input,
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            "Update synthetic input",
            model =>
            {
                var index = -1;
                for (var i = 0; i < model.Inputs.Count; i++)
                {
                    if (model.Inputs[i].Id == input.Id)
                    {
                        index = i;
                        break;
                    }
                }

                if (index >= 0)
                {
                    model.Inputs[index] = input;
                }
                else
                {
                    model.Inputs.Add(input);
                }
            },
            onSaveFailed: onSaveFailed);
    }

    /// <summary>Removes the synthetic input identified by <paramref name="inputId"/> as one undoable step.</summary>
    public static bool RemoveInput(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        Guid inputId,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            "Remove synthetic input",
            model =>
            {
                for (var i = model.Inputs.Count - 1; i >= 0; i--)
                {
                    if (model.Inputs[i].Id == inputId)
                    {
                        model.Inputs.RemoveAt(i);
                    }
                }
            },
            onSaveFailed: onSaveFailed);

    /// <summary>Adds or updates an <see cref="AutomationExpectation"/> as one undoable step.</summary>
    public static bool AddOrUpdateExpectation(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        AutomationExpectation expectation,
        Action<Exception>? onSaveFailed = null)
    {
        ArgumentNullException.ThrowIfNull(expectation);
        return ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            "Update scenario expectation",
            model =>
            {
                var index = -1;
                for (var i = 0; i < model.Expectations.Count; i++)
                {
                    if (model.Expectations[i].Id == expectation.Id)
                    {
                        index = i;
                        break;
                    }
                }

                if (index >= 0)
                {
                    model.Expectations[index] = expectation;
                }
                else
                {
                    model.Expectations.Add(expectation);
                }
            },
            onSaveFailed: onSaveFailed);
    }

    /// <summary>Removes the expectation identified by <paramref name="expectationId"/> as one undoable step.</summary>
    public static bool RemoveExpectation(
        ISolutionSession session,
        Project project,
        AutomationScenarioViewModel scenarioViewModel,
        Guid expectationId,
        Action<Exception>? onSaveFailed = null) =>
        ApplyScenarioMutation(
            session,
            project,
            scenarioViewModel,
            "Remove scenario expectation",
            model =>
            {
                for (var i = model.Expectations.Count - 1; i >= 0; i--)
                {
                    if (model.Expectations[i].Id == expectationId)
                    {
                        model.Expectations.RemoveAt(i);
                    }
                }
            },
            onSaveFailed: onSaveFailed);

    /// <summary>
    /// Applies a structured mutation to <paramref name="scenarioViewModel"/> as exactly one undoable history step
    /// and triggers exactly one save, suppressing duplicate session property-tracking events during wrapper refresh.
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

        if (scenarioViewModel.EditLockPredicate?.Invoke() == true)
        {
            scenarioViewModel.EditBlockedCallback?.Invoke("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            return false;
        }

        var target = scenarioViewModel.Model;
        var originalId = target.Id;
        var originalTrimmedName = target.Name?.Trim() ?? string.Empty;
        var beforeJson = JsonSerializer.Serialize(target, JsonOptions.Compact);

        try
        {
            mutate(target);
        }
        catch
        {
            RestoreFromSnapshot(target, beforeJson);
            using (session.SuppressAutoSave())
            {
                scenarioViewModel.Refresh();
            }

            throw;
        }

        if (target.Id != originalId)
        {
            RestoreFromSnapshot(target, beforeJson);
            using (session.SuppressAutoSave())
            {
                scenarioViewModel.Refresh();
            }

            scenarioViewModel.EditBlockedCallback?.Invoke("scenario.immutable_id", "Scenario identifier cannot be changed.");
            return false;
        }

        var candidateTrimmedName = target.Name?.Trim() ?? string.Empty;
        var nameChanged = !string.Equals(originalTrimmedName, candidateTrimmedName, StringComparison.Ordinal);
        if (nameChanged)
        {
            if (IsNameInvalidOrDuplicate(project, candidateTrimmedName, originalId))
            {
                RestoreFromSnapshot(target, beforeJson);
                using (session.SuppressAutoSave())
                {
                    scenarioViewModel.Refresh();
                }

                scenarioViewModel.EditBlockedCallback?.Invoke(
                    string.IsNullOrWhiteSpace(candidateTrimmedName) ? "scenario.invalid_name" : "scenario.duplicate_name",
                    string.IsNullOrWhiteSpace(candidateTrimmedName)
                        ? "Scenario name must not be empty."
                        : $"Scenario name '{candidateTrimmedName}' already exists in this project.");
                return false;
            }

            target.Name = candidateTrimmedName;
        }

        var afterJson = JsonSerializer.Serialize(target, JsonOptions.Compact);

        if (string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
        {
            return false;
        }

        // Suppress property-driven tracking while syncing the wrapper so Refresh updates bindings and
        // tracked snapshots without recording a duplicate history step or triggering a second save.
        using (session.SuppressAutoSave())
        {
            scenarioViewModel.Refresh();
        }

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

    private static void RecordScenarioListEdit(
        ISolutionSession session,
        string description,
        ProjectViewModel project,
        AutomationScenario model,
        AutomationScenarioViewModel view,
        int modelIndex,
        int viewIndex,
        bool add,
        Action<Exception>? onSaveFailed)
    {
        var projectModel = project.Model;
        var models = projectModel.AutomationScenarios;
        var views = project.AutomationScenarios;

        void Insert()
        {
            if (!models.Contains(model))
            {
                models.Insert(Math.Min(modelIndex, models.Count), model);
            }

            if (!views.Contains(view))
            {
                views.Insert(Math.Min(viewIndex, views.Count), view);
            }
        }

        void Delete()
        {
            views.Remove(view);
            models.Remove(model);
        }

        Action forward = add ? Insert : Delete;
        Action backward = add ? Delete : Insert;

        if (!session.History.IsApplyingHistory)
        {
            using var scope = session.History.BeginScope(description);
            session.History.Record(
                description,
                backward,
                forward,
                () => session.Solution.Projects.Contains(projectModel),
                owner: projectModel);
            forward();
            scope.Complete();
        }
        else
        {
            forward();
        }

        if (!session.IsAutoSaveSuppressed)
        {
            session.NotifyProjectEdited(projectModel);
            session.SaveSolutionInternalAsync().Observe(onSaveFailed);
        }
    }

    private static void SetGuidSelection(System.Collections.ObjectModel.Collection<Guid> ids, Guid id, bool isSelected)
    {
        if (isSelected)
        {
            if (!ids.Contains(id))
            {
                ids.Add(id);
            }
        }
        else
        {
            ids.Remove(id);
        }
    }

    private static HashSet<string> BuildUsedNameSet(IEnumerable<AutomationScenario> scenarios, Guid? excludedScenarioId) =>
        new(
            scenarios
                .Where(s => s is not null && (!excludedScenarioId.HasValue || s.Id != excludedScenarioId.Value))
                .Select(s => s.Name?.Trim() ?? string.Empty)
                .Where(n => !string.IsNullOrWhiteSpace(n)),
            StringComparer.OrdinalIgnoreCase);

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

        target.Id = snapshot.Id;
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
