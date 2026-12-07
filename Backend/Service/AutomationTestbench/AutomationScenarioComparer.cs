// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using System.Globalization;

using Common.Events;

using Domain;

/// <summary>
/// Pure expected-versus-actual comparer evaluating saved <see cref="AutomationScenario.Expectations"/>
/// against an immutable isolated <see cref="AutomationTrace"/> and boundary state snapshots.
/// </summary>
public static class AutomationScenarioComparer
{
    /// <summary>
    /// Evaluates every expectation in <paramref name="scenario"/> in saved order and returns all outcomes
    /// together with the first mismatch, if any.
    /// </summary>
    public static AutomationComparisonResult Compare(
        AutomationScenario scenario,
        AutomationTrace trace,
        AutomationInitialStateSnapshot initialState,
        AutomationInitialStateSnapshot finalState)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(initialState);
        ArgumentNullException.ThrowIfNull(finalState);

        if (scenario.Expectations.Count == 0)
        {
            return AutomationComparisonResult.NoExpectations;
        }

        if (trace.HasCaptureFailure || !trace.IsSealed)
        {
            var failureReason = trace.HasCaptureFailure
                ? $"Trace capture failed ({trace.CaptureFailureCode ?? "testbench.capture_failed"})."
                : "Trace is unsealed and incomplete.";
            var incompleteOutcomes = scenario.Expectations
                .Where(e => e is not null)
                .Select(e => new AutomationComparisonOutcome
                {
                    ExpectationId = e.Id,
                    Label = e.Label,
                    Passed = false,
                    FailureCode = "comparison.incomplete_trace",
                    ExpectedSummary = "Complete sealed trace for expectation evaluation",
                    ActualSummary = failureReason
                })
                .ToArray();

            return new AutomationComparisonResult
            {
                HasExpectations = incompleteOutcomes.Length > 0,
                AllPassed = false,
                Outcomes = incompleteOutcomes,
                FirstMismatch = incompleteOutcomes.FirstOrDefault()
            };
        }

        var expectationsById = BuildExpectationLookup(scenario.Expectations);
        var counterTransitions = ExtractCounterTransitions(trace.Entries, initialState);
        var journeyTransitions = ExtractJourneyTransitions(trace.Entries, initialState);

        var outcomes = new List<AutomationComparisonOutcome>(scenario.Expectations.Count);
        foreach (var expectation in scenario.Expectations)
        {
            if (expectation is null)
            {
                continue;
            }

            var outcome = EvaluateExpectation(
                expectation,
                expectationsById,
                trace.Entries,
                initialState,
                finalState,
                counterTransitions,
                journeyTransitions);
            outcomes.Add(outcome);
        }

