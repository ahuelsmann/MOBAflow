// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Protocol;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioOrderedComparisonTests
{
    private static readonly long[] ExpectedSeq1 = [1L];
    private static readonly long[] ExpectedSeq4 = [4L];
    private static readonly long[] ExpectedSeq1And2 = [1L, 2L];
    private static readonly long[] ExpectedSeq1And3 = [1L, 3L];

    [Test]
    public static void OrderedGroup_AB_RejectsBA_AcceptsAUnrelatedB_AndZeroMatchSlotIsVacuous()
    {
        var slotA = new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 1 };
        var slotZeroAllowed = new EffectExpectation
        {
            Kind = AutomationEffectKind.Script,
            Count = OccurrenceConstraint.Range(0, 1)
        };
        var slotB = new EffectExpectation { Kind = AutomationEffectKind.Audio, PathContains = "bell.wav" };

        var passingGroup = new OrderedGroupExpectation
        {
            SlotExpectationIds = { slotA.Id, slotZeroAllowed.Id, slotB.Id }
        };
        var passScenario = new AutomationScenario
        {
            Name = "OrderPass",
            Expectations = { slotA, slotZeroAllowed, slotB, passingGroup }
        };

        var traceAUnrelatedB = CreateTrace(
            EffectEntry(1, 0, AutomationEffectKind.Command, address: 1),
            EffectEntry(2, 10, AutomationEffectKind.Display, displayDeviceId: Guid.NewGuid()),
            EffectEntry(3, 20, AutomationEffectKind.Audio, sanitizedPath: "bell.wav"));

        var passResult = AutomationScenarioComparer.Compare(
            passScenario,
            traceAUnrelatedB,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        var traceBA = CreateTrace(
            EffectEntry(1, 0, AutomationEffectKind.Audio, sanitizedPath: "bell.wav"),
            EffectEntry(2, 20, AutomationEffectKind.Command, address: 1));

        var failResult = AutomationScenarioComparer.Compare(
            passScenario,
            traceBA,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(passResult.AllPassed, Is.True);
            Assert.That(passResult.Outcomes[3].Passed, Is.True);
            Assert.That(passResult.Outcomes[3].MatchedTraceSequences, Is.EqualTo(ExpectedSeq1And3));

            Assert.That(failResult.AllPassed, Is.False);
            Assert.That(failResult.Outcomes[3].Passed, Is.False);
            Assert.That(failResult.Outcomes[3].FailureCode, Is.EqualTo("comparison.order_violated"));
            Assert.That(failResult.FirstMismatch, Is.SameAs(failResult.Outcomes[3]));
        }
    }

    [Test]
    public static void OrderedGroup_ATwoThenBOne_RejectsABA_AndAcceptsAAB()
    {
        var slotA = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 1,
            Count = OccurrenceConstraint.Exact(2)
        };
        var slotB = new EffectExpectation
        {
            Kind = AutomationEffectKind.Audio,
            PathContains = "done.wav",
            Count = OccurrenceConstraint.Exact(1)
        };
        var group = new OrderedGroupExpectation { SlotExpectationIds = { slotA.Id, slotB.Id } };
        var scenario = new AutomationScenario
        {
            Name = "A2B1",
            Expectations = { slotA, slotB, group }
        };

        var traceABA = CreateTrace(
            EffectEntry(1, 0, AutomationEffectKind.Command, address: 1),
            EffectEntry(2, 10, AutomationEffectKind.Audio, sanitizedPath: "done.wav"),
            EffectEntry(3, 20, AutomationEffectKind.Command, address: 1));

        var traceAAB = CreateTrace(
            EffectEntry(1, 0, AutomationEffectKind.Command, address: 1),
            EffectEntry(2, 10, AutomationEffectKind.Command, address: 1),
            EffectEntry(3, 20, AutomationEffectKind.Audio, sanitizedPath: "done.wav"));

        var abaResult = AutomationScenarioComparer.Compare(
            scenario,
            traceABA,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);
        var aabResult = AutomationScenarioComparer.Compare(
            scenario,
            traceAAB,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(abaResult.AllPassed, Is.False);
            Assert.That(abaResult.Outcomes[2].Passed, Is.False);
            Assert.That(abaResult.Outcomes[2].FailureCode, Is.EqualTo("comparison.order_violated"));

            Assert.That(aabResult.AllPassed, Is.True);
            Assert.That(aabResult.Outcomes[2].Passed, Is.True);
        }
    }

    [Test]
    public static void OrderedGroup_OverlappingSlotsFailDisjointness_WhileIndependentExpectationsMayReuseEntry()
    {
        var workflowId = Guid.NewGuid();
        var actionId = Guid.NewGuid();

        var trace = CreateTrace(
            EffectEntry(1, 0, AutomationEffectKind.Command, workflowId, actionId, address: 12),
            EffectEntry(2, 10, AutomationEffectKind.Command, workflowId, actionId, address: 12));

        // Independent expectations may match the same entry(ies).
        var independentWide = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            WorkflowId = workflowId,
            Count = OccurrenceConstraint.Exact(2)
        };
        var independentNarrow = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            ActionId = actionId,
            Count = OccurrenceConstraint.Exact(2)
        };
        var independentScenario = new AutomationScenario
        {
            Name = "IndependentReuse",
            Expectations = { independentWide, independentNarrow }
        };

        var independentResult = AutomationScenarioComparer.Compare(
            independentScenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        // In an ordered group, greedy subset matching across overlapping predicates is forbidden.
        var overlapSlot1 = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            WorkflowId = workflowId,
            Count = OccurrenceConstraint.Exact(1)
        };
        var overlapSlot2 = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            ActionId = actionId,
            Count = OccurrenceConstraint.Exact(1)
        };
        var overlapGroup = new OrderedGroupExpectation
        {
            SlotExpectationIds = { overlapSlot1.Id, overlapSlot2.Id }
        };
        var overlapScenario = new AutomationScenario
        {
            Name = "OverlapGroup",
            Expectations = { overlapSlot1, overlapSlot2, overlapGroup }
        };

        var overlapResult = AutomationScenarioComparer.Compare(
            overlapScenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(independentResult.AllPassed, Is.True);

            Assert.That(overlapResult.AllPassed, Is.False);
            Assert.That(overlapResult.Outcomes[2].Passed, Is.False);
            Assert.That(overlapResult.Outcomes[2].FailureCode, Is.EqualTo("comparison.slot_overlap"));
            Assert.That(overlapResult.Outcomes[2].MatchedTraceSequences, Is.EqualTo(ExpectedSeq1And2));
        }
    }

    [Test]
    public static void StateExpectations_EvaluateSnapshotsOnce_AndCountOnlyActualTransitionsRatherThanRepeatedSnapshots()
    {
        var journeyId = Guid.NewGuid();
        var stop1 = Guid.NewGuid();
        var stop2 = Guid.NewGuid();

        var initial = new AutomationInitialStateSnapshot(
            (AutomationCounterSnapshot[])[new AutomationCounterSnapshot(1, 10)],
            (AutomationJourneySnapshot[])[new AutomationJourneySnapshot(journeyId, true, 0, stop1, "Stop 1")]);
        var final = new AutomationInitialStateSnapshot(
            (AutomationCounterSnapshot[])[new AutomationCounterSnapshot(1, 11)],
            (AutomationJourneySnapshot[])[new AutomationJourneySnapshot(journeyId, true, 1, stop2, "Stop 2")]);

        // Trace includes:
        // - CounterChanged 10 -> 11, then a repeated snapshot 11 (must NOT count as 2 transitions)
        // - FeedbackAccepted (must NOT count as stop transition)
        // - StopChanged 0 -> 1, then a repeated snapshot StopChanged 1 -> 1 (must NOT count as 2 transitions)
        var trace = CreateTrace(
            new AutomationTraceEntry
            {
                Sequence = 1,
                VirtualTicks = 0,
                TimestampUtc = VirtualAutomationClock.EpochUtc,
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.CounterChanged,
                InPort = 1,
                CounterValue = 11
            },
            new AutomationTraceEntry
            {
                Sequence = 2,
                VirtualTicks = 10,
                TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(10),
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.CounterChanged,
                InPort = 1,
                CounterValue = 11
            },
            new AutomationTraceEntry
            {
                Sequence = 3,
                VirtualTicks = 20,
                TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(20),
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.JourneyTransition,
                JourneyId = journeyId,
                TransitionKind = JourneyRuntimeTransitionKind.FeedbackAccepted,
                InPort = 1,
                StationId = stop1,
                StationIndex = 0,
                JourneyIsActive = true
            },
            new AutomationTraceEntry
            {
                Sequence = 4,
                VirtualTicks = 30,
                TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(30),
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.JourneyTransition,
                JourneyId = journeyId,
                TransitionKind = JourneyRuntimeTransitionKind.StopChanged,
                StationId = stop2,
                StationIndex = 1,
                JourneyIsActive = true
            },
            new AutomationTraceEntry
            {
                Sequence = 5,
                VirtualTicks = 40,
                TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(40),
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.JourneyTransition,
                JourneyId = journeyId,
                TransitionKind = JourneyRuntimeTransitionKind.FeedbackAccepted,
                InPort = 1,
                StationId = stop2,
                StationIndex = 1,
                JourneyIsActive = true
            },
            new AutomationTraceEntry
            {
                Sequence = 6,
                VirtualTicks = 50,
                TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(50),
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.JourneyTransition,
                JourneyId = journeyId,
                TransitionKind = JourneyRuntimeTransitionKind.StopChanged,
                StationId = stop2,
                StationIndex = 1,
                JourneyIsActive = true
            });

        var scenario = new AutomationScenario
        {
            Name = "SnapshotsAndTransitions",
            Expectations =
            {
                new StateExpectation { Scope = AutomationStateScope.Initial, TargetKind = AutomationStateTargetKind.Counter, InPort = 1, ExpectedCount = 10 },
                new StateExpectation { Scope = AutomationStateScope.Initial, TargetKind = AutomationStateTargetKind.Counter, InPort = 2, ExpectedCount = 0 },
                new StateExpectation { Scope = AutomationStateScope.Initial, TargetKind = AutomationStateTargetKind.Journey, JourneyId = journeyId, ExpectedIsActive = true, ExpectedCurrentStopId = stop1, ExpectedCurrentStopIndex = 0 },
                new StateExpectation { Scope = AutomationStateScope.Final, TargetKind = AutomationStateTargetKind.Counter, InPort = 1, ExpectedCount = 11 },
                new StateExpectation { Scope = AutomationStateScope.Final, TargetKind = AutomationStateTargetKind.Journey, JourneyId = journeyId, ExpectedIsActive = true, ExpectedCurrentStopId = stop2, ExpectedCurrentStopIndex = 1 },
                new StateExpectation { Scope = AutomationStateScope.Transition, TargetKind = AutomationStateTargetKind.Counter, InPort = 1, ExpectedCount = 11, Count = OccurrenceConstraint.Exact(1) },
                new StateExpectation { Scope = AutomationStateScope.Transition, TargetKind = AutomationStateTargetKind.Journey, JourneyId = journeyId, ExpectedCurrentStopId = stop2, ExpectedCurrentStopIndex = 1, Count = OccurrenceConstraint.Exact(1) }
            }
        };

        var result = AutomationScenarioComparer.Compare(scenario, trace, initial, final);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AllPassed, Is.True);
            Assert.That(result.Outcomes[5].MatchedTraceSequences, Is.EqualTo(ExpectedSeq1));
            Assert.That(result.Outcomes[6].MatchedTraceSequences, Is.EqualTo(ExpectedSeq4));
        }
    }

    [Test]
    public static async Task EndToEnd_OrderedGroupAcrossDelayedWorkflowStopTransitionAndAnnouncement_PassesInIsolatedRunner()
    {
        var stopA = new Station { Name = "Stop A" };
        var stopB = new Station { Name = "Stop B" };
        var moveWorkflow = new Workflow
        {
            Name = "Move",
            Actions =
            [
                new WorkflowAction { Name = "StepCmd", Type = ActionType.Command, DelayAfterMs = 50, Command = new() { BytesBase64 = Convert.ToBase64String(Z21Command.BuildSetLocoDrive(4, 30, forward: true)), Encoding = 2, Address = 4, Speed = 30, Direction = "Forward" } },
                new WorkflowAction { Name = "Advance", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new() { MoveToNextStop = true } }
            ]
        };
        var announceWorkflow = new Workflow
        {
            Name = "Announce",
            Actions =
            [
                new WorkflowAction { Name = "Speak", Type = ActionType.Announcement, Announcement = new() { Message = "Now at {StationName}" } }
            ]
        };

        var journey = new Journey { Name = "Line", Stations = [stopA, stopB] };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = moveWorkflow.Id });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 2, Enabled = true, WorkflowId = announceWorkflow.Id });

        var project = new Project { Name = "OrderedE2E", Workflows = [moveWorkflow, announceWorkflow], Journeys = [journey] };

        var expCmd = new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 4 };
        var expStopTransition = new StateExpectation
        {
            Scope = AutomationStateScope.Transition,
            TargetKind = AutomationStateTargetKind.Journey,
            JourneyId = journey.Id,
            ExpectedCurrentStopId = stopB.Id,
            ExpectedCurrentStopIndex = 1
        };
        var expAnnouncement = new EffectExpectation { Kind = AutomationEffectKind.Announcement, TextContains = "Stop B" };
        var ordered = new OrderedGroupExpectation { SlotExpectationIds = { expCmd.Id, expStopTransition.Id, expAnnouncement.Id } };

        var scenario = new AutomationScenario { Name = "OrderedE2EScenario" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(moveWorkflow.Id);
        scenario.SelectedWorkflowIds.Add(announceWorkflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey.Id,
            IsActive = true,
            CurrentStopId = stopA.Id,
            CurrentStopIndex = 0
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(100).Ticks, Order = 0, InPort = 1, IsActive = true });
        scenario.Expectations.Add(expCmd);
        scenario.Expectations.Add(expStopTransition);
        scenario.Expectations.Add(expAnnouncement);
        scenario.Expectations.Add(ordered);

        var runResult = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runResult.Status, Is.EqualTo(AutomationRunStatus.Passed));
            Assert.That(runResult.FirstMismatch, Is.Null);
            Assert.That(runResult.ComparisonOutcomes, Has.Count.EqualTo(4));
            Assert.That(runResult.ComparisonOutcomes.All(o => o.Passed), Is.True);
        }
    }

    private static AutomationTrace CreateTrace(params AutomationTraceEntry[] entries) =>
        new(entries, isSealed: true);

    private static AutomationTraceEntry EffectEntry(
        long sequence,
        long virtualTicks,
        AutomationEffectKind kind,
        Guid? workflowId = null,
        Guid? actionId = null,
        int? address = null,
        string? sanitizedPath = null,
        Guid? displayDeviceId = null) => new()
        {
            Sequence = sequence,
            VirtualTicks = virtualTicks,
            TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(virtualTicks),
            CorrelationId = Guid.NewGuid(),
            Kind = AutomationTraceEntryKind.EffectRecorded,
            WorkflowId = workflowId,
            ActionId = actionId,
            Effect = new AutomationRecordedEffect
            {
                Kind = kind,
                WorkflowId = workflowId,
                ActionId = actionId,
                Address = address,
                SanitizedPath = sanitizedPath,
                DisplayDeviceId = displayDeviceId
            }
        };
}
