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
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "AQID" } }]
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
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "AQID" } }]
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
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "AQID" } }]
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
                    Command = new CommandActionPayload { BytesBase64 = "AQID" }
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
