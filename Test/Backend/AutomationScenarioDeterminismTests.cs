// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioDeterminismTests
{
    private static readonly double[] VariedSpeeds = [0.25, 0.5, 1.0, 1.5, 2.0, 4.0, 8.0, 25.0, 100.0, 1000.0];

    [Test]
    public static async Task TenRunsAcrossVariedSpeeds_ProduceIdenticalNormalizedTracesSnapshotsAndCoalescedWhistles()
    {
        var (project, scenario, ids) = CreateComplexDeterminismScenario();
        var observedWallDelays = new List<TimeSpan>();
        var pacer = new AutomationPlaybackPacer((delay, _) =>
        {
            observedWallDelays.Add(delay);
            return Task.CompletedTask;
        });
        var service = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);

        var normalizedTraces = new List<IReadOnlyList<NormalizedTraceEntry>>();
        var runIds = new HashSet<Guid>();
        AutomationRunResult? baseline = null;

        foreach (var speed in VariedSpeeds)
        {
            scenario.PlaybackSpeed = speed;
            var control = await service.PlayAsync(new AutomationRunRequest
            {
                Project = project,
                Scenario = scenario,
                ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
                BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
            }).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(control.Accepted, Is.True);
                Assert.That(control.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            }
            var result = control.RunResult!;
            runIds.Add(result.RunId);
            baseline ??= result;

            var normalized = NormalizeTrace(result.Trace);
            normalizedTraces.Add(normalized);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.InitialState.Counters, Is.EqualTo(baseline.InitialState.Counters));
                Assert.That(result.InitialState.Journeys, Is.EqualTo(baseline.InitialState.Journeys));
                Assert.That(result.FinalState.Counters, Is.EqualTo(baseline.FinalState.Counters));
                Assert.That(result.FinalState.Journeys, Is.EqualTo(baseline.FinalState.Journeys));
                Assert.That(normalized, Is.EqualTo(normalizedTraces[0]));
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runIds, Has.Count.EqualTo(10));
            Assert.That(observedWallDelays, Is.Not.Empty);
        }

        var trace = baseline!.Trace;
        var deliveredInputs = trace.Entries
            .Where(e => e.Kind == AutomationTraceEntryKind.InputDelivered)
            .Select(e => e.InputId!.Value)
            .ToArray();
        var announcements = trace.RecordedEffects
            .Where(e => e.Kind == AutomationEffectKind.Announcement)
            .ToArray();
        var whistleEffects = trace.RecordedEffects
            .Where(e => e.Kind == AutomationEffectKind.Whistle)
            .ToArray();
        var j1SecondStart = trace.Entries.First(e => e.Kind == AutomationTraceEntryKind.WorkflowInvoked && e.WorkflowId == ids.WfJ1SecondId);
        var j1FirstComplete = trace.Entries.First(e => e.Kind == AutomationTraceEntryKind.WorkflowCompleted && e.WorkflowId == ids.WfJ1FirstId);
        var j2Complete = trace.Entries.First(e => e.Kind == AutomationTraceEntryKind.WorkflowCompleted && e.WorkflowId == ids.WfJ2Id);

        using (Assert.EnterMultipleScope())
        {
            // Explicit equal-time input order at t=0 (Order 0 before Order 1), then t=50ms input.
            Assert.That(deliveredInputs, Is.EqualTo(new[] { ids.InputZeroOrderZeroId, ids.InputZeroOrderOneId, ids.InputFiftyMsId }));

            // Independent journeys: J2 (40ms) finishes before J1-First (150ms) and J1-Second runs after J1-First (source FIFO).
            Assert.That(j2Complete.Sequence, Is.LessThan(j1FirstComplete.Sequence));
            Assert.That(j1FirstComplete.Sequence, Is.LessThan(j1SecondStart.Sequence));

            // J1-First moved stop from Stop A (index 0) to Stop B (index 1); J1-Second sees Stop B (station index 2).
            Assert.That(announcements, Has.Length.EqualTo(1));
            Assert.That(announcements[0].RenderedText, Does.Contain("Stop B"));
            Assert.That(announcements[0].StationIndex, Is.EqualTo(2));

            // Coalesced whistle: Rule 1 turns ON at t=0, Rule 2 extends OFF to t=230ms with both contributors retained.
            Assert.That(whistleEffects, Has.Length.EqualTo(2));
            Assert.That(whistleEffects[0].IsOn, Is.True);
            Assert.That(whistleEffects[1].IsOn, Is.False);
            Assert.That(whistleEffects[1].ContributingRuleIds, Is.EqualTo(new[] { ids.WhistleRule1Id, ids.WhistleRule2Id }));
            Assert.That(whistleEffects[1].ContributingInputIds, Is.EqualTo(new[] { ids.InputZeroOrderZeroId, ids.InputFiftyMsId }));
        }
    }

    [Test]
    public static async Task PlaybackSpeed_ScalesOnlyWallDelaysWithoutAlteringVirtualTimestamps()
    {
        var (project, scenario, _) = CreateComplexDeterminismScenario();
        var delaysAtHalfSpeed = new List<TimeSpan>();
        var delaysAtDoubleSpeed = new List<TimeSpan>();

        var halfService = new AutomationTestbenchService(
            new AutomationScenarioValidator(),
            new AutomationPlaybackPacer((d, _) => { delaysAtHalfSpeed.Add(d); return Task.CompletedTask; }));
        var doubleService = new AutomationTestbenchService(
            new AutomationScenarioValidator(),
            new AutomationPlaybackPacer((d, _) => { delaysAtDoubleSpeed.Add(d); return Task.CompletedTask; }));

        scenario.PlaybackSpeed = 0.5;
        var halfResult = await halfService.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        scenario.PlaybackSpeed = 2.0;
        var doubleResult = await doubleService.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(delaysAtHalfSpeed.Sum(d => d.Ticks), Is.EqualTo(delaysAtDoubleSpeed.Sum(d => d.Ticks) * 4));
            Assert.That(
                halfResult.RunResult!.Trace.Entries.Select(e => e.VirtualTicks).ToArray(),
                Is.EqualTo(doubleResult.RunResult!.Trace.Entries.Select(e => e.VirtualTicks).ToArray()));
            Assert.That(
                NormalizeTrace(halfResult.RunResult.Trace),
                Is.EqualTo(NormalizeTrace(doubleResult.RunResult.Trace)));
        }
    }

    [Test]
    public static async Task DelayedCoalescedWhistle_IgnoresInvalidRulesAndAttributesBothActiveContributors()
    {
        var loco = new Locomotive { Name = "BR 218", DigitalAddress = 7 };
        var validRule1 = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 20,
            ActiveDurationMilliseconds = 100,
            Enabled = true
        };
        var validRule2 = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 2,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 150,
            Enabled = true
        };
        var invalidZeroDurationRule = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 0,
            Enabled = true
        };

        var project = new Project
        {
            Name = "DelayedWhistleProject",
            Locomotives = [loco],
            LocomotiveWhistleRules = [validRule1, validRule2, invalidZeroDurationRule]
        };

        var input1 = new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true };
        var input2 = new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(50).Ticks, Order = 0, InPort = 2, IsActive = true };

        var scenario = new AutomationScenario { Name = "DelayedWhistleScenario" };
        scenario.Inputs.Add(input1);
        scenario.Inputs.Add(input2);

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var whistleEffects = result.Trace.RecordedEffects
            .Where(e => e.Kind == AutomationEffectKind.Whistle)
            .ToArray();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(whistleEffects, Has.Length.EqualTo(2));
            Assert.That(whistleEffects[0].IsOn, Is.True);
            Assert.That(whistleEffects[0].ContributingRuleIds, Is.EqualTo(new[] { validRule1.Id }));
            Assert.That(whistleEffects[0].ContributingInputIds, Is.EqualTo(new[] { input1.Id }));
            Assert.That(whistleEffects[1].IsOn, Is.False);
            Assert.That(whistleEffects[1].ContributingRuleIds, Is.EqualTo(new[] { validRule1.Id, validRule2.Id }));
            Assert.That(whistleEffects[1].ContributingInputIds, Is.EqualTo(new[] { input1.Id, input2.Id }));
        }
    }

    [Test]
    public static async Task RecordingWhistleGateway_DelayedTriggerAcrossPulseOff_RetainsContributorForSubsequentOn()
    {
        var clock = new VirtualAutomationClock();
        var recorder = new AutomationTraceRecorder(clock);
        var loco = new Locomotive { Name = "BR 218", DigitalAddress = 7 };
        var immediateRule = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 500,
            Enabled = true
        };
        var delayedRule = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 2,
            FunctionIndex = 2,
            DelayMilliseconds = 1_000,
            ActiveDurationMilliseconds = 500,
            Enabled = true
        };
        var project = new Project
        {
            Name = "DelayedWhistleIsolation",
            Locomotives = [loco],
            LocomotiveWhistleRules = [immediateRule, delayedRule]
        };

        var gateway = new RecordingLocomotiveFunctionCommandGateway(recorder, project, clock);
        var input1 = Guid.NewGuid();
        var input2 = Guid.NewGuid();

        gateway.RecordFeedbackTrigger(input1, inPort: 1);
        await gateway.SetFunctionAsync(7, 2, isOn: true).ConfigureAwait(false);

        clock.AdvanceTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(100));
        gateway.RecordFeedbackTrigger(input2, inPort: 2);

        clock.AdvanceTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(500));
        await gateway.SetFunctionAsync(7, 2, isOn: false).ConfigureAwait(false);

        clock.AdvanceTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(1_100));
        await gateway.SetFunctionAsync(7, 2, isOn: true).ConfigureAwait(false);

        clock.AdvanceTo(VirtualAutomationClock.EpochUtc.AddMilliseconds(1_600));
        await gateway.SetFunctionAsync(7, 2, isOn: false).ConfigureAwait(false);

        var effects = recorder.Snapshot().RecordedEffects;
        Assert.That(effects, Has.Count.EqualTo(4));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(effects[0].IsOn, Is.True);
            Assert.That(effects[0].ContributingRuleIds, Is.EqualTo(new[] { immediateRule.Id }));
            Assert.That(effects[0].ContributingInputIds, Is.EqualTo(new[] { input1 }));

            Assert.That(effects[1].IsOn, Is.False);
            Assert.That(effects[1].ContributingRuleIds, Is.EqualTo(new[] { immediateRule.Id }));
            Assert.That(effects[1].ContributingInputIds, Is.EqualTo(new[] { input1 }));

            Assert.That(effects[2].IsOn, Is.True);
            Assert.That(effects[2].ContributingRuleIds, Is.EqualTo(new[] { delayedRule.Id }));
            Assert.That(effects[2].ContributingInputIds, Is.EqualTo(new[] { input2 }));

            Assert.That(effects[3].IsOn, Is.False);
            Assert.That(effects[3].ContributingRuleIds, Is.EqualTo(new[] { delayedRule.Id }));
            Assert.That(effects[3].ContributingInputIds, Is.EqualTo(new[] { input2 }));
        }
    }

    private static List<NormalizedTraceEntry> NormalizeTrace(AutomationTrace trace)
    {
        var correlationMap = new Dictionary<Guid, int>();
        var result = new List<NormalizedTraceEntry>(trace.Entries.Count);

        foreach (var entry in trace.Entries)
        {
            var normalizedCorr = 0;
            if (entry.CorrelationId != Guid.Empty)
            {
                if (!correlationMap.TryGetValue(entry.CorrelationId, out normalizedCorr))
                {
                    normalizedCorr = correlationMap.Count + 1;
                    correlationMap[entry.CorrelationId] = normalizedCorr;
                }
            }

            result.Add(new NormalizedTraceEntry(
                entry.Sequence,
                entry.VirtualTicks,
                entry.TimestampUtc,
                normalizedCorr,
                entry.Kind,
                entry.InputId,
                entry.InPort,
                entry.InputIsActive,
                entry.CounterValue,
                entry.JourneyId,
                entry.WorkflowId,
                entry.ActionId,
                entry.TransitionKind,
                entry.StationIndex,
                entry.StationId,
                entry.JourneyIsActive,
                entry.WorkflowKind,
                entry.Effect is null ? null : NormalizedEffect.From(entry.Effect)));
        }

        return result;
    }

    private static (Project Project, AutomationScenario Scenario, DeterminismIds Ids) CreateComplexDeterminismScenario()
    {
        var stopA = new Station { Name = "Stop A" };
        var stopB = new Station { Name = "Stop B" };
        var loco = new Locomotive { Name = "BR 218", DigitalAddress = 7 };

        var wfJ1First = new Workflow
        {
            Name = "J1-First",
            Actions =
            [
                new WorkflowAction { Name = "J1-Step1", Type = ActionType.Command, DelayAfterMs = 60, Command = new() { BytesBase64 = "BAAQAA==" } },
                new WorkflowAction { Name = "J1-Move", Type = ActionType.ChangeJourneyStop, DelayAfterMs = 90, ChangeJourneyStop = new() { MoveToNextStop = true } }
            ]
        };
        var wfJ1Second = new Workflow
        {
            Name = "J1-Second",
            Actions =
            [
                new WorkflowAction { Name = "J1-Announce", Type = ActionType.Announcement, Announcement = new() { Message = "At {StationName}" } }
            ]
        };
        var wfJ2 = new Workflow
        {
            Name = "J2-Fast",
            Actions =
            [
                new WorkflowAction { Name = "J2-Cmd", Type = ActionType.Command, DelayAfterMs = 40, Command = new() { BytesBase64 = "BAAaAA==" } }
            ]
        };

        var journey1 = new Journey
        {
            Name = "Journey1",
            Stations = [stopA, stopB]
        };
        journey1.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfJ1First.Id });
        journey1.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfJ1Second.Id });

        var journey2 = new Journey { Name = "Journey2" };
        journey2.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfJ2.Id });

        var rule1 = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 120,
            Enabled = true
        };
        var rule2 = new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 2,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 180,
            Enabled = true
        };

        var project = new Project
        {
            Name = "DeterminismProject",
            Locomotives = [loco],
            Workflows = [wfJ1First, wfJ1Second, wfJ2],
            Journeys = [journey1, journey2],
            LocomotiveWhistleRules = [rule1, rule2]
        };

        var input0Order0 = new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true };
        var input0Order1 = new FeedbackSyntheticInput { AtTicks = 0, Order = 1, InPort = 3, IsActive = false };
        var input50Ms = new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(50).Ticks, Order = 0, InPort = 2, IsActive = true };

        var scenario = new AutomationScenario { Name = "DeterminismScenario" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey1.Id,
            IsActive = true,
            CurrentStopId = stopA.Id,
            CurrentStopIndex = 0
        });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey2.Id,
            IsActive = true
        });
        // Add out of order intentionally to verify deterministic canonical sorting by (AtTicks, Order).
        scenario.Inputs.Add(input50Ms);
        scenario.Inputs.Add(input0Order1);
        scenario.Inputs.Add(input0Order0);

        var ids = new DeterminismIds(
            wfJ1First.Id,
            wfJ1Second.Id,
            wfJ2.Id,
            rule1.Id,
            rule2.Id,
            input0Order0.Id,
            input0Order1.Id,
            input50Ms.Id);
        return (project, scenario, ids);
    }

    private sealed record DeterminismIds(
        Guid WfJ1FirstId,
        Guid WfJ1SecondId,
        Guid WfJ2Id,
        Guid WhistleRule1Id,
        Guid WhistleRule2Id,
        Guid InputZeroOrderZeroId,
        Guid InputZeroOrderOneId,
        Guid InputFiftyMsId);

    private sealed record NormalizedTraceEntry(
        long Sequence,
        long VirtualTicks,
        DateTimeOffset TimestampUtc,
        int NormalizedCorrelation,
        AutomationTraceEntryKind Kind,
        Guid? InputId,
        uint? InPort,
        bool? InputIsActive,
        ulong? CounterValue,
        Guid? JourneyId,
        Guid? WorkflowId,
        Guid? ActionId,
        JourneyRuntimeTransitionKind? TransitionKind,
        int? StationIndex,
        Guid? StationId,
        bool? JourneyIsActive,
        WorkflowLifecycleKind? WorkflowKind,
        NormalizedEffect? Effect);

    private sealed record NormalizedEffect(
        AutomationEffectKind Kind,
        Guid? WorkflowId,
        Guid? ActionId,
        string? ActionName,
        Guid? JourneyId,
        uint? InPort,
        int? Address,
        int? FunctionIndex,
        bool? IsOn,
        int? CommandByteCount,
        SignalAspect? SignalAspect,
        int? DccOutput,
        bool? SignalActivate,
        string? RenderedText,
        int? StationIndex,
        string? SanitizedPath,
        bool ArgumentsRedacted,
        string? RedactionMarker,
        Guid? DisplayDeviceId,
        bool? ClearBeforeRender,
        Guid? TargetStationId,
        int? NewStopIndex,
        string ContributingRuleIds,
        string ContributingInputIds)
    {
        public static NormalizedEffect From(AutomationRecordedEffect effect) => new(
            effect.Kind,
            effect.WorkflowId,
            effect.ActionId,
            effect.ActionName,
            effect.JourneyId,
            effect.InPort,
            effect.Address,
            effect.FunctionIndex,
            effect.IsOn,
            effect.CommandByteCount,
            effect.SignalAspect,
            effect.DccOutput,
            effect.SignalActivate,
            effect.RenderedText,
            effect.StationIndex,
            effect.SanitizedPath,
            effect.ArgumentsRedacted,
            effect.RedactionMarker,
            effect.DisplayDeviceId,
            effect.ClearBeforeRender,
            effect.TargetStationId,
            effect.NewStopIndex,
            string.Join(",", effect.ContributingRuleIds),
            string.Join(",", effect.ContributingInputIds));
    }
}
