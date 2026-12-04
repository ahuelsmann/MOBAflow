// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Domain;

using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

/// <summary>
/// Explicit initial count assigned to a single feedback input at the start of an isolated scenario run.
/// </summary>
public sealed class AutomationCounterSeed
{
    /// <summary>Gets or sets the one-based feedback input port.</summary>
    public uint InPort { get; set; }

    /// <summary>Gets or sets the isolated initial count.</summary>
    public ulong Count { get; set; }
}

/// <summary>
/// Explicit initial activation and stop state for one captured journey in a scenario.
/// </summary>
public sealed class JourneyInitialState
{
    /// <summary>Gets or sets the referenced journey identifier.</summary>
    public Guid JourneyId { get; set; }

    /// <summary>Gets or sets whether the journey begins active.</summary>
    public bool IsActive { get; set; }

    /// <summary>Gets or sets the current stop identifier, or <c>null</c> for an empty journey.</summary>
    public Guid? CurrentStopId { get; set; }

    /// <summary>Gets or sets the zero-based current stop index, or <c>null</c> for an empty journey.</summary>
    public int? CurrentStopIndex { get; set; }
}

/// <summary>
/// Explicit initial counters and journey states for an <see cref="AutomationScenario"/>.
/// </summary>
public sealed class AutomationInitialState
{
    /// <summary>Gets the explicit non-zero feedback counter seeds.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<AutomationCounterSeed> CounterSeeds { get; } = [];

    /// <summary>Gets the explicit initial state for every journey in the captured project.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<JourneyInitialState> JourneyStates { get; } = [];

    /// <summary>
    /// Validates structural and project-relative constraints on counter seeds and journey states.
    /// </summary>
    public IReadOnlyList<string> FindIssues(Project? project = null)
    {
        var issues = new List<string>();
        var seenPorts = new HashSet<uint>();
        foreach (var seed in CounterSeeds)
        {
            if (seed is null)
            {
                issues.Add("Counter seeds must not contain null entries.");
                continue;
            }

            if (seed.InPort == 0)
            {
                issues.Add("Counter seed InPort must be greater than zero.");
            }
            else if (!seenPorts.Add(seed.InPort))
            {
                issues.Add($"Duplicate counter seed for InPort {seed.InPort}.");
            }
        }

        var seenJourneys = new HashSet<Guid>();
        foreach (var state in JourneyStates)
        {
            if (state is null)
            {
                issues.Add("Journey states must not contain null entries.");
                continue;
            }

            if (state.JourneyId == Guid.Empty)
            {
                issues.Add("Journey initial state must reference a non-empty JourneyId.");
                continue;
            }

            if (!seenJourneys.Add(state.JourneyId))
            {
                issues.Add($"Duplicate initial state for journey {state.JourneyId}.");
            }

            if (project is null)
            {
                ValidateStandaloneStop(state, issues);
            }
        }

        if (project is not null)
        {
            // Duplicate project journey IDs are reported by the validator; keep the first and fail closed here.
            var journeysById = new Dictionary<Guid, Journey>();
            foreach (var candidate in project.Journeys)
            {
                journeysById.TryAdd(candidate.Id, candidate);
            }

            foreach (var state in JourneyStates)
            {
                if (state is null || state.JourneyId == Guid.Empty)
                {
                    continue;
                }

                if (!journeysById.TryGetValue(state.JourneyId, out var journey))
                {
                    issues.Add($"Journey initial state references unknown journey {state.JourneyId}.");
                    continue;
                }

                ValidateProjectStop(state, journey, issues);
            }

            foreach (var journey in project.Journeys)
            {
                if (!seenJourneys.Contains(journey.Id))
                {
                    issues.Add($"Missing explicit initial state for journey '{journey.Name}' ({journey.Id}).");
                }
            }
        }

        return issues;
    }

    private static void ValidateStandaloneStop(JourneyInitialState state, List<string> issues)
    {
        if (state.CurrentStopId is null && state.CurrentStopIndex is null)
        {
            return;
        }

        if (state.CurrentStopId is null || state.CurrentStopIndex is null)
        {
            issues.Add($"Journey {state.JourneyId} must specify both CurrentStopId and CurrentStopIndex or leave both null.");
            return;
        }

        if (state.CurrentStopId == Guid.Empty || state.CurrentStopIndex < 0)
        {
            issues.Add($"Journey {state.JourneyId} has an invalid CurrentStopId or negative CurrentStopIndex.");
        }
    }

    private static void ValidateProjectStop(JourneyInitialState state, Journey journey, List<string> issues)
    {
        if (journey.Stations.Count == 0)
        {
            if (state.CurrentStopId is not null || state.CurrentStopIndex is not null)
            {
                issues.Add($"Empty journey '{journey.Name}' must leave CurrentStopId and CurrentStopIndex null.");
            }

            return;
        }

        if (state.CurrentStopId is null || state.CurrentStopIndex is null)
        {
            issues.Add($"Nonempty journey '{journey.Name}' must specify both CurrentStopId and CurrentStopIndex.");
            return;
        }

        var index = state.CurrentStopIndex.Value;
        if (index < 0 || index >= journey.Stations.Count || journey.Stations[index].Id != state.CurrentStopId.Value)
        {
            issues.Add($"Journey '{journey.Name}' CurrentStopId and CurrentStopIndex do not resolve to the same stop.");
        }
    }
}
