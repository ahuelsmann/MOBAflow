// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Domain;

using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

/// <summary>
/// Reusable, project-owned automation testbench scenario definition.
/// Contains only serializable configuration, initial state, synthetic inputs, and expectations.
/// </summary>
public sealed class AutomationScenario
{
    /// <summary>Gets or sets the stable scenario identifier.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the human-readable scenario name (unique within its owning project).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets the selected target journey identifiers.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<Guid> SelectedJourneyIds { get; } = [];

    /// <summary>Gets the selected target workflow identifiers.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<Guid> SelectedWorkflowIds { get; } = [];

    /// <summary>Gets or sets the explicit isolated initial state.</summary>
    public AutomationInitialState InitialState { get; set; } = new();

    /// <summary>Gets the synthetic inputs scheduled for the scenario.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<SyntheticInput> Inputs { get; } = [];

    /// <summary>Gets the typed expectations evaluated after execution.</summary>
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<AutomationExpectation> Expectations { get; } = [];

    /// <summary>Gets or sets the finite positive playback speed multiplier (default 1.0).</summary>
    public double PlaybackSpeed { get; set; } = 1.0;

    /// <summary>
    /// Validates structural and project-relative definition constraints on this scenario.
    /// </summary>
    public IReadOnlyList<string> FindDefinitionIssues(
        Project? project = null,
        IReadOnlyCollection<AutomationScenario>? siblingScenarios = null)
    {
        var issues = new List<string>();
        if (Id == Guid.Empty)
        {
            issues.Add("Scenario Id must not be empty.");
        }

        var trimmedName = Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            issues.Add("Scenario Name must not be empty.");
        }

        if (!double.IsFinite(PlaybackSpeed) || PlaybackSpeed <= 0.0)
        {
            issues.Add("PlaybackSpeed must be finite and greater than zero.");
        }

        if (siblingScenarios is not null)
        {
            foreach (var sibling in siblingScenarios)
            {
                if (sibling is null || ReferenceEquals(sibling, this))
                {
                    continue;
                }

                if (sibling.Id == Id)
                {
                    issues.Add($"Duplicate scenario Id {Id}.");
                }

                if (!string.IsNullOrWhiteSpace(trimmedName)
                    && string.Equals(sibling.Name?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add($"Duplicate scenario Name '{trimmedName}'.");
                }
            }
        }

        ValidateDistinctSelections(SelectedJourneyIds, "SelectedJourneyIds", issues);
        ValidateDistinctSelections(SelectedWorkflowIds, "SelectedWorkflowIds", issues);

        if (InitialState is null)
        {
            issues.Add("InitialState must not be null.");
        }
        else
        {
            issues.AddRange(InitialState.FindIssues(project));
        }

        var seenInputIds = new HashSet<Guid>();
        var seenTimeOrderPairs = new HashSet<(long AtTicks, int Order)>();
        foreach (var input in Inputs)
        {
            if (input is null)
            {
                issues.Add("Synthetic inputs must not contain null entries.");
                continue;
            }

            issues.AddRange(input.FindIssues());
            if (input.Id != Guid.Empty && !seenInputIds.Add(input.Id))
            {
                issues.Add($"Duplicate synthetic input Id {input.Id}.");
            }

            if (!seenTimeOrderPairs.Add((input.AtTicks, input.Order)))
            {
                issues.Add($"Duplicate synthetic input (AtTicks={input.AtTicks}, Order={input.Order}) pair.");
            }
        }

        var seenExpectationIds = new HashSet<Guid>();
        var expectationsById = new Dictionary<Guid, AutomationExpectation>();
        foreach (var expectation in Expectations)
        {
            if (expectation is null)
            {
                issues.Add("Expectations must not contain null entries.");
                continue;
            }

            issues.AddRange(expectation.FindIssues());
            if (expectation.Id != Guid.Empty)
            {
                if (!seenExpectationIds.Add(expectation.Id))
                {
                    issues.Add($"Duplicate expectation Id {expectation.Id}.");
                }
                else
                {
                    expectationsById[expectation.Id] = expectation;
                }
            }
        }

        foreach (var group in Expectations.OfType<OrderedGroupExpectation>())
        {
            foreach (var slotId in group.SlotExpectationIds)
            {
                if (!expectationsById.TryGetValue(slotId, out var slotTarget))
                {
                    issues.Add($"OrderedGroupExpectation {group.Id} references unknown slot expectation {slotId}.");
                }
                else if (slotTarget is not (EffectExpectation or InvocationExpectation or StateExpectation { Scope: AutomationStateScope.Transition }))
                {
                    issues.Add($"OrderedGroupExpectation {group.Id} slot {slotId} must reference an effect, invocation, or transition expectation.");
                }
            }
        }

        return issues;
    }

    private static void ValidateDistinctSelections(Collection<Guid> ids, string fieldName, List<string> issues)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id == Guid.Empty)
            {
                issues.Add($"{fieldName} must not contain empty Guids.");
            }
            else if (!seen.Add(id))
            {
                issues.Add($"{fieldName} contains duplicate Guid {id}.");
            }
        }
    }
}