        var firstMismatch = outcomes.FirstOrDefault(o => !o.Passed);
        return new AutomationComparisonResult
        {
            HasExpectations = outcomes.Count > 0,
            AllPassed = firstMismatch is null,
            Outcomes = outcomes,
            FirstMismatch = firstMismatch
        };
    }

    private static Dictionary<Guid, AutomationExpectation> BuildExpectationLookup(
        IEnumerable<AutomationExpectation> expectations)
    {
        var map = new Dictionary<Guid, AutomationExpectation>();
        foreach (var expectation in expectations)
        {
            if (expectation is not null && expectation.Id != Guid.Empty)
            {
                map.TryAdd(expectation.Id, expectation);
            }
        }

        return map;
    }

    private static AutomationComparisonOutcome EvaluateExpectation(
        AutomationExpectation expectation,
        IReadOnlyDictionary<Guid, AutomationExpectation> expectationsById,
        IReadOnlyList<AutomationTraceEntry> entries,
        AutomationInitialStateSnapshot initialState,
        AutomationInitialStateSnapshot finalState,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions) => expectation switch
        {
            EffectExpectation effect => EvaluateEffect(effect, entries),
            InvocationExpectation invocation => EvaluateInvocation(invocation, entries),
            StateExpectation state => EvaluateState(state, initialState, finalState, counterTransitions, journeyTransitions),
            AbsenceExpectation absence => EvaluateAbsence(absence, entries, counterTransitions, journeyTransitions),
            OrderedGroupExpectation group => EvaluateOrderedGroup(group, expectationsById, entries, counterTransitions, journeyTransitions),
            _ => FailInvalid(expectation, "Unsupported expectation type.")
        };

    private static AutomationComparisonOutcome EvaluateEffect(
        EffectExpectation effect,
        IReadOnlyList<AutomationTraceEntry> entries)
    {
        var issue = ValidateEffectPredicate(effect);
        if (issue is not null)
        {
            return FailInvalid(effect, issue);
        }

        var matched = MatchEffectEntries(effect, effect.TimeWindow, entries);
        var (actualDetail, firstObservedSeq) = matched.Count == 0
            ? DescribeObservedEffectsOfKind(effect.Kind, effect.TimeWindow, entries)
            : (null, null);
        return EvaluateCountResult(
            effect,
            effect.Count,
            DescribeEffectPredicate(effect, effect.TimeWindow),
            matched,
            actualDetail,
            firstObservedSeq);
    }

    private static AutomationComparisonOutcome EvaluateInvocation(
        InvocationExpectation invocation,
        IReadOnlyList<AutomationTraceEntry> entries)
    {
        var issue = ValidateInvocationPredicate(invocation);
        if (issue is not null)
        {
            return FailInvalid(invocation, issue);
        }

        var matched = MatchInvocationEntries(invocation, invocation.TimeWindow, entries);
        return EvaluateCountResult(
            invocation,
            invocation.Count,
            DescribeInvocationPredicate(invocation, invocation.TimeWindow),
            matched);
    }

    private static AutomationComparisonOutcome EvaluateState(
        StateExpectation state,
        AutomationInitialStateSnapshot initialState,
        AutomationInitialStateSnapshot finalState,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions)
    {
        var issue = ValidateStatePredicate(state);
        if (issue is not null)
        {
            return FailInvalid(state, issue);
        }

        if (state.Scope != AutomationStateScope.Transition)
        {
            var snapshot = state.Scope == AutomationStateScope.Initial ? initialState : finalState;
            return EvaluateSnapshotState(state, snapshot);
        }

        var matched = MatchTransitionEntries(state, state.TimeWindow, counterTransitions, journeyTransitions);
        var constraint = state.Count ?? OccurrenceConstraint.Exact(1);
        return EvaluateCountResult(
            state,
            constraint,
            DescribeTransitionPredicate(state, state.TimeWindow),
            matched);
    }

    private static AutomationComparisonOutcome EvaluateSnapshotState(
        StateExpectation state,
        AutomationInitialStateSnapshot snapshot)
    {
        var scopeName = state.Scope.ToString();
        if (state.TargetKind == AutomationStateTargetKind.Counter)
        {
            var port = state.InPort!.Value;
            var actualCount = snapshot.Counters.FirstOrDefault(c => c.InPort == port)?.Count ?? 0UL;
            var expectedSummary = state.ExpectedCount is { } expected
                ? $"{scopeName} Counter[InPort={port}] == {expected}"
                : $"{scopeName} Counter[InPort={port}] (any)";
            var actualSummary = $"{scopeName} Counter[InPort={port}] == {actualCount}";
            var passed = state.ExpectedCount is null || actualCount == state.ExpectedCount.Value;

            return new AutomationComparisonOutcome
            {
                ExpectationId = state.Id,
                Label = state.Label,
                Passed = passed,
                FailureCode = passed ? null : "comparison.state_mismatch",
                ExpectedSummary = expectedSummary,
                ActualSummary = actualSummary
            };
        }

        var journeyId = state.JourneyId!.Value;
        var journeySnapshot = snapshot.Journeys.FirstOrDefault(j => j.JourneyId == journeyId);
        if (journeySnapshot is null)
        {
            return new AutomationComparisonOutcome
            {
                ExpectationId = state.Id,
                Label = state.Label,
                Passed = false,
                FailureCode = "comparison.state_mismatch",
                ExpectedSummary = DescribeJourneySnapshotExpectation(state),
                ActualSummary = $"{scopeName} Journey[{journeyId}] not present in snapshot"
            };
        }

        var matches = (state.ExpectedIsActive is null || journeySnapshot.IsActive == state.ExpectedIsActive.Value)
            && (state.ExpectedCurrentStopId is null || journeySnapshot.CurrentStopId == state.ExpectedCurrentStopId.Value)
            && (state.ExpectedCurrentStopIndex is null || journeySnapshot.CurrentPos == state.ExpectedCurrentStopIndex.Value);

        var actualJourneySummary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} Journey[{1}]: IsActive={2}, StopIndex={3}, StopId={4}",
            scopeName,
            journeyId,
            journeySnapshot.IsActive,
            journeySnapshot.CurrentPos,
            journeySnapshot.CurrentStopId?.ToString() ?? "null");

        return new AutomationComparisonOutcome
        {
            ExpectationId = state.Id,
            Label = state.Label,
            Passed = matches,
            FailureCode = matches ? null : "comparison.state_mismatch",
            ExpectedSummary = DescribeJourneySnapshotExpectation(state),
            ActualSummary = actualJourneySummary
        };
    }

    private static AutomationComparisonOutcome EvaluateAbsence(
        AbsenceExpectation absence,
        IReadOnlyList<AutomationTraceEntry> entries,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions)
    {
        var issues = absence.FindIssues();
        if (issues.Count > 0)
        {
            return FailInvalid(absence, issues[0]);
        }

        var target = absence.Target!;
        var targetIssue = ValidateOccurrencePredicate(target);
        if (targetIssue is not null)
        {
            return FailInvalid(absence, targetIssue);
        }

        var effectiveWindow = IntersectWindows(absence.TimeWindow, GetPredicateTimeWindow(target));
        if (effectiveWindow is { FromTicks: { } f, ToTicks: { } t } && f > t)
        {
            return new AutomationComparisonOutcome
            {
                ExpectationId = absence.Id,
                Label = absence.Label,
                Passed = true,
                ExpectedSummary = $"Absence (0 occurrences) of {DescribeOccurrencePredicate(target, effectiveWindow)}",
                ActualSummary = "0 matching occurrences (disjoint time windows)"
            };
        }

        var matched = MatchOccurrencePredicate(target, effectiveWindow, entries, counterTransitions, journeyTransitions);
        var passed = matched.Count == 0;

        return new AutomationComparisonOutcome
        {
            ExpectationId = absence.Id,
            Label = absence.Label,
            Passed = passed,
            FailureCode = passed ? null : "comparison.absence_violated",
            ExpectedSummary = $"0 occurrences of {DescribeOccurrencePredicate(target, effectiveWindow)}",
            ActualSummary = passed
                ? "0 matching occurrences"
                : string.Format(CultureInfo.InvariantCulture, "{0} unexpected matching occurrence(s)", matched.Count),
            MatchedTraceSequences = matched,
            FirstRelatedSequence = matched.Count > 0 ? matched[0] : null
        };
    }

    private static AutomationComparisonOutcome EvaluateOrderedGroup(
        OrderedGroupExpectation group,
        IReadOnlyDictionary<Guid, AutomationExpectation> expectationsById,
        IReadOnlyList<AutomationTraceEntry> entries,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions)
    {
        var structuralIssues = group.FindIssues();
        if (structuralIssues.Count > 0)
        {
            return FailInvalid(group, structuralIssues[0]);
        }

        var slots = new List<(AutomationExpectation Predicate, OccurrenceConstraint Constraint, IReadOnlyList<long> Matches)>(group.SlotExpectationIds.Count);
        foreach (var slotId in group.SlotExpectationIds)
        {
            if (!expectationsById.TryGetValue(slotId, out var slotTarget))
            {
                return FailInvalid(group, $"OrderedGroupExpectation references unknown slot expectation {slotId}.");
            }

            if (slotTarget is not (EffectExpectation or InvocationExpectation or StateExpectation { Scope: AutomationStateScope.Transition }))
            {
                return FailInvalid(group, $"OrderedGroupExpectation slot {slotId} must reference an effect, invocation, or transition expectation.");
            }

            var slotIssue = ValidateOccurrencePredicate(slotTarget);
            if (slotIssue is not null)
            {
                return FailInvalid(group, slotIssue);
            }

            var constraint = GetOccurrenceConstraint(slotTarget);
            var matched = MatchOccurrencePredicate(
                slotTarget,
                GetPredicateTimeWindow(slotTarget),
                entries,
                counterTransitions,
                journeyTransitions);
            slots.Add((slotTarget, constraint, matched));
        }

        // Verify all-match disjointness across slots before any count or order acceptance.
        var ownerBySequence = new Dictionary<long, int>();
        var overlappingSequences = new List<long>();
        var firstOverlapSlotA = -1;
        var firstOverlapSlotB = -1;
        for (var i = 0; i < slots.Count; i++)
        {
            foreach (var seq in slots[i].Matches)
            {
                if (ownerBySequence.TryGetValue(seq, out var existingSlot))
                {
                    if (firstOverlapSlotA < 0)
                    {
                        firstOverlapSlotA = existingSlot;
                        firstOverlapSlotB = i;
                    }

                    if (!overlappingSequences.Contains(seq))
                    {
                        overlappingSequences.Add(seq);
                    }
                }
                else
                {
                    ownerBySequence[seq] = i;
                }
            }
        }

        if (overlappingSequences.Count > 0)
        {
            return new AutomationComparisonOutcome
            {
                ExpectationId = group.Id,
                Label = group.Label,
                Passed = false,
                FailureCode = "comparison.slot_overlap",
                ExpectedSummary = $"Ordered group ({slots.Count} slots) with disjoint slot match sets",
                ActualSummary = string.Format(
                    CultureInfo.InvariantCulture,
                    "Slots {0} and {1} overlap on trace sequence(s): {2}",
                    firstOverlapSlotA + 1,
                    firstOverlapSlotB + 1,
                    string.Join(", ", overlappingSequences)),
                MatchedTraceSequences = overlappingSequences,
                FirstRelatedSequence = overlappingSequences[0]
            };
        }

        // Verify count constraints for every slot.
        for (var i = 0; i < slots.Count; i++)
        {
            var (predicate, constraint, matched) = slots[i];
            if (matched.Count < constraint.MinCount || matched.Count > constraint.MaxCount)
            {
                return new AutomationComparisonOutcome
                {
                    ExpectationId = group.Id,
                    Label = group.Label,
                    Passed = false,
                    FailureCode = "comparison.slot_count_mismatch",
                    ExpectedSummary = string.Format(
                        CultureInfo.InvariantCulture,
                        "Slot {0} ({1}): {2}",
                        i + 1,
                        DescribeOccurrencePredicate(predicate, GetPredicateTimeWindow(predicate)),
                        FormatConstraint(constraint)),
                    ActualSummary = string.Format(
                        CultureInfo.InvariantCulture,
                        "Slot {0} matched {1} occurrence(s)",
                        i + 1,
                        matched.Count),
                    MatchedTraceSequences = matched,
                    FirstRelatedSequence = matched.Count > 0 ? matched[0] : null
                };
            }
        }

        // Verify strict ordering across all nonempty slots (zero-match slots contribute no position).
        int? previousNonEmptyIndex = null;
        IReadOnlyList<long>? previousMatches = null;
        var allMatchedSequences = new List<long>();
        for (var i = 0; i < slots.Count; i++)
        {
            var currentMatches = slots[i].Matches;
            if (currentMatches.Count == 0)
            {
                continue;
            }

            allMatchedSequences.AddRange(currentMatches);
            if (previousMatches is not null && previousMatches[^1] >= currentMatches[0])
            {
                return new AutomationComparisonOutcome
                {
                    ExpectationId = group.Id,
                    Label = group.Label,
                    Passed = false,
                    FailureCode = "comparison.order_violated",
                    ExpectedSummary = string.Format(
                        CultureInfo.InvariantCulture,
                        "Every match in slot {0} strictly precedes every match in slot {1}",
                        previousNonEmptyIndex!.Value + 1,
                        i + 1),
                    ActualSummary = string.Format(
                        CultureInfo.InvariantCulture,
                        "Slot {0} ends at sequence {1}, which does not precede slot {2} starting at sequence {3}",
                        previousNonEmptyIndex.Value + 1,
                        previousMatches[^1],
                        i + 1,
                        currentMatches[0]),
                    MatchedTraceSequences = [previousMatches[^1], currentMatches[0]],
                    FirstRelatedSequence = currentMatches[0]
                };
            }

            previousNonEmptyIndex = i;
            previousMatches = currentMatches;
        }

        return new AutomationComparisonOutcome
        {
            ExpectationId = group.Id,
            Label = group.Label,
            Passed = true,
            ExpectedSummary = $"Ordered group ({slots.Count} slots) satisfied",
            ActualSummary = string.Format(
                CultureInfo.InvariantCulture,
                "All {0} slot(s) disjoint, counts satisfied, and {1} matched occurrence(s) in order",
                slots.Count,
                allMatchedSequences.Count),
            MatchedTraceSequences = allMatchedSequences,
            FirstRelatedSequence = allMatchedSequences.Count > 0 ? allMatchedSequences[0] : null
        };
    }

    private static List<long> MatchOccurrencePredicate(
        AutomationExpectation predicate,
        AutomationTimeWindow? window,
        IReadOnlyList<AutomationTraceEntry> entries,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions) => predicate switch
        {
            EffectExpectation effect => MatchEffectEntries(effect, window, entries),
            InvocationExpectation invocation => MatchInvocationEntries(invocation, window, entries),
            StateExpectation { Scope: AutomationStateScope.Transition } state =>
                MatchTransitionEntries(state, window, counterTransitions, journeyTransitions),
            _ => []
        };

    private static List<long> MatchEffectEntries(
        EffectExpectation predicate,
        AutomationTimeWindow? window,
        IReadOnlyList<AutomationTraceEntry> entries)
    {
        var matches = new List<long>();
        foreach (var entry in entries)
        {
            if (entry.Kind != AutomationTraceEntryKind.EffectRecorded
                || entry.Effect is not { } effect
                || !IsInWindow(entry.VirtualTicks, window))
            {
                continue;
            }

            if (MatchesEffectPredicate(predicate, effect))
            {
                matches.Add(entry.Sequence);
            }
        }

        return matches;
    }

    private static bool MatchesEffectPredicate(EffectExpectation predicate, AutomationRecordedEffect effect)
    {
        if (effect.Kind != predicate.Kind)
        {
            return false;
        }

        if (predicate.WorkflowId is { } wfId && effect.WorkflowId != wfId)
        {
            return false;
        }

        if (predicate.ActionId is { } actionId && effect.ActionId != actionId)
        {
            return false;
        }

        if (predicate.JourneyId is { } journeyId && effect.JourneyId != journeyId)
        {
            return false;
        }

        if (effect.Kind == AutomationEffectKind.Whistle && effect.WhistleContributors.Count > 0)
        {
            if ((predicate.InPort is not null || predicate.LocomotiveId is not null)
                && !effect.WhistleContributors.Any(c =>
                    (predicate.InPort is null || c.InPort == predicate.InPort.Value)
                    && (predicate.LocomotiveId is null || c.LocomotiveId == predicate.LocomotiveId.Value)))
            {
                return false;
            }
        }
        else
        {
            if (predicate.InPort is { } inPort
                && effect.InPort != inPort
                && !effect.ContributingInPorts.Contains(inPort))
            {
                return false;
            }

            if (predicate.LocomotiveId is { } locoId && effect.LocomotiveId != locoId)
            {
                return false;
            }
        }

        if (predicate.Address is { } address && effect.Address != address)
        {
            return false;
        }

        if (predicate.Speed is { } speed && effect.Speed != speed)
        {
            return false;
        }

        if (predicate.Direction is not null
            && !string.Equals(effect.Direction, predicate.Direction, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (predicate.FunctionIndex is { } fnIdx && effect.FunctionIndex != fnIdx)
        {
            return false;
        }

        if (predicate.SignalAspect is { } aspect && effect.SignalAspect != aspect)
        {
            return false;
        }

        if (predicate.TextContains is not null
            && (effect.RenderedText is null || !effect.RenderedText.Contains(predicate.TextContains, StringComparison.Ordinal)))
        {
            return false;
        }

        if (predicate.PathContains is not null
            && (effect.SanitizedPath is null || !effect.SanitizedPath.Contains(predicate.PathContains, StringComparison.Ordinal)))
        {
            return false;
        }

        if (predicate.DisplayDeviceId is { } displayId && effect.DisplayDeviceId != displayId)
        {
            return false;
        }

        if (predicate.TargetStationId is { } stationId && effect.TargetStationId != stationId)
        {
            return false;
        }

        return true;
    }

    private static List<long> MatchInvocationEntries(
        InvocationExpectation predicate,
        AutomationTimeWindow? window,
        IReadOnlyList<AutomationTraceEntry> entries)
    {
        var matches = new List<long>();
        foreach (var entry in entries)
        {
            if (entry.Kind != AutomationTraceEntryKind.WorkflowInvoked
                || !IsInWindow(entry.VirtualTicks, window))
            {
                continue;
            }

            if (predicate.WorkflowId is { } wfId && entry.WorkflowId != wfId)
            {
                continue;
            }

            if (predicate.JourneyId is { } journeyId && entry.JourneyId != journeyId)
            {
                continue;
            }

            if (predicate.InPort is { } inPort && entry.InPort != inPort)
            {
                continue;
            }

            matches.Add(entry.Sequence);
        }

        return matches;
    }

    private static List<long> MatchTransitionEntries(
        StateExpectation state,
        AutomationTimeWindow? window,
        IReadOnlyList<AutomationTraceEntry> counterTransitions,
        IReadOnlyList<AutomationTraceEntry> journeyTransitions)
    {
        var matches = new List<long>();
        if (state.TargetKind == AutomationStateTargetKind.Counter)
        {
            var port = state.InPort!.Value;
            foreach (var entry in counterTransitions)
            {
                if (!IsInWindow(entry.VirtualTicks, window) || entry.InPort != port)
                {
                    continue;
                }

                if (state.ExpectedCount is { } expectedCount && entry.CounterValue != expectedCount)
                {
                    continue;
                }

                matches.Add(entry.Sequence);
            }

            return matches;
        }

        var journeyId = state.JourneyId!.Value;
        foreach (var entry in journeyTransitions)
        {
            if (!IsInWindow(entry.VirtualTicks, window) || entry.JourneyId != journeyId)
            {
                continue;
            }

            if (state.ExpectedIsActive is { } expectedActive && entry.JourneyIsActive != expectedActive)
            {
                continue;
            }

            if (state.ExpectedCurrentStopId is { } expectedStopId && entry.StationId != expectedStopId)
            {
                continue;
            }

            if (state.ExpectedCurrentStopIndex is { } expectedStopIndex && entry.StationIndex != expectedStopIndex)
            {
                continue;
            }

            matches.Add(entry.Sequence);
        }

        return matches;
    }

    private static List<AutomationTraceEntry> ExtractCounterTransitions(
        IReadOnlyList<AutomationTraceEntry> entries,
        AutomationInitialStateSnapshot initialState)
    {
        var previousByPort = new Dictionary<uint, ulong>();
        foreach (var counter in initialState.Counters)
        {
            previousByPort[counter.InPort] = counter.Count;
        }

        var transitions = new List<AutomationTraceEntry>();
        foreach (var entry in entries)
        {
            if (entry.Kind != AutomationTraceEntryKind.CounterChanged
                || entry.InPort is not { } port
                || entry.CounterValue is not { } newValue)
            {
                continue;
            }

            var prevValue = previousByPort.GetValueOrDefault(port, 0UL);
            if (newValue == prevValue)
            {
                continue;
            }

            previousByPort[port] = newValue;
            transitions.Add(entry);
        }

        return transitions;
    }

    private static List<AutomationTraceEntry> ExtractJourneyTransitions(
        IReadOnlyList<AutomationTraceEntry> entries,
        AutomationInitialStateSnapshot initialState)
    {
        var previousByJourney = new Dictionary<Guid, (bool? IsActive, Guid? StopId, int? StopIndex)>();
        foreach (var journey in initialState.Journeys)
        {
            previousByJourney[journey.JourneyId] = (journey.IsActive, journey.CurrentStopId, journey.CurrentPos);
        }

        var transitions = new List<AutomationTraceEntry>();
        foreach (var entry in entries)
        {
            if (entry.Kind != AutomationTraceEntryKind.JourneyTransition
                || entry.JourneyId is not { } journeyId
                || entry.TransitionKind == JourneyRuntimeTransitionKind.FeedbackAccepted)
            {
                continue;
            }

            var current = (entry.JourneyIsActive, entry.StationId, entry.StationIndex);
            if (previousByJourney.TryGetValue(journeyId, out var prev) && prev == current)
            {
                continue;
            }

            previousByJourney[journeyId] = current;
            transitions.Add(entry);
        }

        return transitions;
    }

    private static bool IsInWindow(long virtualTicks, AutomationTimeWindow? window)
    {
        if (window is null)
        {
            return true;
        }

        if (window.FromTicks is { } from && virtualTicks < from)
        {
            return false;
        }

        if (window.ToTicks is { } to && virtualTicks > to)
        {
            return false;
        }

        return true;
    }

    private static AutomationTimeWindow? IntersectWindows(AutomationTimeWindow? outer, AutomationTimeWindow? inner)
    {
        if (outer is null)
        {
            return inner;
        }

        if (inner is null)
        {
            return outer;
        }

        long? from = (outer.FromTicks, inner.FromTicks) switch
        {
            ({ } a, { } b) => Math.Max(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null
        };

        long? to = (outer.ToTicks, inner.ToTicks) switch
        {
            ({ } a, { } b) => Math.Min(a, b),
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null
        };

        return new AutomationTimeWindow { FromTicks = from, ToTicks = to };
    }

    private static AutomationTimeWindow? GetPredicateTimeWindow(AutomationExpectation predicate) => predicate switch
    {
        EffectExpectation effect => effect.TimeWindow,
        InvocationExpectation invocation => invocation.TimeWindow,
        StateExpectation state => state.TimeWindow,
        _ => null
    };

    private static OccurrenceConstraint GetOccurrenceConstraint(AutomationExpectation predicate) => predicate switch
    {
        EffectExpectation effect => effect.Count,
        InvocationExpectation invocation => invocation.Count,
        StateExpectation state => state.Count ?? OccurrenceConstraint.Exact(1),
        _ => OccurrenceConstraint.Exact(1)
    };

    private static AutomationComparisonOutcome EvaluateCountResult(
        AutomationExpectation expectation,
        OccurrenceConstraint constraint,
        string predicateDescription,
        List<long> matchedSequences,
        string? zeroMatchActualDetail = null,
        long? fallbackRelatedSequence = null)
    {
        var count = matchedSequences.Count;
        var passed = count >= constraint.MinCount && count <= constraint.MaxCount;
        var actualSummary = string.Format(CultureInfo.InvariantCulture, "{0} matching occurrence(s)", count);
        if (!passed && count == 0 && !string.IsNullOrEmpty(zeroMatchActualDetail))
        {
            actualSummary = $"{actualSummary}; {zeroMatchActualDetail}";
        }

        return new AutomationComparisonOutcome
        {
            ExpectationId = expectation.Id,
            Label = expectation.Label,
            Passed = passed,
            FailureCode = passed ? null : "comparison.count_mismatch",
            ExpectedSummary = $"{FormatConstraint(constraint)} of {predicateDescription}",
            ActualSummary = actualSummary,
            MatchedTraceSequences = matchedSequences,
            FirstRelatedSequence = matchedSequences.Count > 0 ? matchedSequences[0] : fallbackRelatedSequence
        };
    }

    private static string? ValidateOccurrencePredicate(AutomationExpectation predicate) => predicate switch
    {
        EffectExpectation effect => ValidateEffectPredicate(effect),
        InvocationExpectation invocation => ValidateInvocationPredicate(invocation),
        StateExpectation { Scope: AutomationStateScope.Transition } state => ValidateStatePredicate(state),
        _ => "Predicate must be an effect, invocation, or transition state expectation."
    };

    private static string? ValidateEffectPredicate(EffectExpectation effect)
    {
        var structural = effect.FindIssues();
        if (structural.Count > 0)
        {
            return structural[0];
        }

        if ((effect.Speed is not null || effect.Direction is not null)
            && effect.Kind is not (AutomationEffectKind.Command or AutomationEffectKind.Drive))
        {
            return $"Speed/Direction fields are invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.FunctionIndex is not null && effect.Kind is not (AutomationEffectKind.Function or AutomationEffectKind.Whistle))
        {
            return $"FunctionIndex field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.SignalAspect is not null && effect.Kind != AutomationEffectKind.SignalAspect)
        {
            return $"SignalAspect field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.TextContains is not null && effect.Kind != AutomationEffectKind.Announcement)
        {
            return $"TextContains field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.PathContains is not null && effect.Kind is not (AutomationEffectKind.Audio or AutomationEffectKind.Script))
        {
            return $"PathContains field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.DisplayDeviceId is not null && effect.Kind != AutomationEffectKind.Display)
        {
            return $"DisplayDeviceId field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.TargetStationId is not null && effect.Kind != AutomationEffectKind.ChangeJourneyStop)
        {
            return $"TargetStationId field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.Address is not null
            && effect.Kind is not (AutomationEffectKind.Command
                or AutomationEffectKind.Drive
                or AutomationEffectKind.Function
                or AutomationEffectKind.Turnout
                or AutomationEffectKind.SignalAspect
                or AutomationEffectKind.Whistle))
        {
            return $"Address field is invalid for effect kind '{effect.Kind}'.";
        }

        if (effect.LocomotiveId is not null
            && effect.Kind is not (AutomationEffectKind.Command
                or AutomationEffectKind.Drive
                or AutomationEffectKind.Function
                or AutomationEffectKind.Whistle))
        {
            return $"LocomotiveId field is invalid for effect kind '{effect.Kind}'.";
        }

        return null;
    }

    private static string? ValidateInvocationPredicate(InvocationExpectation invocation)
    {
        var structural = invocation.FindIssues();
        return structural.Count > 0 ? structural[0] : null;
    }

    private static string? ValidateStatePredicate(StateExpectation state)
    {
        var structural = state.FindIssues();
        if (structural.Count > 0)
        {
            return structural[0];
        }

        if (state.TargetKind == AutomationStateTargetKind.Counter
            && (state.JourneyId is not null
                || state.ExpectedIsActive is not null
                || state.ExpectedCurrentStopId is not null
                || state.ExpectedCurrentStopIndex is not null))
        {
            return "Counter StateExpectation cannot specify journey state fields.";
        }

        if (state.TargetKind == AutomationStateTargetKind.Journey
            && (state.InPort is not null || state.ExpectedCount is not null))
        {
            return "Journey StateExpectation cannot specify counter state fields.";
        }

        return null;
    }

    private static AutomationComparisonOutcome FailInvalid(AutomationExpectation expectation, string issue) => new()
    {
        ExpectationId = expectation.Id,
        Label = expectation.Label,
        Passed = false,
        FailureCode = "comparison.invalid_predicate",
        ExpectedSummary = "Valid typed expectation predicate",
        ActualSummary = issue
    };

    private static string FormatConstraint(OccurrenceConstraint constraint) =>
        constraint.MinCount == constraint.MaxCount
            ? string.Format(CultureInfo.InvariantCulture, "Exact({0})", constraint.MinCount)
            : string.Format(CultureInfo.InvariantCulture, "Range({0}..{1})", constraint.MinCount, constraint.MaxCount);

    private static string FormatWindow(AutomationTimeWindow? window) => window is null
        ? "whole trace"
        : string.Format(
            CultureInfo.InvariantCulture,
            "ticks [{0}..{1}]",
            window.FromTicks?.ToString(CultureInfo.InvariantCulture) ?? "0",
            window.ToTicks?.ToString(CultureInfo.InvariantCulture) ?? "*");

    private static string DescribeOccurrencePredicate(AutomationExpectation predicate, AutomationTimeWindow? window) => predicate switch
    {
        EffectExpectation effect => DescribeEffectPredicate(effect, window),
        InvocationExpectation invocation => DescribeInvocationPredicate(invocation, window),
        StateExpectation state => DescribeTransitionPredicate(state, window),
        _ => predicate.GetType().Name
    };

    private static string DescribeEffectPredicate(EffectExpectation effect, AutomationTimeWindow? window)
    {
        var fields = new List<string> { effect.Kind.ToString() };
        if (effect.WorkflowId is { } wfId) fields.Add($"WorkflowId={wfId}");
        if (effect.ActionId is { } actionId) fields.Add($"ActionId={actionId}");
        if (effect.JourneyId is { } journeyId) fields.Add($"JourneyId={journeyId}");
        if (effect.LocomotiveId is { } locoId) fields.Add($"LocomotiveId={locoId}");
        if (effect.InPort is { } inPort) fields.Add(string.Format(CultureInfo.InvariantCulture, "InPort={0}", inPort));
        if (effect.Address is { } address) fields.Add(string.Format(CultureInfo.InvariantCulture, "Address={0}", address));
        if (effect.Speed is { } speed) fields.Add(string.Format(CultureInfo.InvariantCulture, "Speed={0}", speed));
        if (effect.Direction is not null) fields.Add($"Direction={effect.Direction}");
        if (effect.FunctionIndex is { } fnIdx) fields.Add(string.Format(CultureInfo.InvariantCulture, "FunctionIndex={0}", fnIdx));
        if (effect.SignalAspect is { } aspect) fields.Add($"SignalAspect={aspect}");
        if (effect.TextContains is not null) fields.Add("TextFilterSpecified");
        if (effect.PathContains is not null) fields.Add("PathFilterSpecified");
        if (effect.DisplayDeviceId is { } displayId) fields.Add($"DisplayDeviceId={displayId}");
        if (effect.TargetStationId is { } stationId) fields.Add($"TargetStationId={stationId}");
        return $"Effect({string.Join(", ", fields)}) in {FormatWindow(window)}";
    }

    private static (string Detail, long? FirstObservedSequence) DescribeObservedEffectsOfKind(
        AutomationEffectKind kind,
        AutomationTimeWindow? window,
        IReadOnlyList<AutomationTraceEntry> entries)
    {
        var observedEntries = entries
            .Where(e => e.Kind == AutomationTraceEntryKind.EffectRecorded
                && e.Effect?.Kind == kind
                && IsInWindow(e.VirtualTicks, window))
            .Take(3)
            .ToArray();

        if (observedEntries.Length == 0)
        {
            return ($"no {kind} effects in {FormatWindow(window)}", null);
        }

        var observed = observedEntries.Select(e => DescribeRecordedEffect(e.Effect!)).ToArray();
        return ($"observed {kind} in {FormatWindow(window)}: [{string.Join("; ", observed)}]", observedEntries[0].Sequence);
    }

    private static string DescribeRecordedEffect(AutomationRecordedEffect effect)
    {
        var fields = new List<string>();
        if (effect.Address is { } address) fields.Add(string.Format(CultureInfo.InvariantCulture, "Address={0}", address));
        if (effect.Speed is { } speed) fields.Add(string.Format(CultureInfo.InvariantCulture, "Speed={0}", speed));
        if (effect.Direction is not null) fields.Add($"Direction={effect.Direction}");
        if (effect.FunctionIndex is { } fnIdx) fields.Add(string.Format(CultureInfo.InvariantCulture, "FunctionIndex={0}", fnIdx));
        if (effect.IsOn is { } isOn) fields.Add($"IsOn={isOn}");
        if (effect.SignalAspect is { } aspect) fields.Add($"SignalAspect={aspect}");
        if (effect.SanitizedPath is not null) fields.Add($"Path={effect.SanitizedPath}");
        if (effect.RenderedText is not null) fields.Add($"Text='{effect.RenderedText}'");
        if (effect.DisplayDeviceId is { } displayId) fields.Add($"DisplayDeviceId={displayId}");
        if (effect.TargetStationId is { } stationId) fields.Add($"TargetStationId={stationId}");
        if (effect.InPort is { } inPort) fields.Add(string.Format(CultureInfo.InvariantCulture, "InPort={0}", inPort));
        if (effect.LocomotiveId is { } locoId) fields.Add($"LocomotiveId={locoId}");
        return fields.Count > 0 ? string.Join(", ", fields) : effect.Kind.ToString();
    }

    private static string DescribeInvocationPredicate(InvocationExpectation invocation, AutomationTimeWindow? window) =>
        $"Invocation(Workflow={invocation.WorkflowId?.ToString() ?? "*"}, Journey={invocation.JourneyId?.ToString() ?? "*"}, InPort={invocation.InPort?.ToString(CultureInfo.InvariantCulture) ?? "*"}) in {FormatWindow(window)}";

    private static string DescribeTransitionPredicate(StateExpectation state, AutomationTimeWindow? window)
    {
        if (state.TargetKind == AutomationStateTargetKind.Counter)
        {
            return $"CounterTransition(InPort={state.InPort?.ToString(CultureInfo.InvariantCulture) ?? "*"}, Count={state.ExpectedCount?.ToString(CultureInfo.InvariantCulture) ?? "*"}) in {FormatWindow(window)}";
        }

        var parts = new List<string> { $"Journey={state.JourneyId?.ToString() ?? "*"}" };
        if (state.ExpectedIsActive is { } active) parts.Add($"IsActive={active}");
        if (state.ExpectedCurrentStopIndex is { } idx) parts.Add(string.Format(CultureInfo.InvariantCulture, "StopIndex={0}", idx));
        if (state.ExpectedCurrentStopId is { } stopId) parts.Add($"StopId={stopId}");
        return $"JourneyTransition({string.Join(", ", parts)}) in {FormatWindow(window)}";
    }

    private static string DescribeJourneySnapshotExpectation(StateExpectation state)
    {
        var parts = new List<string>();
        if (state.ExpectedIsActive is { } active)
        {
            parts.Add($"IsActive={active}");
        }

        if (state.ExpectedCurrentStopIndex is { } idx)
        {
            parts.Add(string.Format(CultureInfo.InvariantCulture, "StopIndex={0}", idx));
        }

        if (state.ExpectedCurrentStopId is { } stopId)
        {
            parts.Add($"StopId={stopId}");
        }

        var fields = parts.Count > 0 ? string.Join(", ", parts) : "(any)";
        return $"{state.Scope} Journey[{state.JourneyId}]: {fields}";
    }
}
