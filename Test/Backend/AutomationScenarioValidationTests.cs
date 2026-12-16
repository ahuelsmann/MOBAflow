// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Interface;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Domain;
using Moba.Domain.Enum;

using Moq;

[TestFixture]
internal static class AutomationScenarioValidationTests
{
    [Test]
    public static async Task MissingOrLiveExecutionTarget_IsRejectedBeforeGraphOrEffects()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        var service = new AutomationTestbenchService();
        var liveRuntime = new Mock<IMobaRuntime>(MockBehavior.Strict);

        var nullTargetResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = null
        }).ConfigureAwait(false);

        var liveTargetResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = liveRuntime.Object
        }).ConfigureAwait(false);

        var explicitLiveTargetResult = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.ForLiveRuntime(liveRuntime.Object)
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullTargetResult.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
            Assert.That(nullTargetResult.ValidationIssues, Is.Not.Empty);
            Assert.That(nullTargetResult.Trace.Entries, Is.Empty);

            Assert.That(liveTargetResult.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
            Assert.That(liveTargetResult.ValidationIssues, Is.Not.Empty);
            Assert.That(liveTargetResult.Trace.Entries, Is.Empty);

            Assert.That(explicitLiveTargetResult.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
            Assert.That(explicitLiveTargetResult.ValidationIssues, Is.Not.Empty);
            Assert.That(explicitLiveTargetResult.Trace.Entries, Is.Empty);
        }

        liveRuntime.VerifyNoOtherCalls();
    }

    [Test]
    public static void Validator_RejectsInvalidIdsNamesDuplicatePairsAndInvalidSpeed()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        scenario.Id = Guid.Empty;
        scenario.Name = "   ";
        scenario.PlaybackSpeed = 0.0;
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            Id = scenario.Inputs[0].Id,
            AtTicks = scenario.Inputs[0].AtTicks,
            Order = scenario.Inputs[0].Order,
            InPort = 0
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = -1,
            Order = -2,
            InPort = 1
        });
        var sibling = new AutomationScenario { Id = Guid.NewGuid(), Name = "Other" };

        var validator = new AutomationScenarioValidator();
        var result = validator.Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench, new[] { sibling });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Id"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Name"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("PlaybackSpeed"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Duplicate synthetic input"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("InPort"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("AtTicks"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Order"));
        }
    }

    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    [TestCase(double.NegativeInfinity)]
    [TestCase(-1.0)]
    public static void Validator_RejectsNonFiniteOrNonPositivePlaybackSpeed(double speed)
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        scenario.PlaybackSpeed = speed;

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        Assert.That(result.IsValid, Is.False);
    }

    [Test]
    public static void Validator_RequiresExplicitInitialStateForEveryJourneyWithoutInheritingCapturedActivation()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        var secondJourney = new Journey { Name = "Secondary", IsActive = true };
        project.Journeys.Add(secondJourney);

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Missing explicit initial state"));
        }
    }

    [Test]
    public static void Validator_RejectsMismatchedOrOutOfRangeJourneyStopAndEmptyJourneyStops()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        journey.Stations.AddRange(new[] { stop1, stop2 });

        scenario.InitialState.JourneyStates[0].CurrentStopId = stop2.Id;
        scenario.InitialState.JourneyStates[0].CurrentStopIndex = 0;

        var mismatchResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        scenario.InitialState.JourneyStates[0].CurrentStopIndex = 5;
        var outOfRangeResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        journey.Stations.Clear();
        scenario.InitialState.JourneyStates[0].CurrentStopId = stop1.Id;
        scenario.InitialState.JourneyStates[0].CurrentStopIndex = 0;
        var emptyWithStopResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mismatchResult.IsValid, Is.False);
            Assert.That(outOfRangeResult.IsValid, Is.False);
            Assert.That(emptyWithStopResult.IsValid, Is.False);
        }
    }

    [Test]
    public static void Validator_RejectsSelectedWorkflowNotRunnableInSelectedInitiallyActiveJourney()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        var unassignedWorkflow = new Workflow
        {
            Name = "Unassigned",
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        project.Workflows.Add(unassignedWorkflow);

        // Case 1: workflow is not assigned to any event entry.
        scenario.SelectedWorkflowIds.Add(unassignedWorkflow.Id);
        var unassignedResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        // Case 2: assigned to a disabled event entry.
        scenario.SelectedWorkflowIds.Clear();
        var disabledWorkflow = new Workflow
        {
            Name = "DisabledEntry",
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        project.Workflows.Add(disabledWorkflow);
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 2, Count = 1, WorkflowId = disabledWorkflow.Id, Enabled = false });
        scenario.SelectedWorkflowIds.Add(disabledWorkflow.Id);
        var disabledEntryResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        // Case 3: assigned to an enabled event on an initially INACTIVE journey.
        journey.EventPlan.Events[1].Enabled = true;
        scenario.InitialState.JourneyStates[0].IsActive = false;
        var inactiveJourneyResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unassignedResult.IsValid, Is.False);
            Assert.That(disabledEntryResult.IsValid, Is.False);
            Assert.That(inactiveJourneyResult.IsValid, Is.False);
        }
    }

    [Test]
    public static void Validator_AllowsAbsenceExpectationOnKnownUnassignedWorkflowAndRejectsUnknownWorkflow()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        var knownUnassigned = new Workflow
        {
            Name = "KnownUnassigned",
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        project.Workflows.Add(knownUnassigned);

        scenario.Expectations.Add(new AbsenceExpectation
        {
            Target = new InvocationExpectation { WorkflowId = knownUnassigned.Id }
        });

        var validResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        scenario.Expectations.Add(new AbsenceExpectation
        {
            Target = new InvocationExpectation { WorkflowId = Guid.NewGuid() }
        });

        var unknownResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validResult.IsValid, Is.True, string.Join("; ", validResult.Issues.Select(i => i.Message)));
            Assert.That(unknownResult.IsValid, Is.False);
        }
    }

    [Test]
    public static void Validator_RejectsMalformedSelectedActionPayloadAndIllegalEffectPredicateField()
    {
        var (project, scenario, _, workflow) = CreateValidProjectAndScenario();
        workflow.Actions.Add(new WorkflowAction
        {
            Name = "BrokenScript",
            Type = ActionType.ExecuteScript,
            PowerShell = new PowerShellActionPayload { ScriptPath = "   " }
        });

        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            SignalAspect = SignalAspect.Ks1
        });

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Issues, Has.Count.GreaterThanOrEqualTo(2));
        }
    }

    [Test]
    public static void Validator_AllowsEqualAtTicksWithDistinctOrder()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = scenario.Inputs[0].AtTicks,
            Order = 1,
            InPort = 1,
            IsActive = true
        });

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Issues.Select(i => i.Message)));
    }

    [Test]
    public static async Task NullPayloadsAndDuplicateProjectIds_ProduceInvalidScenarioInsteadOfThrowing()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        scenario.Name = null!;
        scenario.InitialState = null!;
        scenario.Inputs.Add(null!);
        scenario.Expectations.Add(null!);
        project.Journeys.Add(new Journey { Id = journey.Id, Name = "Duplicate" });
        project.Workflows.Add(new Workflow { Id = project.Workflows[0].Id, Name = "DuplicateWf" });
        project.Locomotives.Add(new Locomotive { Id = Guid.Parse("00000000-0000-0000-0000-0000000000a1"), Name = "A" });
        project.Locomotives.Add(new Locomotive { Id = Guid.Parse("00000000-0000-0000-0000-0000000000a1"), Name = "B" });

        var validation = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);
        var run = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validation.IsValid, Is.False);
            Assert.That(validation.Issues.Select(i => i.Code), Has.Member("project.duplicate_id"));
            Assert.That(validation.Issues.Select(i => i.Message), Has.Some.Contain("Name must not be empty"));
            Assert.That(validation.Issues.Select(i => i.Message), Has.Some.Contain("InitialState"));
            Assert.That(validation.Issues.Select(i => i.Message), Has.Some.Contain("null entries"));
            Assert.That(run.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
        }
    }

    [Test]
    public static async Task DuplicateProjectJourneyIdsWithValidInitialState_ProduceInvalidScenarioInsteadOfThrowing()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        project.Journeys.Add(new Journey { Id = journey.Id, Name = "Duplicate" });

        var validation = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);
        var run = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validation.IsValid, Is.False);
            Assert.That(validation.Issues.Select(i => i.Code), Has.Member("project.duplicate_id"));
            Assert.That(run.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
        }
    }

    [Test]
    public static void NullCounterSeedAndJourneyStateEntries_AreReportedAsIssues()
    {
        var (project, scenario, _, _) = CreateValidProjectAndScenario();
        scenario.InitialState.CounterSeeds.Add(null!);
        scenario.InitialState.JourneyStates.Add(null!);

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);
        var standalone = scenario.InitialState.FindIssues();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Counter seeds must not contain null"));
            Assert.That(result.Issues.Select(i => i.Message), Has.Some.Contain("Journey states must not contain null"));
            Assert.That(standalone, Has.Some.Contain("null entries"));
        }
    }

    [Test]
    public static void ForLiveRuntime_RejectsNullAndSetsNonIsolatedTarget()
    {
        Assert.Throws<ArgumentNullException>(() => AutomationExecutionTarget.ForLiveRuntime(null!));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(AutomationExecutionTarget.IsolatedTestbench.IsIsolated, Is.True);
            Assert.That(AutomationExecutionTarget.ForLiveRuntime(new object()).IsIsolated, Is.False);
        }
    }

    [Test]
    public static void Validator_ReportsExactCodesForUnknownTargetJourneyWorkflowAndUnresolvedJourneyEvent()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        var missingJourneyId = Guid.Parse("00000000-0000-0000-0000-000000000101");
        var missingSelectedWorkflowId = Guid.Parse("00000000-0000-0000-0000-000000000102");
        var missingEventWorkflowId = Guid.Parse("00000000-0000-0000-0000-000000000103");
        scenario.SelectedJourneyIds.Add(missingJourneyId);
        scenario.SelectedWorkflowIds.Add(missingSelectedWorkflowId);
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 4, Count = 1, WorkflowId = missingEventWorkflowId });

        var result = new AutomationScenarioValidator().Validate(project, scenario, new object());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            AssertIssue(result, "target.isolated_required", "executionTarget", "isolated testbench target");
            AssertIssue(result, "scenario.unknown_journey", "selectedJourneyIds", missingJourneyId.ToString());
            AssertIssue(result, "scenario.unknown_workflow", "selectedWorkflowIds", missingSelectedWorkflowId.ToString());
            AssertIssue(result, "project.unresolved_journey_workflow", $"journeys[{journey.Id}].eventPlan", missingEventWorkflowId.ToString());
        }
    }

    [Test]
    public static void Validator_FiltersWorkflowIssuesToSelectedWorkflowsAndErrorSeverityOnly()
    {
        var (project, scenario, _, selectedWorkflow) = CreateValidProjectAndScenario();
        var unselectedWorkflow = new Workflow { Name = "Unselected" };
        project.Workflows.Add(unselectedWorkflow);

        var warningOnlyValidator = new StubWorkflowValidator((WorkflowValidationIssue[])[
            new WorkflowValidationIssue("wf.warn", WorkflowValidationSeverity.Warning, selectedWorkflow.Id, null, "workflows[0]", "just a warning"),
            new WorkflowValidationIssue("wf.other", WorkflowValidationSeverity.Error, unselectedWorkflow.Id, null, "workflows[1]", "unselected error"),
        ]);
        var validResult = new AutomationScenarioValidator(warningOnlyValidator).Validate(
            project,
            scenario,
            AutomationExecutionTarget.IsolatedTestbench);

        var errorValidator = new StubWorkflowValidator((WorkflowValidationIssue[])[
            new WorkflowValidationIssue("wf.err", WorkflowValidationSeverity.Error, selectedWorkflow.Id, null, "workflows[0].actions[0]", "selected error"),
        ]);
        var invalidResult = new AutomationScenarioValidator(errorValidator).Validate(
            project,
            scenario,
            AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validResult.IsValid, Is.True);
            Assert.That(invalidResult.IsValid, Is.False);
            AssertIssue(invalidResult, "wf.err", "workflows[0].actions[0]", "selected error");
        }
    }

    [Test]
    public static void Validator_ReportsUnknownIdsInEffectInvocationAndAbsenceExpectations()
    {
        var (project, scenario, _, workflow) = CreateValidProjectAndScenario();
        var secondWorkflow = new Workflow
        {
            Name = "Second",
            Actions = [new WorkflowAction { Name = "OtherAction", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        project.Workflows.Add(secondWorkflow);
        var unknownWorkflowId = Guid.Parse("00000000-0000-0000-0000-000000000201");
        var unknownActionId = Guid.Parse("00000000-0000-0000-0000-000000000202");
        var unknownJourneyId = Guid.Parse("00000000-0000-0000-0000-000000000203");
        var unknownLocoId = Guid.Parse("00000000-0000-0000-0000-000000000204");
        var absenceWorkflowId = Guid.Parse("00000000-0000-0000-0000-000000000205");
        var absenceJourneyId = Guid.Parse("00000000-0000-0000-0000-000000000206");

        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            WorkflowId = unknownWorkflowId,
            ActionId = secondWorkflow.Actions[0].Id,
            JourneyId = unknownJourneyId,
            LocomotiveId = unknownLocoId,
        });
        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            WorkflowId = workflow.Id,
            ActionId = secondWorkflow.Actions[0].Id,
        });
        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Command,
            ActionId = unknownActionId,
        });
        scenario.Expectations.Add(new AbsenceExpectation
        {
            Target = new InvocationExpectation
            {
                WorkflowId = absenceWorkflowId,
                JourneyId = absenceJourneyId,
            }
        });

        var result = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            AssertIssue(result, "expectation.unknown_workflow", "expectations.workflowId", unknownWorkflowId.ToString());
            AssertIssue(result, "expectation.unknown_action", "expectations.actionId", secondWorkflow.Actions[0].Id.ToString());
            AssertIssue(result, "expectation.unknown_action", "expectations.actionId", unknownActionId.ToString());
            AssertIssue(result, "expectation.unknown_journey", "expectations.journeyId", unknownJourneyId.ToString());
            AssertIssue(result, "expectation.unknown_locomotive", "expectations.locomotiveId", unknownLocoId.ToString());
            AssertIssue(result, "expectation.unknown_workflow", "expectations.workflowId", absenceWorkflowId.ToString());
            AssertIssue(result, "expectation.unknown_journey", "expectations.journeyId", absenceJourneyId.ToString());
        }
    }

    [Test]
    public static void Validator_EnforcesEffectExpectationFieldLegalityAcrossAllKinds()
    {
        var (project, scenario, journey, workflow) = CreateValidProjectAndScenario();
        var station = new Station { Name = "Hbf" };
        journey.Stations.Add(station);
        scenario.InitialState.JourneyStates[0].CurrentStopId = station.Id;
        scenario.InitialState.JourneyStates[0].CurrentStopIndex = 0;
        var loco = new Locomotive { Name = "BR 101" };
        project.Locomotives.Add(loco);

        foreach (AutomationExpectation expectation in new AutomationExpectation[]
        {
            new EffectExpectation { Kind = AutomationEffectKind.Command, WorkflowId = workflow.Id, ActionId = workflow.Actions[0].Id, JourneyId = journey.Id, LocomotiveId = loco.Id, Speed = 20, Direction = "Forward" },
            new EffectExpectation { Kind = AutomationEffectKind.Drive, Speed = 30 },
            new EffectExpectation { Kind = AutomationEffectKind.Function, FunctionIndex = 1 },
            new EffectExpectation { Kind = AutomationEffectKind.Whistle, FunctionIndex = 2 },
            new EffectExpectation { Kind = AutomationEffectKind.SignalAspect, SignalAspect = SignalAspect.Ks1 },
            new EffectExpectation { Kind = AutomationEffectKind.Announcement, TextContains = "Gleis" },
            new EffectExpectation { Kind = AutomationEffectKind.Audio, PathContains = ".wav" },
            new EffectExpectation { Kind = AutomationEffectKind.Script, PathContains = ".ps1" },
            new EffectExpectation { Kind = AutomationEffectKind.Display, DisplayDeviceId = Guid.NewGuid() },
            new EffectExpectation { Kind = AutomationEffectKind.ChangeJourneyStop, TargetStationId = station.Id },
            new InvocationExpectation { WorkflowId = workflow.Id, JourneyId = journey.Id },
        })
        {
            scenario.Expectations.Add(expectation);
        }

        var validResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        var (invalidProject, invalidScenario, _, _) = CreateValidProjectAndScenario();
        foreach (var expectation in new EffectExpectation[]
        {
            new() { Kind = AutomationEffectKind.SignalAspect, Speed = 10 },
            new() { Kind = AutomationEffectKind.SignalAspect, Direction = "Reverse" },
            new() { Kind = AutomationEffectKind.Command, FunctionIndex = 0 },
            new() { Kind = AutomationEffectKind.Drive, SignalAspect = SignalAspect.Hp0 },
            new() { Kind = AutomationEffectKind.Command, TextContains = "abc" },
            new() { Kind = AutomationEffectKind.Command, PathContains = "abc" },
            new() { Kind = AutomationEffectKind.Command, DisplayDeviceId = Guid.NewGuid() },
            new() { Kind = AutomationEffectKind.Command, TargetStationId = Guid.NewGuid() },
        })
        {
            invalidScenario.Expectations.Add(expectation);
        }

        var invalidResult = new AutomationScenarioValidator().Validate(invalidProject, invalidScenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validResult.IsValid, Is.True, string.Join("; ", validResult.Issues.Select(i => i.Message)));
            Assert.That(invalidResult.IsValid, Is.False);
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.speed", "Speed/Direction");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.functionIndex", "FunctionIndex");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.signalAspect", "SignalAspect");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.textContains", "TextContains");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.pathContains", "PathContains");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.displayDeviceId", "DisplayDeviceId");
            AssertIssue(invalidResult, "expectation.illegal_field", "expectations.targetStationId", "TargetStationId");
            Assert.That(invalidResult.Issues, Has.Count.EqualTo(8));
        }
    }

    [Test]
    public static void Validator_ValidatesJourneyStateExpectationsAndBoundaries()
    {
        var (project, scenario, journey, _) = CreateValidProjectAndScenario();
        var stop1 = new Station { Name = "Stop 1" };
        var stop2 = new Station { Name = "Stop 2" };
        journey.Stations.AddRange((Station[])[stop1, stop2]);
        scenario.InitialState.JourneyStates[0].CurrentStopId = stop1.Id;
        scenario.InitialState.JourneyStates[0].CurrentStopIndex = 0;

        foreach (var expectation in new StateExpectation[]
        {
            new() { TargetKind = AutomationStateTargetKind.Counter, InPort = 1, ExpectedCount = 1 },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopIndex = 0, ExpectedCurrentStopId = stop1.Id },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopIndex = 1, ExpectedCurrentStopId = stop2.Id },
        })
        {
            scenario.Expectations.Add(expectation);
        }

        var validResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        foreach (var expectation in new StateExpectation[]
        {
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = Guid.NewGuid() },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopIndex = -1 },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopIndex = 2 },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopId = Guid.NewGuid() },
            new() { TargetKind = AutomationStateTargetKind.Journey, JourneyId = journey.Id, ExpectedCurrentStopIndex = 0, ExpectedCurrentStopId = stop2.Id },
        })
        {
            scenario.Expectations.Add(expectation);
        }

        var invalidResult = new AutomationScenarioValidator().Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench);

        var (emptyProject, emptyScenario, emptyJourney, _) = CreateValidProjectAndScenario();
        emptyScenario.Expectations.Add(new StateExpectation { TargetKind = AutomationStateTargetKind.Journey, JourneyId = emptyJourney.Id, ExpectedCurrentStopIndex = 0 });
        emptyScenario.Expectations.Add(new StateExpectation { TargetKind = AutomationStateTargetKind.Journey, JourneyId = emptyJourney.Id, ExpectedCurrentStopId = stop1.Id });
        var emptyResult = new AutomationScenarioValidator().Validate(emptyProject, emptyScenario, AutomationExecutionTarget.IsolatedTestbench);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validResult.IsValid, Is.True, string.Join("; ", validResult.Issues.Select(i => i.Message)));
            Assert.That(invalidResult.IsValid, Is.False);
            AssertIssue(invalidResult, "expectation.unknown_journey", "expectations.journeyId", "unknown journey");
            AssertIssue(invalidResult, "expectation.invalid_stop_index", "expectations.expectedCurrentStopIndex", "-1");
            AssertIssue(invalidResult, "expectation.invalid_stop_index", "expectations.expectedCurrentStopIndex", "2");
            AssertIssue(invalidResult, "expectation.unknown_stop", "expectations.expectedCurrentStopId", "does not belong");
            AssertIssue(invalidResult, "expectation.mismatched_stop", "expectations.expectedCurrentStopId", "does not match");
            Assert.That(emptyResult.IsValid, Is.False);
            Assert.That(emptyResult.Issues.Count(i => i.Code == "expectation.invalid_stop" && i.FieldPath == "expectations.expectedCurrentStopId"), Is.EqualTo(2));
        }
    }

    private static void AssertIssue(AutomationValidationResult result, string code, string fieldPath, string messageSubstring)
    {
        Assert.That(
            result.Issues.Any(issue =>
                issue.Code == code
                && issue.FieldPath == fieldPath
                && issue.Message.Contains(messageSubstring, StringComparison.Ordinal)),
            Is.True,
            $"Expected issue {code} at {fieldPath} containing '{messageSubstring}', actual: {string.Join("; ", result.Issues.Select(i => $"{i.Code}@{i.FieldPath}:{i.Message}"))}");
    }

    private sealed class StubWorkflowValidator(IReadOnlyList<WorkflowValidationIssue> issues) : IWorkflowValidator
    {
        public WorkflowValidationResult Validate(Project project)
        {
            var result = new WorkflowValidationResult();
            foreach (var issue in issues)
            {
                result.Add(issue);
            }

            return result;
        }
    }

    private static (Project Project, AutomationScenario Scenario, Journey Journey, Workflow Workflow) CreateValidProjectAndScenario()
    {
        var workflow = new Workflow
        {
            Name = "Arrival",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "Drive",
                    Type = ActionType.Command,
                    Command = new CommandActionPayload { BytesBase64 = "BAAQAA==" }
                }
            ]
        };
        var journey = new Journey
        {
            Name = "MainLine",
            IsActive = false
        };
        journey.EventPlan.Events.Add(new JourneyEvent
        {
            InPort = 1,
            Count = 1,
            Enabled = true,
            WorkflowId = workflow.Id
        });

        var project = new Project { Name = "TestProject" };
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);

        var scenario = new AutomationScenario
        {
            Name = "ValidScenario",
            PlaybackSpeed = 1.0
        };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey.Id,
            IsActive = true,
            CurrentStopId = null,
            CurrentStopIndex = null
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = 0,
            Order = 0,
            InPort = 1,
            IsActive = true
        });

        return (project, scenario, journey, workflow);
    }
}
