// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Protocol;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioComparisonTests
{
    private static readonly long[] ExpectedSeq2 = [2L];
    private static readonly long[] ExpectedSeq3 = [3L];
    private static readonly long[] ExpectedSeq1To4 = [1L, 2L, 3L, 4L];
    private static readonly long[] ExpectedSeq2To3 = [2L, 3L];
    private static readonly long[] ExpectedSeq1To2 = [1L, 2L];
    private static readonly long[] ExpectedSeq3To4 = [3L, 4L];

    [Test]
    public static void EffectPredicate_UnspecifiedFieldsAreWildcards_AndUnrelatedEffectsDoNotFail()
    {
        var workflowId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var journeyId = Guid.NewGuid();

        var trace = CreateSealedTrace(
            EffectEntry(1, 0, AutomationEffectKind.Audio, workflowId, Guid.NewGuid(), journeyId, inPort: 1, sanitizedPath: "bell.wav"),
            EffectEntry(2, 100, AutomationEffectKind.Command, workflowId, actionId, journeyId, inPort: 2, address: 12, speed: 40, direction: "Forward"),
            EffectEntry(3, 200, AutomationEffectKind.Display, workflowId, Guid.NewGuid(), journeyId, inPort: 2, displayDeviceId: Guid.NewGuid()));

        var scenario = new AutomationScenario { Name = "PartialWildcard" };
        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 12
        });

        var result = AutomationScenarioComparer.Compare(
            scenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.HasExpectations, Is.True);
            Assert.That(result.AllPassed, Is.True);
            Assert.That(result.FirstMismatch, Is.Null);
            Assert.That(result.Outcomes, Has.Count.EqualTo(1));
            Assert.That(result.Outcomes[0].MatchedTraceSequences, Is.EqualTo(ExpectedSeq2));
        }
    }

    [Test]
    public static void TimeWindow_MissingCoversWholeTrace_AndPresentIsInclusiveOnVirtualBounds()
    {
        var trace = CreateSealedTrace(
            EffectEntry(1, 99, AutomationEffectKind.Command, address: 10),
            EffectEntry(2, 100, AutomationEffectKind.Command, address: 10),
            EffectEntry(3, 200, AutomationEffectKind.Command, address: 10),
            EffectEntry(4, 201, AutomationEffectKind.Command, address: 10));

        var wholeTraceExp = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 10,
            Count = OccurrenceConstraint.Exact(4)
        };
        var inclusiveWindowExp = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 10,
            TimeWindow = new AutomationTimeWindow { FromTicks = 100, ToTicks = 200 },
            Count = OccurrenceConstraint.Exact(2)
        };
        var lowerOpenExp = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 10,
            TimeWindow = new AutomationTimeWindow { FromTicks = null, ToTicks = 100 },
            Count = OccurrenceConstraint.Exact(2)
        };
        var upperOpenExp = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 10,
            TimeWindow = new AutomationTimeWindow { FromTicks = 200, ToTicks = null },
            Count = OccurrenceConstraint.Exact(2)
        };

        var scenario = new AutomationScenario { Name = "Windows" };
        scenario.Expectations.Add(wholeTraceExp);
        scenario.Expectations.Add(inclusiveWindowExp);
        scenario.Expectations.Add(lowerOpenExp);
        scenario.Expectations.Add(upperOpenExp);

        var result = AutomationScenarioComparer.Compare(
            scenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AllPassed, Is.True);
            Assert.That(result.Outcomes[0].MatchedTraceSequences, Is.EqualTo(ExpectedSeq1To4));
            Assert.That(result.Outcomes[1].MatchedTraceSequences, Is.EqualTo(ExpectedSeq2To3));
            Assert.That(result.Outcomes[2].MatchedTraceSequences, Is.EqualTo(ExpectedSeq1To2));
            Assert.That(result.Outcomes[3].MatchedTraceSequences, Is.EqualTo(ExpectedSeq3To4));
        }
    }

    [Test]
    public static void OccurrenceConstraint_DefaultExactOne_Range_AndExceededMaximum_AreEnforced()
    {
        var traceTwoMatches = CreateSealedTrace(
            EffectEntry(1, 0, AutomationEffectKind.Command, address: 5),
            EffectEntry(2, 10, AutomationEffectKind.Command, address: 5),
            EffectEntry(3, 20, AutomationEffectKind.Audio, sanitizedPath: "horn.wav"));

        var defaultExactOne = new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 5 };
        var rangeOneToTwo = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 5,
            Count = OccurrenceConstraint.Range(1, 2)
        };
        var exactTwo = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 5,
            Count = OccurrenceConstraint.Exact(2)
        };
        var exceededRangeZeroToOne = new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 5,
            Count = OccurrenceConstraint.Range(0, 1)
        };

        var scenario = new AutomationScenario { Name = "Counts" };
        scenario.Expectations.Add(rangeOneToTwo);
        scenario.Expectations.Add(exactTwo);
        scenario.Expectations.Add(defaultExactOne);
        scenario.Expectations.Add(exceededRangeZeroToOne);

        var result = AutomationScenarioComparer.Compare(
            scenario,
            traceTwoMatches,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AllPassed, Is.False);
            Assert.That(result.Outcomes, Has.Count.EqualTo(4));
            Assert.That(result.Outcomes[0].Passed, Is.True);
            Assert.That(result.Outcomes[1].Passed, Is.True);
            Assert.That(result.Outcomes[2].Passed, Is.False);
            Assert.That(result.Outcomes[2].FailureCode, Is.EqualTo("comparison.count_mismatch"));
            Assert.That(result.Outcomes[3].Passed, Is.False);
            Assert.That(result.FirstMismatch, Is.SameAs(result.Outcomes[2]));
        }
    }

    [Test]
    public static void AbsenceExpectation_EnforcesZeroInWindow_EvenWhenUnrelatedEffectsOccur()
    {
        var trace = CreateSealedTrace(
            EffectEntry(1, 100, AutomationEffectKind.Audio, sanitizedPath: "station.wav"),
            EffectEntry(2, 200, AutomationEffectKind.Command, address: 12),
            EffectEntry(3, 500, AutomationEffectKind.Script, sanitizedPath: "deploy.ps1"));

        var passAbsenceUnrelated = new AbsenceExpectation
        {
            Target = new EffectExpectation { Kind = AutomationEffectKind.SignalAspect, SignalAspect = SignalAspect.Hp0 }
        };
        var passAbsenceOutsideWindow = new AbsenceExpectation
        {
            Target = new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 12 },
            TimeWindow = new AutomationTimeWindow { FromTicks = 300, ToTicks = 600 }
        };
        var failAbsence = new AbsenceExpectation
        {
            Target = new EffectExpectation { Kind = AutomationEffectKind.Script, PathContains = "deploy.ps1" }
        };

        var scenario = new AutomationScenario { Name = "Absence" };
        scenario.Expectations.Add(passAbsenceUnrelated);
        scenario.Expectations.Add(passAbsenceOutsideWindow);
        scenario.Expectations.Add(failAbsence);

        var result = AutomationScenarioComparer.Compare(
            scenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AllPassed, Is.False);
            Assert.That(result.Outcomes[0].Passed, Is.True);
            Assert.That(result.Outcomes[1].Passed, Is.True);
            Assert.That(result.Outcomes[2].Passed, Is.False);
            Assert.That(result.Outcomes[2].FailureCode, Is.EqualTo("comparison.absence_violated"));
            Assert.That(result.Outcomes[2].MatchedTraceSequences, Is.EqualTo(ExpectedSeq3));
            Assert.That(result.FirstMismatch, Is.SameAs(result.Outcomes[2]));
        }
    }

    [Test]
    public static void InvocationAndAllEffectKinds_MatchSelectedFieldsAccurately()
    {
        var wfId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var journeyId = Guid.NewGuid();
        var locoId = Guid.NewGuid();
        var displayId = Guid.NewGuid();
        var stopId = Guid.NewGuid();

        var trace = CreateSealedTrace(
            new AutomationTraceEntry
            {
                Sequence = 1,
                VirtualTicks = 0,
                TimestampUtc = VirtualAutomationClock.EpochUtc,
                CorrelationId = Guid.NewGuid(),
                Kind = AutomationTraceEntryKind.WorkflowInvoked,
                WorkflowId = wfId,
                JourneyId = journeyId,
                InPort = 3,
                WorkflowKind = WorkflowLifecycleKind.WorkflowStarted
            },
            EffectEntry(2, 0, AutomationEffectKind.Command, wfId, actionId, journeyId, inPort: 3, address: 14, speed: 60, direction: "Backward"),
            EffectEntry(3, 0, AutomationEffectKind.Announcement, wfId, Guid.NewGuid(), journeyId, inPort: 3, renderedText: "Train arriving at Central"),
            EffectEntry(4, 0, AutomationEffectKind.SignalAspect, wfId, Guid.NewGuid(), journeyId, inPort: 3, address: 201, signalAspect: SignalAspect.Ks1),
            EffectEntry(5, 0, AutomationEffectKind.Display, wfId, Guid.NewGuid(), journeyId, inPort: 3, displayDeviceId: displayId),
            EffectEntry(6, 0, AutomationEffectKind.ChangeJourneyStop, wfId, Guid.NewGuid(), journeyId, inPort: 3, targetStationId: stopId),
            EffectEntry(7, 0, AutomationEffectKind.Whistle, inPort: 3, locomotiveId: locoId, address: 7, functionIndex: 2, isOn: true));

        var scenario = new AutomationScenario { Name = "AllKinds" };
        scenario.Expectations.Add(new InvocationExpectation { WorkflowId = wfId, JourneyId = journeyId, InPort = 3 });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 14, Speed = 60, Direction = "forward" }); // deliberate Direction mismatch
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Announcement, TextContains = "Central" });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.SignalAspect, SignalAspect = SignalAspect.Ks1, Address = 201 });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Display, DisplayDeviceId = displayId });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.ChangeJourneyStop, TargetStationId = stopId });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Whistle, LocomotiveId = locoId, FunctionIndex = 2 });

        var result = AutomationScenarioComparer.Compare(
            scenario,
            trace,
            AutomationInitialStateSnapshot.Empty,
            AutomationInitialStateSnapshot.Empty);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AllPassed, Is.False);
            Assert.That(result.Outcomes[0].Passed, Is.True);
            Assert.That(result.Outcomes[1].Passed, Is.False);
            Assert.That(result.Outcomes[2].Passed, Is.True);
            Assert.That(result.Outcomes[3].Passed, Is.True);
            Assert.That(result.Outcomes[4].Passed, Is.True);
            Assert.That(result.Outcomes[5].Passed, Is.True);
            Assert.That(result.Outcomes[6].Passed, Is.True);
            Assert.That(result.FirstMismatch, Is.SameAs(result.Outcomes[1]));
        }
    }

    [Test]
    public static async Task RunAsync_DeliberatePayloadAndCountFailure_IdentifiesFirstMismatchAndRetainsAllOutcomesAndTrace()
    {
        var (project, scenario, workflow, journey) = CreateRunnableScenario();
        var passInvocation = new InvocationExpectation { WorkflowId = workflow.Id, JourneyId = journey.Id, InPort = 1 };
        var failCommandAddress = new EffectExpectation { Kind = AutomationEffectKind.Command, Address = 999 };
        var passCounterFinal = new StateExpectation
        {
            Scope = AutomationStateScope.Final,
            TargetKind = AutomationStateTargetKind.Counter,
            InPort = 1,
            ExpectedCount = 1
        };
        var failAbsence = new AbsenceExpectation { Target = new EffectExpectation { Kind = AutomationEffectKind.Command } };

        scenario.Expectations.Add(passInvocation);
        scenario.Expectations.Add(failCommandAddress);
        scenario.Expectations.Add(passCounterFinal);
        scenario.Expectations.Add(failAbsence);

        var service = new AutomationTestbenchService();
        var runResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runResult.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(runResult.ErrorCode, Is.Null);
            Assert.That(runResult.ComparisonOutcomes, Has.Count.EqualTo(4));
            Assert.That(runResult.ComparisonOutcomes[0].Passed, Is.True);
            Assert.That(runResult.ComparisonOutcomes[1].Passed, Is.False);
            Assert.That(runResult.ComparisonOutcomes[2].Passed, Is.True);
            Assert.That(runResult.ComparisonOutcomes[3].Passed, Is.False);
            Assert.That(runResult.FirstFailedExpectationId, Is.EqualTo(failCommandAddress.Id));
            Assert.That(runResult.FirstMismatch, Is.SameAs(runResult.ComparisonOutcomes[1]));
            Assert.That(runResult.FirstMismatch!.ExpectedSummary, Does.Contain("Address=999"));
            Assert.That(runResult.FirstMismatch.ActualSummary, Does.Contain("Address=12"));
            Assert.That(runResult.FirstMismatch.FirstRelatedSequence, Is.Not.Null);
            Assert.That(runResult.Trace.IsComplete, Is.True);
            Assert.That(runResult.Trace.Entries, Is.Not.Empty);
        }
    }

    [Test]
    public static async Task CommandToAmbiguousSharedLocoAddress_DoesNotPassLocomotiveSpecificExpectation()
    {
        var locoA = new Locomotive { Name = "LocoA", DigitalAddress = 12 };
        var locoB = new Locomotive { Name = "LocoB", DigitalAddress = 12 };
        var workflow = new Workflow
        {
            Name = "SharedAddrCmd",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "Drive12",
                    Type = ActionType.Command,
                    Command = new CommandActionPayload
                    {
                        BytesBase64 = Convert.ToBase64String(Z21Command.BuildSetLocoDrive(12, 40, forward: true)),
                        Encoding = 2,
                        Address = 12,
                        Speed = 40,
                        Direction = "Forward"
                    }
                }
            ]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });
        var project = new Project
        {
            Name = "AmbiguousLocoProject",
            Locomotives = [locoA, locoB],
            Workflows = [workflow],
            Journeys = [journey]
        };

        var scenario = new AutomationScenario { Name = "AmbiguousLoco" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Command, LocomotiveId = locoA.Id });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(result.Trace.RecordedEffects.Single().Address, Is.EqualTo(12));
            Assert.That(result.Trace.RecordedEffects.Single().LocomotiveId, Is.Null);
        }
    }

    [Test]
    public static async Task CommandSemanticFieldsDisagreeingWithStoredBytes_UseSemanticFieldsAndResolveLocomotiveId()
    {
        var loco12 = new Locomotive { Name = "BR 218", DigitalAddress = 12 };
        var loco99 = new Locomotive { Name = "BR 103", DigitalAddress = 99 };
        var encodedBytes = Convert.ToBase64String(Z21Command.BuildSetLocoDrive(12, 50, forward: true));

        var workflow = new Workflow
        {
            Name = "DisagreeingMetadata",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "Drive12",
                    Type = ActionType.Command,
                    Command = new CommandActionPayload
                    {
                        // Deliberately stale stored bytes disagreeing with the authoritative semantic fields:
                        BytesBase64 = encodedBytes,
                        Encoding = 2,
                        Address = 99,
                        Speed = 10,
                        Direction = "Backward"
                    }
                }
            ]
        };

        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });
        var project = new Project
        {
            Name = "BytesAuthorityProject",
            Locomotives = [loco12, loco99],
            Workflows = [workflow],
            Journeys = [journey]
        };

        var baseScenario = new AutomationScenario { Name = "BytesAuthority" };
        baseScenario.SelectedJourneyIds.Add(journey.Id);
        baseScenario.SelectedWorkflowIds.Add(workflow.Id);
        baseScenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        baseScenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });

        var actualMatchScenario = CloneScenarioWithExpectation(baseScenario, new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 99,
            Speed = 10,
            Direction = "Backward",
            LocomotiveId = loco99.Id
        });
        var staleMetadataScenario = CloneScenarioWithExpectation(baseScenario, new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 12
        });

        var service = new AutomationTestbenchService();
        var actualResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = actualMatchScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var staleResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = staleMetadataScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(actualResult.Status, Is.EqualTo(AutomationRunStatus.Passed));
            Assert.That(staleResult.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(staleResult.FirstMismatch!.ExpectedSummary, Does.Contain("Address=12"));
            Assert.That(staleResult.FirstMismatch.ActualSummary, Does.Contain("Address=99"));
        }
    }

    [Test]
    public static async Task CoalescedWhistle_CompoundPortAndLocomotivePredicate_RequiresSameContributor()
    {
        var locoA = new Locomotive { Name = "LocoA", DigitalAddress = 7 };
        var locoB = new Locomotive { Name = "LocoB", DigitalAddress = 7 };
        var ruleA = new LocomotiveWhistleRule { LocomotiveId = locoA.Id, InPort = 1, FunctionIndex = 2, ActiveDurationMilliseconds = 100, Enabled = true };
        var ruleB = new LocomotiveWhistleRule { LocomotiveId = locoB.Id, InPort = 2, FunctionIndex = 2, ActiveDurationMilliseconds = 150, Enabled = true };

        var project = new Project
        {
            Name = "CoalescedCompoundProject",
            Locomotives = [locoA, locoB],
            LocomotiveWhistleRules = [ruleA, ruleB]
        };

        var baseScenario = new AutomationScenario { Name = "CoalescedCompound" };
        baseScenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        baseScenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(20).Ticks, Order = 0, InPort = 2, IsActive = true });

        var validCompound = CloneScenarioWithExpectation(baseScenario, new EffectExpectation
        {
            Kind = AutomationEffectKind.Whistle,
            InPort = 1,
            LocomotiveId = locoA.Id,
            Count = OccurrenceConstraint.Exact(2)
        });
        var crossContributor = CloneScenarioWithExpectation(baseScenario, new EffectExpectation
        {
            Kind = AutomationEffectKind.Whistle,
            InPort = 1,
            LocomotiveId = locoB.Id
        });

        var service = new AutomationTestbenchService();
        var validResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = validCompound,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);
        var crossResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = crossContributor,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validResult.Status, Is.EqualTo(AutomationRunStatus.Passed));
            Assert.That(crossResult.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
        }
    }

    [Test]
    public static async Task PlayAsync_DistinguishesPassedMismatchInvalidExecutionFailedCancelledAndNoExpectations()
    {
        var service = new AutomationTestbenchService();

        // 1. CompletedWithoutExpectations
        var (noExpProject, noExpScenario, wf1, journey1) = CreateRunnableScenario();
        var noExpControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = noExpProject,
            Scenario = noExpScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        // 2. Passed
        var passScenario = CloneScenarioWithExpectation(noExpScenario, new InvocationExpectation
        {
            WorkflowId = wf1.Id,
            JourneyId = journey1.Id,
            InPort = 1
        });
        var passControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = noExpProject,
            Scenario = passScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        // 3. Mismatch
        var mismatchScenario = CloneScenarioWithExpectation(noExpScenario, new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            Address = 777
        });
        var mismatchControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = noExpProject,
            Scenario = mismatchScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        // 4. InvalidScenario
        var invalidScenario = new AutomationScenario { Name = " " };
        var invalidControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = noExpProject,
            Scenario = invalidScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        // 5. ExecutionFailed (unselected active journey triggers failing workflow at execution time; failure takes precedence over Passed/Mismatch)
        var (failProject, failScenario, _, _) = CreateRunnableScenario(throwInAction: true, selectTargets: false);
        failScenario.Expectations.Add(new AbsenceExpectation { Target = new EffectExpectation { Kind = AutomationEffectKind.Command } });
        var failControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = failProject,
            Scenario = failScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        // 6. Cancelled
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync().ConfigureAwait(false);
        var cancelResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = noExpProject,
            Scenario = passScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }, cts.Token).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(noExpControl.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(noExpControl.RunResult!.ComparisonOutcomes, Is.Empty);

            Assert.That(passControl.State, Is.EqualTo(AutomationRunnerState.Passed));
            Assert.That(passControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.Passed));
            Assert.That(passControl.RunResult.FirstMismatch, Is.Null);
            Assert.That(passControl.RunResult.ComparisonOutcomes, Has.Count.EqualTo(1));

            Assert.That(mismatchControl.State, Is.EqualTo(AutomationRunnerState.Mismatch));
            Assert.That(mismatchControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(mismatchControl.RunResult.FirstMismatch, Is.Not.Null);

            Assert.That(invalidControl.State, Is.EqualTo(AutomationRunnerState.InvalidScenario));
            Assert.That(invalidControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));

            Assert.That(failControl.State, Is.EqualTo(AutomationRunnerState.ExecutionFailed));
            Assert.That(failControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.ExecutionFailed));
            Assert.That(failControl.RunResult.ComparisonOutcomes, Is.Empty);

            Assert.That(cancelResult.Status, Is.EqualTo(AutomationRunStatus.Cancelled));
            Assert.That(cancelResult.ComparisonOutcomes, Is.Empty);
        }
    }

    private static AutomationTrace CreateSealedTrace(params AutomationTraceEntry[] entries) =>
        new(entries, isSealed: true);

    private static AutomationTraceEntry EffectEntry(
        long sequence,
        long virtualTicks,
        AutomationEffectKind kind,
        Guid? workflowId = null,
        Guid? actionId = null,
        Guid? journeyId = null,
        uint? inPort = null,
        Guid? locomotiveId = null,
        int? address = null,
        int? speed = null,
        string? direction = null,
        int? functionIndex = null,
        bool? isOn = null,
        SignalAspect? signalAspect = null,
        string? renderedText = null,
        string? sanitizedPath = null,
        Guid? displayDeviceId = null,
        Guid? targetStationId = null) => new()
        {
            Sequence = sequence,
            VirtualTicks = virtualTicks,
            TimestampUtc = VirtualAutomationClock.EpochUtc.AddTicks(virtualTicks),
            CorrelationId = Guid.NewGuid(),
            Kind = AutomationTraceEntryKind.EffectRecorded,
            WorkflowId = workflowId,
            ActionId = actionId,
            JourneyId = journeyId,
            InPort = inPort,
            Effect = new AutomationRecordedEffect
            {
                Kind = kind,
                WorkflowId = workflowId,
                ActionId = actionId,
                JourneyId = journeyId,
                InPort = inPort,
                LocomotiveId = locomotiveId,
                Address = address,
                Speed = speed,
                Direction = direction,
                FunctionIndex = functionIndex,
                IsOn = isOn,
                SignalAspect = signalAspect,
                RenderedText = renderedText,
                SanitizedPath = sanitizedPath,
                DisplayDeviceId = displayDeviceId,
                TargetStationId = targetStationId
            }
        };

    private static (Project Project, AutomationScenario Scenario, Workflow Workflow, Journey Journey) CreateRunnableScenario(
        bool throwInAction = false,
        bool selectTargets = true)
    {
        var workflow = new Workflow
        {
            Name = "RunCmd",
            Actions =
            [
                throwInAction
                    ? new WorkflowAction { Name = "Bad", Type = ActionType.Command, Command = null }
                    : new WorkflowAction
                    {
                        Name = "Cmd",
                        Type = ActionType.Command,
                        Command = new CommandActionPayload
                        {
                            BytesBase64 = Convert.ToBase64String(Z21Command.BuildSetLocoDrive(12, 50, forward: true)),
                            Encoding = 2,
                            Address = 12,
                            Speed = 50,
                            Direction = "Forward"
                        }
                    }
            ]
        };

        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "CompareProject", Workflows = [workflow], Journeys = [journey] };
        var scenario = new AutomationScenario { Name = "CompareScenario" };
        if (selectTargets)
        {
            scenario.SelectedJourneyIds.Add(journey.Id);
            scenario.SelectedWorkflowIds.Add(workflow.Id);
        }

        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        return (project, scenario, workflow, journey);
    }

    private static AutomationScenario CloneScenarioWithExpectation(AutomationScenario source, AutomationExpectation expectation)
    {
        var clone = new AutomationScenario { Name = source.Name + "_" + expectation.Id.ToString("N")[..6] };
        foreach (var j in source.SelectedJourneyIds)
        {
            clone.SelectedJourneyIds.Add(j);
        }

        foreach (var w in source.SelectedWorkflowIds)
        {
            clone.SelectedWorkflowIds.Add(w);
        }

        foreach (var s in source.InitialState.JourneyStates)
        {
            clone.InitialState.JourneyStates.Add(new JourneyInitialState
            {
                JourneyId = s.JourneyId,
                IsActive = s.IsActive,
                CurrentStopId = s.CurrentStopId,
                CurrentStopIndex = s.CurrentStopIndex
            });
        }

        foreach (var i in source.Inputs.OfType<FeedbackSyntheticInput>())
        {
            clone.Inputs.Add(new FeedbackSyntheticInput
            {
                Id = i.Id,
                AtTicks = i.AtTicks,
                Order = i.Order,
                InPort = i.InPort,
                IsActive = i.IsActive
            });
        }

        clone.Expectations.Add(expectation);
        return clone;
    }
}
