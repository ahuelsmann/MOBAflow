// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Common.Configuration;

using Domain;

using System.Text.Json;

/// <summary>
/// Immutable captured definitions and private initial state created at the start of one isolated testbench run.
/// </summary>
internal sealed class AutomationCapturedProject
{
    public required Project ClonedProject { get; init; }

    public required InMemoryJourneyCheckpointStore CheckpointStore { get; init; }

    public required AppSettings IsolatedSettings { get; init; }
}

/// <summary>
/// Creates a scenario-free deep clone of a project using canonical Domain JSON serialization and prepares
/// private initial checkpoints and counter configuration without mutating live project objects.
/// </summary>
internal static class AutomationProjectCapture
{
    public static AutomationCapturedProject Capture(
        Project sourceProject,
        AutomationScenario scenario,
        AppSettings? baseSettings = null)
    {
        ArgumentNullException.ThrowIfNull(sourceProject);
        ArgumentNullException.ThrowIfNull(scenario);

        var json = JsonSerializer.Serialize(sourceProject, JsonOptions.Compact);
        var clonedProject = JsonSerializer.Deserialize<Project>(json, JsonOptions.Compact)
            ?? throw new InvalidOperationException("Failed to create an isolated project capture.");
        clonedProject.AutomationScenarios.Clear();

        var checkpointStore = new InMemoryJourneyCheckpointStore();
        var statesByJourney = scenario.InitialState.JourneyStates.ToDictionary(s => s.JourneyId);

        foreach (var journey in clonedProject.Journeys)
        {
            if (!statesByJourney.TryGetValue(journey.Id, out var initial))
            {
                throw new InvalidOperationException($"Missing explicit initial state for journey '{journey.Name}'.");
            }

            journey.IsActive = initial.IsActive;
            if (journey.Stations.Count > 0 && initial.CurrentStopId is { } stopId)
            {
                checkpointStore.Seed(clonedProject.Id, journey.Id, new JourneyRuntimeCheckpoint(stopId, Guid.NewGuid()));
            }
        }

        var isolatedSettings = CreateIsolatedSettings(clonedProject, scenario, baseSettings);

        return new AutomationCapturedProject
        {
            ClonedProject = clonedProject,
            CheckpointStore = checkpointStore,
            IsolatedSettings = isolatedSettings
        };
    }

    private static AppSettings CreateIsolatedSettings(
        Project clonedProject,
        AutomationScenario scenario,
        AppSettings? baseSettings)
    {
        uint maxPort = 0;

        foreach (var seed in scenario.InitialState.CounterSeeds)
        {
            maxPort = Math.Max(maxPort, seed.InPort);
        }

        foreach (var input in scenario.Inputs.OfType<FeedbackSyntheticInput>())
        {
            maxPort = Math.Max(maxPort, input.InPort);
        }

        foreach (var evt in clonedProject.Journeys.SelectMany(j => j.EventPlan.Events))
        {
            maxPort = Math.Max(maxPort, evt.InPort);
        }

        foreach (var rule in clonedProject.LocomotiveWhistleRules)
        {
            if (rule.InPort > 0)
            {
                maxPort = Math.Max(maxPort, (uint)rule.InPort);
            }
        }

        var sourceCounter = baseSettings?.Counter;
        var configuredPorts = sourceCounter is not null ? Math.Max(sourceCounter.CountOfFeedbackPoints, 0) : 0;
        var requiredPorts = checked((int)Math.Max((ulong)configuredPorts, maxPort));

        return new AppSettings
        {
            Counter = new CounterSettings
            {
                CountOfFeedbackPoints = requiredPorts,
                UseTimerFilter = sourceCounter?.UseTimerFilter ?? true,
                TimerIntervalSeconds = sourceCounter?.TimerIntervalSeconds ?? 10.0,
                TargetLapCount = sourceCounter?.TargetLapCount ?? 10
            }
        };
    }
}
