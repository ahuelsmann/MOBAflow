// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioFeedbackTests
{
    [Test]
    public static async Task SeededCount10_WithTwoAcceptedPulses_Reaches12AndInvokesWorkflowOnce()
    {
        var workflow = new Workflow
        {
            Name = "Lap12",
            Actions = [new WorkflowAction { Name = "Cmd", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        var journey = new Journey { Name = "Loop", IsActive = false };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 12, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "SeedProject" };
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);

        var scenario = new AutomationScenario { Name = "Seed10To12" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = 1, Count = 10 });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromSeconds(15).Ticks, Order = 0, InPort = 1, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = true, TimerIntervalSeconds = 10 } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(result.InitialState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(10UL));
            Assert.That(result.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(12UL));
            Assert.That(result.Trace.RecordedEffects.Count(e => e.Kind == AutomationEffectKind.Command), Is.EqualTo(1));
            Assert.That(result.Trace.Entries.Count(e => e.Kind == AutomationTraceEntryKind.WorkflowInvoked && e.WorkflowId == workflow.Id), Is.EqualTo(1));
        }
    }

    [Test]
    public static async Task DisabledEntryInactiveJourneyAndInactiveInput_RespectProductionCountSemantics()
    {
        var wfDisabled = new Workflow { Name = "Disabled", Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }] };
        var wfInactiveJourney = new Workflow { Name = "Inactive", Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }] };

        var j1 = new Journey { Name = "J1", IsActive = true };
        j1.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = false, WorkflowId = wfDisabled.Id });
        var j2 = new Journey { Name = "J2", IsActive = true }; // Captured as true, overridden by scenario to false.
        j2.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfInactiveJourney.Id });

        var project = new Project { Name = "DisabledProject" };
        project.Workflows.AddRange(new[] { wfDisabled, wfInactiveJourney });
        project.Journeys.AddRange(new[] { j1, j2 });

        var scenario = new AutomationScenario { Name = "DisabledAndInactive" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = j1.Id, IsActive = true });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = j2.Id, IsActive = false });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = false });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromSeconds(1).Ticks, Order = 0, InPort = 1, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(result.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(result.Trace.RecordedEffects, Is.Empty);
        }
    }

    [Test]
    public static async Task UnselectedExplicitlyActiveJourney_StillExecutesMatchingWorkflows()
    {
        var wfSelected = new Workflow { Name = "Selected", Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }] };
        var wfUnselected = new Workflow { Name = "Unselected", Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAaAA==" } }] };

        var jSelected = new Journey { Name = "SelectedJ" };
        jSelected.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfSelected.Id });
        var jUnselected = new Journey { Name = "UnselectedJ" };
        jUnselected.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfUnselected.Id });

        var project = new Project { Name = "MultiJourney" };
        project.Workflows.AddRange(new[] { wfSelected, wfUnselected });
        project.Journeys.AddRange(new[] { jSelected, jUnselected });

        var scenario = new AutomationScenario { Name = "UnselectedStillRuns" };
        scenario.SelectedJourneyIds.Add(jSelected.Id);
        scenario.SelectedWorkflowIds.Add(wfSelected.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = jSelected.Id, IsActive = true });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = jUnselected.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(result.Trace.RecordedEffects.Where(e => e.Kind == AutomationEffectKind.Command).Select(e => e.WorkflowId),
                Is.EquivalentTo(new[] { wfSelected.Id, wfUnselected.Id }));
        }
    }

    [Test]
    public static async Task TimerFilteredPulse_RejectsSecondCountAndWorkflow_WhileRawWhistleExtendsFunction()
    {
        var loco = new Locomotive { Name = "V200", DigitalAddress = 7 };
        var workflow = new Workflow
        {
            Name = "OnCount1",
            Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        var journey = new Journey { Name = "J1" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "FilterAndWhistle" };
        project.Locomotives.Add(loco);
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);
        project.LocomotiveWhistleRules.Add(new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 5000,
            Enabled = true
        });

        var scenario = new AutomationScenario { Name = "FilteredPulse" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromSeconds(2).Ticks, Order = 0, InPort = 1, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = true, TimerIntervalSeconds = 10 } }
        }).ConfigureAwait(false);

        var whistles = result.Trace.Entries.Where(e => e.Effect?.Kind == AutomationEffectKind.Whistle).ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(result.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(result.Trace.RecordedEffects.Count(e => e.Kind == AutomationEffectKind.Command), Is.EqualTo(1));
            Assert.That(whistles, Has.Count.EqualTo(2));
            Assert.That(whistles[0].Effect!.IsOn, Is.True);
            Assert.That(whistles[0].VirtualTicks, Is.Zero);
            Assert.That(whistles[1].Effect!.IsOn, Is.False);
            Assert.That(whistles[1].VirtualTicks, Is.EqualTo(TimeSpan.FromSeconds(7).Ticks));
        }
    }

    [Test]
    public static async Task SaturatedCounter_DoesNotWrapOrTrigger()
    {
        var workflow = new Workflow { Name = "ZeroTrigger", Actions = [new WorkflowAction { Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }] };
        var journey = new Journey { Name = "J1" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 0, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "Saturated" };
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);

        var scenario = new AutomationScenario { Name = "MaxCount" };
        scenario.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = 1, Count = ulong.MaxValue });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(ulong.MaxValue));
            Assert.That(result.Trace.RecordedEffects, Is.Empty);
        }
    }

    [Test]
    public static async Task SecondStopIndex1AndEmptyJourneyFallbackIndex1_MatchProductionAnnouncementAndState()
    {
        var stop1 = new Station { Name = "Berlin Hbf" };
        var stop2 = new Station { Name = "Hannover Hbf" };
        var stop3 = new Station { Name = "Koeln Hbf" };

        var wfNonEmpty = new Workflow
        {
            Name = "AnnounceStop2",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "Announce",
                    Type = ActionType.Announcement,
                    Announcement = new() { Message = "{StationNumber}: {StationName}" }
                }
            ]
        };
        var wfEmpty = new Workflow
        {
            Name = "EmptyJourneyAdvance",
            Actions =
            [
                new WorkflowAction
                {
                    Name = "ChangeStopOnEmpty",
                    Type = ActionType.ChangeJourneyStop,
                    ChangeJourneyStop = new() { MoveToNextStop = true }
                }
            ]
        };

        var nonEmptyJourney = new Journey { Name = "NonEmpty", Stations = [stop1, stop2, stop3] };
        nonEmptyJourney.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wfNonEmpty.Id });

        var emptyJourney = new Journey { Name = "Empty" };
        emptyJourney.EventPlan.Events.Add(new JourneyEvent { InPort = 2, Count = 1, Enabled = true, WorkflowId = wfEmpty.Id });

        var project = new Project { Name = "StopMapping" };
        project.Workflows.AddRange(new[] { wfNonEmpty, wfEmpty });
        project.Journeys.AddRange(new[] { nonEmptyJourney, emptyJourney });

        var scenario = new AutomationScenario { Name = "Stops" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = nonEmptyJourney.Id,
            IsActive = true,
            CurrentStopId = stop2.Id,
            CurrentStopIndex = 1
        });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = emptyJourney.Id,
            IsActive = true,
            CurrentStopId = null,
            CurrentStopIndex = null
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 1, InPort = 2, IsActive = true });

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        var announcement = result.Trace.RecordedEffects.Single(e => e.Kind == AutomationEffectKind.Announcement);
        var initialNonEmpty = result.InitialState.Journeys.Single(j => j.JourneyId == nonEmptyJourney.Id);
        var finalEmpty = result.FinalState.Journeys.Single(j => j.JourneyId == emptyJourney.Id);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(initialNonEmpty.CurrentPos, Is.EqualTo(1));
            Assert.That(initialNonEmpty.CurrentStopId, Is.EqualTo(stop2.Id));
            Assert.That(announcement.StationIndex, Is.EqualTo(2));
            Assert.That(announcement.RenderedText, Is.EqualTo("2: Hannover Hbf"));
            Assert.That(finalEmpty.CurrentPos, Is.Zero);
            Assert.That(finalEmpty.CurrentStopId, Is.Null);
        }
    }
}
