// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Backend.Service.Recording;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Common.Recording;
using Moba.Domain;
using Moba.Domain.Enum;

using Moq;

using System.Text.Json;

[TestFixture]
internal static class AutomationScenarioIsolationTests
{
    [Test]
    public static async Task AllSevenActionFamiliesAndWhistle_CaptureIntentWithoutFileProbesProcessAudioDisplayOrSensitiveLeaks()
    {
        var project = CreateProjectWithAllActionFamilies(out var journey, out var stop2, out var displayId);
        var scenario = CreateSinglePulseScenario(journey, stop1Id: journey.Stations[0].Id, stopIndex: 0);

        var result = await new AutomationTestbenchService().RunAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);

        var effects = result.Trace.RecordedEffects;
        var serializedTrace = JsonSerializer.Serialize(result, JsonOptions.Compact);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(result.IsIsolated, Is.True);
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Command));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Audio));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Announcement));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Script));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.SignalAspect));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Display));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.ChangeJourneyStop));
            Assert.That(effects.Select(e => e.Kind), Contains.Item(AutomationEffectKind.Whistle));

            var audio = effects.First(e => e.Kind == AutomationEffectKind.Audio);
            Assert.That(audio.SanitizedPath, Is.EqualTo("nonexistent-sound.wav"));

            var script = effects.First(e => e.Kind == AutomationEffectKind.Script);
            Assert.That(script.SanitizedPath, Is.EqualTo("missing-deploy.ps1"));
            Assert.That(script.ArgumentsRedacted, Is.True);
            Assert.That(script.RedactionMarker, Is.EqualTo("ArgumentsRedacted"));

            var announcement = effects.First(e => e.Kind == AutomationEffectKind.Announcement);
            Assert.That(announcement.RenderedText, Contains.Substring("Central Station"));

            var display = effects.First(e => e.Kind == AutomationEffectKind.Display);
            Assert.That(display.DisplayDeviceId, Is.EqualTo(displayId));

            var stopChange = effects.First(e => e.Kind == AutomationEffectKind.ChangeJourneyStop);
            Assert.That(stopChange.TargetStationId, Is.EqualTo(stop2.Id));
            Assert.That(stopChange.NewStopIndex, Is.EqualTo(1));

            // Ensure raw secret arguments, sensitive directories, and original objects were never leaked or mutated.
            Assert.That(serializedTrace, Does.Not.Contain("SuperSecretApiToken99"));
            Assert.That(serializedTrace, Does.Not.Contain("SecretOperator"));
            Assert.That(serializedTrace, Does.Not.Contain("PrivateFolder"));
            Assert.That(project.Journeys[0].IsActive, Is.False);
        }
    }

    [Test]
    public static async Task LiveRuntimeBusCountersAndRecorder_ReceiveZeroMutationsOnSuccessFailureAndCancellation()
    {
        var liveBus = new EventBus(NullLogger<EventBus>.Instance);
        var liveBusEvents = new List<IEvent>();
        liveBus.Subscribe<FeedbackReceivedEvent>(e => liveBusEvents.Add(e));
        liveBus.Subscribe<FeedbackStateChangedEvent>(e => liveBusEvents.Add(e));
        liveBus.Subscribe<JourneyRuntimeTransitionEvent>(e => liveBusEvents.Add(e));
        liveBus.Subscribe<WorkflowLifecycleEvent>(e => liveBusEvents.Add(e));

        var liveZ21 = new Mock<IZ21>(MockBehavior.Strict);
        var liveCounterStore = new Mock<IInPortCounterStore>(MockBehavior.Strict);
        liveCounterStore.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<uint, ulong>());
        liveCounterStore.Setup(s => s.SaveAsync(It.IsAny<IReadOnlyDictionary<uint, ulong>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var liveSettings = new AppSettings { Counter = { CountOfFeedbackPoints = 4, UseTimerFilter = false } };
        var liveCounters = new InPortCounterService(
            liveZ21.Object, liveSettings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InStore(liveCounterStore.Object));
        var liveRecorder = new RecordingSessionService(TimeProvider.System);
        try
        {
            await liveCounters.InitializeAsync().ConfigureAwait(false);
            liveCounters.Set(1, 5);
            await liveCounters.FlushAsync().ConfigureAwait(false);
            liveZ21.Invocations.Clear();
            liveCounterStore.Invocations.Clear();

            liveRecorder.Start(new RecordingSessionStartRequest("LiveSession", "1.0"));
            var decoratedLiveBus = new RecordingEventBusDecorator(
                liveBus,
                liveRecorder,
                new RecordingEventMapperRegistry(new IRecordingEventMapper[] { new JourneyRecordingEventMapper(), new WorkflowLifecycleRecordingEventMapper(), new Z21RecordingEventMapper() }),
                NullLogger<RecordingEventBusDecorator>.Instance);

            var (successProject, successScenario) = CreateSimpleScenarioProject(throwInAction: false);
            var (failProject, failScenario) = CreateSimpleScenarioProject(throwInAction: true);

            // Unrelated live telemetry continues independently on the decorated live bus during scenarios.
            decoratedLiveBus.Publish(new Z21TrackPowerChangedEvent(true));

            var service = new AutomationTestbenchService();
            var successResult = await service.RunAsync(new AutomationRunRequest
            {
                Project = successProject,
                Scenario = successScenario,
                ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
                BaseSettings = liveSettings
            }).ConfigureAwait(false);

            var failResult = await service.RunAsync(new AutomationRunRequest
            {
                Project = failProject,
                Scenario = failScenario,
                ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
                BaseSettings = liveSettings
            }).ConfigureAwait(false);

            using var cts = new CancellationTokenSource();
            await cts.CancelAsync().ConfigureAwait(false);
            var cancelResult = await service.RunAsync(new AutomationRunRequest
            {
                Project = successProject,
                Scenario = successScenario,
                ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
                BaseSettings = liveSettings
            }, cts.Token).ConfigureAwait(false);

            var stoppedRecorder = await liveRecorder.StopAsync().ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(successResult.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
                Assert.That(failResult.Status, Is.EqualTo(AutomationRunStatus.ExecutionFailed));
                Assert.That(cancelResult.Status, Is.EqualTo(AutomationRunStatus.Cancelled));

                Assert.That(liveCounters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(5UL));
                Assert.That(liveBusEvents, Is.Empty);
                Assert.That(stoppedRecorder.Artifact!.Entries.Count(e => e.TypeKey.StartsWith("journey.", StringComparison.Ordinal) || e.TypeKey.StartsWith("workflow.", StringComparison.Ordinal)), Is.Zero);
            }

            liveCounterStore.VerifyNoOtherCalls();
            liveZ21.VerifyNoOtherCalls();
        }
        finally
        {
            await liveRecorder.DisposeAsync().ConfigureAwait(false);
            await liveCounters.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static void PrivateEventBus_SurfacesSubscriberExceptionInsteadOfSwallowingIt()
    {
        Exception? observed = null;
        var bus = new AutomationPrivateEventBus(ex => observed = ex);
        bus.Subscribe<FeedbackReceivedEvent>(_ => throw new InvalidOperationException("Subscriber failure"));

        Assert.Throws<InvalidOperationException>(() => bus.Publish(new FeedbackReceivedEvent(1)));
        Assert.That(observed, Is.TypeOf<InvalidOperationException>());
    }

    [Test]
    public static async Task EditingOriginalProjectAfterCapture_DoesNotAffectRunningOrCompletedCapture()
    {
        var (project, scenario) = CreateSimpleScenarioProject(throwInAction: false);
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(10).Ticks, Order = 0, InPort = 1, IsActive = true });
        project.AutomationScenarios.Add(scenario);

        var validator = new AutomationScenarioValidator();
        Assert.That(validator.Validate(project, scenario, AutomationExecutionTarget.IsolatedTestbench).IsValid, Is.True);

        var captured = AutomationProjectCapture.Capture(project, scenario);

        // Mutate original editable project after capture.
        project.Journeys[0].IsActive = false;
        project.Journeys[0].EventPlan.Events.Clear();
        project.Workflows[0].Actions.Clear();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(captured.ClonedProject.AutomationScenarios, Is.Empty);
            Assert.That(captured.ClonedProject.Journeys[0].IsActive, Is.True);
            Assert.That(captured.ClonedProject.Journeys[0].EventPlan.Events, Has.Count.EqualTo(1));
            Assert.That(captured.ClonedProject.Workflows[0].Actions, Has.Count.EqualTo(1));
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    [Test]
    public static async Task SyntheticFeedbackSource_RejectsDirectLiveZ21TransportCalls()
    {
        var clock = new VirtualAutomationClock();
        var bus = new AutomationPrivateEventBus(_ => { });
        using var source = new SyntheticFeedbackSource(bus, clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => source.SendCommandAsync([1, 2, 3])).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.SetLocoDriveAsync(3, 50, true)).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.SetLocoFunctionAsync(3, 2, true)).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.SetTurnoutAsync(10, 0, true)).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.ConnectAsync(System.Net.IPAddress.Loopback)).ConfigureAwait(false);
    }

    [TestCase(0, 1)]
    [TestCase(80, 80)]
    [TestCase(161, 161)]
    [TestCase(512, 512)]
    public static void SyntheticFeedbackSource_ReportsTheInPortDecodedFromThePacket(int inPort, int expectedInPort)
    {
        using var source = new SyntheticFeedbackSource(new AutomationPrivateEventBus(_ => { }), new VirtualAutomationClock());
        var received = new List<int>();
        source.Received += feedback => received.Add(feedback.InPort);

        source.Emit(new FeedbackSyntheticInput { InPort = (uint)inPort, IsActive = true }, Guid.NewGuid());

        Assert.That(received, Is.EqualTo(new[] { expectedInPort }));
    }

    [Test]
    public static async Task TraceCapacityOverflow_ReportsTestbenchErrorInsteadOfTruncating()
    {
        var (project, scenario) = CreateSimpleScenarioProject(throwInAction: false);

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
            Assert.That(result.Trace.Entries, Has.Count.EqualTo(1));
            Assert.That(result.Trace.IsSealed, Is.True);
        }
    }

    private static Project CreateProjectWithAllActionFamilies(out Journey journey, out Station stop2, out Guid displayId)
    {
        displayId = Guid.NewGuid();
        var stop1 = new Station { Name = "Central Station" };
        stop2 = new Station { Name = "North Terminal" };

        var loco = new Locomotive { Name = "BR 103", DigitalAddress = 7 };

        var workflow = new Workflow
        {
            Name = "FullWorkflow",
            Actions =
            [
                new WorkflowAction { Name = "Cmd", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } },
                new WorkflowAction { Name = "Audio", Type = ActionType.Audio, Audio = new() { FilePath = @"C:\MissingDir\nonexistent-sound.wav" } },
                new WorkflowAction { Name = "Announce", Type = ActionType.Announcement, Announcement = new() { Message = "Arriving at {StationName}" } },
                new WorkflowAction
                {
                    Name = "Script",
                    Type = ActionType.ExecuteScript,
                    PowerShell = new()
                    {
                        ScriptPath = @"C:\Users\SecretOperator\PrivateFolder\missing-deploy.ps1",
                        Arguments = "-SecretToken SuperSecretApiToken99"
                    }
                },
                new WorkflowAction
                {
                    Name = "Signal",
                    Type = ActionType.SelectSignalAspect,
                    SelectSignalAspect = new() { BaseAddress = 201, SignalAspect = SignalAspect.Ks1 }
                },
                new WorkflowAction
                {
                    Name = "Display",
                    Type = ActionType.TrainDestinationDisplay,
                    TrainDestinationDisplay = new() { DisplayDeviceId = displayId, ClearBeforeRender = true }
                },
                new WorkflowAction
                {
                    Name = "Advance",
                    Type = ActionType.ChangeJourneyStop,
                    ChangeJourneyStop = new() { MoveToNextStop = true }
                }
            ]
        };

        journey = new Journey
        {
            Name = "IC1",
            IsActive = false,
            Stations = [stop1, stop2]
        };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "AllFamilies" };
        project.Locomotives.Add(loco);
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);
        project.LocomotiveWhistleRules.Add(new LocomotiveWhistleRule
        {
            LocomotiveId = loco.Id,
            InPort = 1,
            FunctionIndex = 2,
            DelayMilliseconds = 0,
            ActiveDurationMilliseconds = 500,
            Enabled = true
        });
        return project;
    }

    private static AutomationScenario CreateSinglePulseScenario(Journey journey, Guid stop1Id, int stopIndex)
    {
        var scenario = new AutomationScenario { Name = "AllFamiliesScenario" };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(journey.EventPlan.Events[0].WorkflowId!.Value);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey.Id,
            IsActive = true,
            CurrentStopId = stop1Id,
            CurrentStopIndex = stopIndex
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = 0,
            Order = 0,
            InPort = 1,
            IsActive = true
        });
        return scenario;
    }

    private static (Project Project, AutomationScenario Scenario) CreateSimpleScenarioProject(bool throwInAction)
    {
        var workflow = new Workflow
        {
            Name = "Simple",
            Actions =
            [
                throwInAction
                    ? new WorkflowAction { Name = "InvalidAction", Type = ActionType.Command, Command = null }
                    : new WorkflowAction { Name = "ValidAction", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }
            ]
        };
        var journey = new Journey { Name = "Main", IsActive = false };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        var project = new Project { Name = "IsolationProject" };
        project.Workflows.Add(workflow);
        project.Journeys.Add(journey);

        var scenario = new AutomationScenario { Name = "IsolationScenario" };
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
        return (project, scenario);
    }
}
