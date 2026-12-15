// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using System.Text.Json;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioTraceTests
{
    private static readonly uint[] ExpectedPorts1And2 = [1U, 2U];

    [Test]
    public static async Task SafeProjection_RedactsScriptArgumentsSensitivePathsAndWallClockDataAcrossAllOutputs()
    {
        const string secretToken = "TopSecretToken_998877";
        const string secretUser = "PrivateOperatorHome";
        const string secretDir = "ConfidentialScripts";

        var workflow = new Workflow
        {
            Name = "SensitivePathsWorkflow",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "RunScript",
                    Type = ActionType.ExecuteScript,
                    PowerShell = new PowerShellActionPayload
                    {
                        ScriptPath = $@"C:\Users\{secretUser}\{secretDir}\deploy.ps1",
                        Arguments = $"-ApiKey {secretToken}"
                    }
                },
                new WorkflowAction
                {
                    Name = "PlayAudio",
                    Type = ActionType.Audio,
                    Audio = new AudioActionPayload
                    {
                        FilePath = $@"\\server\{secretUser}\{secretDir}\bell.wav"
                    }
                }
            ]
        };

        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });
        var project = new Project { Name = "RedactionProject", Workflows = [workflow], Journeys = [journey] };

        var scenario = new AutomationScenario { Name = "RedactionScenario" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Expectations.Add(new EffectExpectation { Kind = AutomationEffectKind.Script, PathContains = "deploy.ps1" });
        // Deliberate mismatch specifying a sensitive path must fail AND never echo that path into ExpectedSummary or serialized output.
        scenario.Expectations.Add(new EffectExpectation
        {
            Kind = AutomationEffectKind.Audio,
            PathContains = $@"C:\Users\{secretUser}\{secretDir}\wrong-leaf.wav"
        });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var serializedResult = JsonSerializer.Serialize(result, JsonOptions.Compact);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(serializedResult, Does.Not.Contain(secretToken));
            Assert.That(serializedResult, Does.Not.Contain(secretUser));
            Assert.That(serializedResult, Does.Not.Contain(secretDir));
            Assert.That(serializedResult, Does.Not.Contain("ApiKey"));

            var scriptEffect = result.Trace.RecordedEffects.Single(e => e.Kind == AutomationEffectKind.Script);
            Assert.That(scriptEffect.SanitizedPath, Is.EqualTo("deploy.ps1"));
            Assert.That(scriptEffect.ArgumentsRedacted, Is.True);
            Assert.That(scriptEffect.RedactionMarker, Is.EqualTo("ArgumentsRedacted"));

            var audioEffect = result.Trace.RecordedEffects.Single(e => e.Kind == AutomationEffectKind.Audio);
            Assert.That(audioEffect.SanitizedPath, Is.EqualTo("bell.wav"));

            // All trace timestamps remain anchored to virtual clock epoch, never wall-clock DateTimeOffset.UtcNow.
            Assert.That(
                result.Trace.Entries.All(e => e.TimestampUtc == VirtualAutomationClock.EpochUtc.AddTicks(e.VirtualTicks)),
                Is.True);
        }
    }

    [TestCase(@"C:\Users\Secret\dir\run.ps1", "run.ps1")]
    [TestCase(@"C:drive-relative-secret.ps1", "drive-relative-secret.ps1")]
    [TestCase(@"/home/secret/bin/run.ps1", "run.ps1")]
    [TestCase(@"../../secret/folder/sound.wav", "sound.wav")]
    [TestCase(@"relative/safe/bell.wav", "relative/safe/bell.wav")]
    [TestCase("   ", "")]
    public static void SanitizePath_RedactsRootedDriveAndTraversalSegmentsLexically(string rawPath, string expected)
    {
        var sanitized = RecordingWorkflowEffectAdapter.SanitizePath(rawPath);
        Assert.That(sanitized, Is.EqualTo(expected));
    }

    [Test]
    public static async Task TraceAttribution_PopulatesWorkflowJourneyInputAndCoalescedWhistleFields_AndNormalizesDeterministically()
    {
        var loco = new Locomotive { Name = "V200", DigitalAddress = 7 };
        var stop1 = new Station { Name = "Start" };
        var stop2 = new Station { Name = "End" };

        var workflow = new Workflow
        {
            Name = "AttributedWf",
            Actions =
            [
                new WorkflowAction { Name = "Advance", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new() { MoveToNextStop = true } }
            ]
        };
        var journey = new Journey { Name = "AttributedJourney", Stations = [stop1, stop2] };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        var rule1 = new LocomotiveWhistleRule { LocomotiveId = loco.Id, InPort = 1, FunctionIndex = 2, ActiveDurationMilliseconds = 100, Enabled = true };
        var rule2 = new LocomotiveWhistleRule { LocomotiveId = loco.Id, InPort = 2, FunctionIndex = 2, ActiveDurationMilliseconds = 150, Enabled = true };

        var project = new Project
        {
            Name = "AttributionProject",
            Locomotives = [loco],
            Workflows = [workflow],
            Journeys = [journey],
            LocomotiveWhistleRules = [rule1, rule2]
        };

        var input1 = new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true };
        var input2 = new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(20).Ticks, Order = 0, InPort = 2, IsActive = true };

        var scenario = new AutomationScenario { Name = "AttributionScenario" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true, CurrentStopId = stop1.Id, CurrentStopIndex = 0 });
        scenario.Inputs.Add(input1);
        scenario.Inputs.Add(input2);

        var service = new AutomationTestbenchService();
        var run1 = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);
        var run2 = await service.RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var invoked = run1.Trace.Entries.Single(e => e.Kind == AutomationTraceEntryKind.WorkflowInvoked);
        var completed = run1.Trace.Entries.Single(e => e.Kind == AutomationTraceEntryKind.WorkflowCompleted);
        var stopEffect = run1.Trace.RecordedEffects.Single(e => e.Kind == AutomationEffectKind.ChangeJourneyStop);
        var whistleOn = run1.Trace.RecordedEffects.First(e => e.Kind == AutomationEffectKind.Whistle);
        var whistleOff = run1.Trace.RecordedEffects.Last(e => e.Kind == AutomationEffectKind.Whistle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(invoked.JourneyId, Is.EqualTo(journey.Id));
            Assert.That(invoked.InPort, Is.EqualTo(1U));
            Assert.That(invoked.InputId, Is.EqualTo(input1.Id));
            Assert.That(invoked.CorrelationId, Is.Not.EqualTo(Guid.Empty));

            Assert.That(completed.JourneyId, Is.EqualTo(journey.Id));
            Assert.That(completed.InPort, Is.EqualTo(1U));
            Assert.That(completed.InputId, Is.EqualTo(input1.Id));

            Assert.That(stopEffect.ActionName, Is.EqualTo("Advance"));
            Assert.That(stopEffect.InPort, Is.EqualTo(1U));
            Assert.That(stopEffect.WorkflowId, Is.EqualTo(workflow.Id));

            Assert.That(whistleOn.IsOn, Is.True);
            Assert.That(whistleOn.LocomotiveId, Is.EqualTo(loco.Id));
            Assert.That(whistleOn.InPort, Is.EqualTo(1U));

            Assert.That(whistleOff.IsOn, Is.False);
            Assert.That(whistleOff.LocomotiveId, Is.EqualTo(loco.Id));
            Assert.That(whistleOff.ContributingRuleIds, Is.EqualTo(new[] { rule1.Id, rule2.Id }));
            Assert.That(whistleOff.ContributingInputIds, Is.EqualTo(new[] { input1.Id, input2.Id }));
            Assert.That(whistleOff.ContributingInPorts, Is.EqualTo(ExpectedPorts1And2));
            Assert.That(whistleOff.ContributingLocomotiveIds, Is.EqualTo(new[] { loco.Id }));

            Assert.That(run1.Trace.EqualsNormalized(run2.Trace), Is.True);
            Assert.That(run1.Trace.Normalize(), Is.EqualTo(run2.Trace.Normalize()));
        }
    }

    [Test]
    public static async Task TraceCapacityOverflow_EvenWithoutWorkflowInvocation_RetainsPartialEvidenceAndNeverReturnsPassed()
    {
        // Only counter increment happens (no workflow matched), so InPortCounterService would swallow subscriber throws
        // unless AutomationTraceRecorder explicitly signals capture failure.
        var journey = new Journey { Name = "NoWorkflowMatch" };
        var project = new Project { Name = "OverflowProject", Journeys = [journey] };
        var scenario = new AutomationScenario { Name = "OverflowScenario" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Expectations.Add(new StateExpectation
        {
            Scope = AutomationStateScope.Final,
            TargetKind = AutomationStateTargetKind.Counter,
            InPort = 1,
            ExpectedCount = 1
        });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            MaxTraceEntries = 1
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.TestbenchError));
            Assert.That(result.ErrorCode, Is.EqualTo("testbench.trace_capacity_exceeded"));
            Assert.That(result.Trace.HasCaptureFailure, Is.True);
            Assert.That(result.Trace.IsComplete, Is.False);
            Assert.That(result.Trace.IsSealed, Is.True);
            Assert.That(result.Trace.Entries, Has.Count.EqualTo(1));
        }

        // Even direct comparison on a capture-failed trace must refuse to pass.
        var directComparison = AutomationScenarioComparer.Compare(
            scenario,
            result.Trace,
            result.InitialState,
            result.FinalState);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(directComparison.AllPassed, Is.False);
            Assert.That(directComparison.FirstMismatch?.FailureCode, Is.EqualTo("comparison.incomplete_trace"));
        }
    }

    [Test]
    public static async Task ExecutionFault_UsesSafeErrorCodeWithoutExceptionDumps()
    {
        const string sensitiveWorkflowName = "SecretWorkflowDisplayName";
        const string sensitiveExceptionSecret = "SensitiveStepExceptionDetail_Secret999";
        var action = new WorkflowAction
        {
            Name = "ValidCmd",
            Type = ActionType.Command,
            Command = new CommandActionPayload { BytesBase64 = "BAAQAA==" }
        };
        var failingWorkflow = new Workflow
        {
            Name = sensitiveWorkflowName,
            Actions = [action]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = failingWorkflow.Id });
        var project = new Project { Name = "FaultProject", Workflows = [failingWorkflow], Journeys = [journey] };

        var scenario = new AutomationScenario { Name = "FaultScenario" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(failingWorkflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });

        var service = new AutomationTestbenchService
        {
            RuntimeFactoryHook = (runId, captured, scen, maxTraceEntries) =>
                IsolatedAutomationRuntimeFactory.Create(
                    runId,
                    captured,
                    scen,
                    maxTraceEntries,
                    new ThrowingEffectAdapter(sensitiveExceptionSecret))
        };

        var control = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);
        var result = control.RunResult!;
        var serialized = JsonSerializer.Serialize(result, JsonOptions.Compact);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.ExecutionFailed));
            Assert.That(result.ErrorCode, Is.EqualTo("execution.action_failed"));
            Assert.That(result.FailedWorkflowId, Is.EqualTo(failingWorkflow.Id));
            Assert.That(result.FailedActionId, Is.EqualTo(action.Id));
            Assert.That(result.FailedCorrelationId, Is.Not.Null.And.Not.EqualTo(Guid.Empty));
            Assert.That(result.Trace.Entries, Is.Not.Empty);
            Assert.That(serialized, Does.Not.Contain(sensitiveWorkflowName));
            Assert.That(serialized, Does.Not.Contain(sensitiveExceptionSecret));
            Assert.That(serialized, Does.Not.Contain("Exception"));
            Assert.That(serialized, Does.Not.Contain("StackTrace"));
        }
    }

    private sealed class ThrowingEffectAdapter(string exceptionMessage) : IWorkflowEffectAdapter
    {
        public Task ExecuteAsync(WorkflowEffectRequest request, ActionExecutionContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(exceptionMessage);
    }

    [Test]
    public static async Task InterleavedDelayedWorkflows_KeepExactPerWorkAttributionAndNeverLeakIntoFeedbackAccepted()
    {
        var stopA1 = new Station { Name = "A1" };
        var stopA2 = new Station { Name = "A2" };
        var stopB1 = new Station { Name = "B1" };
        var stopB2 = new Station { Name = "B2" };

        var wf1 = new Workflow
        {
            Name = "WfJourney1",
            Actions =
            [
                new WorkflowAction { Name = "Wait1", Type = ActionType.Command, DelayAfterMs = 100, Command = new() { BytesBase64 = "BAAQAA==" } },
                new WorkflowAction { Name = "Move1", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new() { MoveToNextStop = true } }
            ]
        };
        var wf2 = new Workflow
        {
            Name = "WfJourney2",
            Actions =
            [
                new WorkflowAction { Name = "Move2", Type = ActionType.ChangeJourneyStop, ChangeJourneyStop = new() { MoveToNextStop = true } }
            ]
        };

        var journey1 = new Journey { Name = "J1", Stations = [stopA1, stopA2] };
        journey1.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wf1.Id });
        var journey2 = new Journey { Name = "J2", Stations = [stopB1, stopB2] };
        journey2.EventPlan.Events.Add(new JourneyEvent { InPort = 2, Count = 1, Enabled = true, WorkflowId = wf2.Id });

        var project = new Project { Name = "InterleavedProject", Workflows = [wf1, wf2], Journeys = [journey1, journey2] };
        var input1 = new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true };
        var input2 = new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(20).Ticks, Order = 0, InPort = 2, IsActive = true };

        var scenario = new AutomationScenario { Name = "InterleavedScenario" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey1.Id, IsActive = true, CurrentStopId = stopA1.Id, CurrentStopIndex = 0 });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey2.Id, IsActive = true, CurrentStopId = stopB1.Id, CurrentStopIndex = 0 });
        scenario.Inputs.Add(input1);
        scenario.Inputs.Add(input2);

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var feedbackAcceptedJ2 = result.Trace.Entries.Single(e =>
            e.Kind == AutomationTraceEntryKind.JourneyTransition
            && e.JourneyId == journey2.Id
            && e.TransitionKind == Moba.Common.Events.JourneyRuntimeTransitionKind.FeedbackAccepted);
        var stopChangedJ2 = result.Trace.RecordedEffects.Single(e =>
            e.Kind == AutomationEffectKind.ChangeJourneyStop && e.JourneyId == journey2.Id);
        var stopChangedJ1 = result.Trace.RecordedEffects.Single(e =>
            e.Kind == AutomationEffectKind.ChangeJourneyStop && e.JourneyId == journey1.Id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(feedbackAcceptedJ2.WorkflowId, Is.Null);
            Assert.That(feedbackAcceptedJ2.ActionId, Is.Null);
            Assert.That(feedbackAcceptedJ2.InputId, Is.EqualTo(input2.Id));
            Assert.That(feedbackAcceptedJ2.InPort, Is.EqualTo(2U));

            Assert.That(stopChangedJ2.WorkflowId, Is.EqualTo(wf2.Id));
            Assert.That(stopChangedJ2.ActionId, Is.EqualTo(wf2.Actions[0].Id));
            Assert.That(stopChangedJ2.InPort, Is.EqualTo(2U));

            Assert.That(stopChangedJ1.WorkflowId, Is.EqualTo(wf1.Id));
            Assert.That(stopChangedJ1.ActionId, Is.EqualTo(wf1.Actions[1].Id));
            Assert.That(stopChangedJ1.InPort, Is.EqualTo(1U));
        }
    }

    [Test]
    public static async Task WhistleGateway_WithoutActiveTrigger_DoesNotFabricateContributors()
    {
        var clock = new VirtualAutomationClock();
        var recorder = new AutomationTraceRecorder(clock);
        var loco = new Locomotive { Name = "BR 218", DigitalAddress = 7 };
        var rule = new LocomotiveWhistleRule { LocomotiveId = loco.Id, InPort = 1, FunctionIndex = 2, ActiveDurationMilliseconds = 100, Enabled = true };
        var project = new Project { Name = "NoFallback", Locomotives = [loco], LocomotiveWhistleRules = [rule] };

        var gateway = new RecordingLocomotiveFunctionCommandGateway(recorder, project, clock);
        await gateway.SetFunctionAsync(7, 2, isOn: false).ConfigureAwait(false);

        var effect = recorder.Snapshot().RecordedEffects.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(effect.ContributingRuleIds, Is.Empty);
            Assert.That(effect.ContributingInputIds, Is.Empty);
            Assert.That(effect.ContributingInPorts, Is.Empty);
            Assert.That(effect.ContributingLocomotiveIds, Is.Empty);
            Assert.That(effect.WhistleContributors, Is.Empty);
        }
    }
}
