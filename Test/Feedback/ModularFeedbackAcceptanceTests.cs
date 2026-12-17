// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Backend.Service.Feedback;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Feedback.Base;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.Sound;
using Moba.Speech.Base;
using Moba.Test.Helpers;
using Moq;

[TestFixture]
internal sealed class ModularFeedbackAcceptanceTests
{
    [Test]
    public async Task Scenario1_RestartProjectA_RestoresCount10Plus2To12_WhileProjectBRemainsIsolated()
    {
        var storeA = new MemoryCounterStore(new Dictionary<uint, ulong> { [1] = 10 });
        var storeB = new MemoryCounterStore(new Dictionary<uint, ulong> { [1] = 4 });
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var settings = CreateSettings(countOfFeedbackPoints: 4, useTimerFilter: false);

        var projectA = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Project A",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-a",
                    Name = "RFID A",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ]
        };
        var projectB = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Project B",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-b",
                    Name = "RFID B",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ]
        };

        var trackingA = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));
        var trackingB = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));
        var z21A = new Mock<IZ21>();
        var z21B = new Mock<IZ21>();

        var countersA = new InPortCounterService(
            new FeedbackSourceComposer(z21A.Object, settings, (IFeedbackSourceProvider[])[trackingA]),
            settings, clock, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InStore(storeA), new EventBus(NullLogger<EventBus>.Instance));
        await using var countersALifetime = countersA.ConfigureAwait(false);
        var countersB = new InPortCounterService(
            new FeedbackSourceComposer(z21B.Object, settings, (IFeedbackSourceProvider[])[trackingB]),
            settings, clock, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InStore(storeB), new EventBus(NullLogger<EventBus>.Instance));
        await using var countersBLifetime = countersB.ConfigureAwait(false);

        await countersA.TryInitializeAsync().ConfigureAwait(false);
        await countersB.TryInitializeAsync().ConfigureAwait(false);
        await countersA.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);
        await countersB.ConfigureProjectSourcesAsync(projectB).ConfigureAwait(false);

        var sourceA = (SimulatedRfidFeedbackSource)trackingA.CreatedSources.Single();
        sourceA.SubmitTagRead("CH1", "TAG-1", sequence: 1);
        sourceA.SubmitTagRead("CH1", "TAG-2", sequence: 2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(countersA.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(12UL));
            Assert.That(countersB.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(4UL));
        }
    }

    [Test]
    public async Task Scenario2_3_4_GapCounts_ManualSet10Plus2_AndJourneyTransitionsNeverResetCounters()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 30, 0, TimeSpan.Zero));
        var settings = CreateSettings(countOfFeedbackPoints: 4, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var provider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));

        TaskCompletionSource[] executionSignals =
        [
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously),
            new(TaskCreationOptions.RunContinuationsAsynchronously)
        ];
        var executedWorkflows = new List<Guid>();
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowExecutionRequest, CancellationToken>((req, _) =>
            {
                executedWorkflows.Add(req.Workflow.Id);
                var index = executedWorkflows.Count - 1;
                if (index < executionSignals.Length)
                {
                    executionSignals[index].TrySetResult();
                }
            })
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        var sharedWorkflow = new Workflow { Id = Guid.NewGuid(), Name = "Reusable Announcement" };
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Gap and Lifecycle Layout",
            Workflows = [sharedWorkflow],
            Journeys =
            [
                new Journey
                {
                    Id = Guid.NewGuid(),
                    Name = "Line 1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events =
                        [
                            new JourneyEvent { InPort = 1, Count = 1, WorkflowId = sharedWorkflow.Id },
                            new JourneyEvent { InPort = 1, Count = 3, WorkflowId = sharedWorkflow.Id },
                            new JourneyEvent { InPort = 2, Count = 12, WorkflowId = sharedWorkflow.Id }
                        ]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "Reader 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 },
                        new FeedbackPortMapping { TechnicalChannel = "B", InPort = 2 }
                    ]
                }
            ]
        };

        var counters = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[provider]),
            settings, clock, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        await using var countersLifetime = counters.ConfigureAwait(false);
        await counters.TryInitializeAsync().ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        using var runtime = CreateRuntime(z21.Object, counters, settings, bus, workflowService.Object, clock);
        await runtime.StartAsync().ConfigureAwait(false);
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        var source = (SimulatedRfidFeedbackSource)provider.CreatedSources.Single();

        // Count 1 matches (wf once), Count 2 is a gap (no match), Count 3 matches (wf twice), counter stays at 3.
        source.SubmitTagRead("A", "T1", 1);
        await executionSignals[0].Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        source.SubmitTagRead("A", "T2", 2);
        source.SubmitTagRead("A", "T3", 3);
        await executionSignals[1].Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        // Deactivate and reactivate journey via UpdateProjectAsync -> counter does NOT reset.
        project.Journeys[0].IsActive = false;
        await runtime.UpdateProjectAsync(project).ConfigureAwait(false);
        project.Journeys[0].IsActive = true;
        await runtime.UpdateProjectAsync(project).ConfigureAwait(false);

        // Manual Set(2, 10) emits no workflow; next 2 inputs reach 12 and fire sharedWorkflow a 3rd time.
        counters.Set(2, 10);
        Assert.That(executedWorkflows, Has.Count.EqualTo(2));

        source.SubmitTagRead("B", "T4", 4);
        source.SubmitTagRead("B", "T5", 5);
        await executionSignals[2].Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(3UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(12UL));
            Assert.That(executedWorkflows, Has.Count.EqualTo(3));
        }
    }

    [Test]
    public async Task Scenario5_And_6_KnownUnknownAmbiguousMatching_SourceFeedbackContext_AndInactiveJourney()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 13, 0, 0, TimeSpan.Zero));
        var settings = CreateSettings(countOfFeedbackPoints: 4, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));
        var camProvider = new TrackingProvider(new SimulatedCameraFeedbackSourceProvider(clock));

        var firstSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedContexts = new List<ActionExecutionContext>();
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowExecutionRequest, CancellationToken>((req, _) =>
            {
                capturedContexts.Add(req.Context);
                if (capturedContexts.Count == 1)
                {
                    firstSignal.TrySetResult();
                }
                else if (capturedContexts.Count == 2)
                {
                    secondSignal.TrySetResult();
                }
            })
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        var locoKnown = new Locomotive { Id = Guid.NewGuid(), Name = "BR 110" };
        var wfKnownRfid = new Workflow { Id = Guid.NewGuid(), Name = "Known RFID Only" };
        var wfUnrestricted = new Workflow { Id = Guid.NewGuid(), Name = "Unrestricted" };
        var wfInactive = new Workflow { Id = Guid.NewGuid(), Name = "Inactive Journey WF" };

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Identity Matching Layout",
            Locomotives = [locoKnown],
            Workflows = [wfKnownRfid, wfUnrestricted, wfInactive],
            Journeys =
            [
                new Journey
                {
                    Id = Guid.NewGuid(),
                    Name = "Active Journey",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events =
                        [
                            new JourneyEvent
                            {
                                InPort = 2,
                                Count = 1,
                                WorkflowId = wfKnownRfid.Id,
                                RequiredSourceType = FeedbackSourceType.Rfid,
                                RequiredLocomotiveId = locoKnown.Id
                            },
                            new JourneyEvent
                            {
                                InPort = 2,
                                Count = 2,
                                WorkflowId = wfKnownRfid.Id,
                                RequiredLocomotiveId = locoKnown.Id
                            },
                            new JourneyEvent
                            {
                                InPort = 2,
                                Count = 3,
                                WorkflowId = wfKnownRfid.Id,
                                RequiredLocomotiveId = locoKnown.Id
                            },
                            new JourneyEvent
                            {
                                InPort = 2,
                                Count = 3,
                                WorkflowId = wfUnrestricted.Id
                            }
                        ]
                    }
                },
                new Journey
                {
                    Id = Guid.NewGuid(),
                    Name = "Inactive Journey",
                    IsActive = false,
                    EventPlan = new JourneyEventPlan
                    {
                        Events =
                        [
                            new JourneyEvent { InPort = 2, Count = 1, WorkflowId = wfInactive.Id }
                        ]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-gate",
                    Name = "RFID Gate",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH2", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-gate",
                    Name = "Camera Gate",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2, AllowSharedInPort = true }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    RawIdentifier = "E0040150",
                    LocomotiveId = locoKnown.Id,
                    SourceType = FeedbackSourceType.Rfid
                }
            ]
        };

        var counters = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider, camProvider]),
            settings, clock, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        await using var countersLifetime = counters.ConfigureAwait(false);
        using var runtime = CreateRuntime(z21.Object, counters, settings, bus, workflowService.Object, clock);
        await runtime.StartAsync().ConfigureAwait(false);
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        var rfid = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();
        var cam = (SimulatedCameraFeedbackSource)camProvider.CreatedSources.Single();

        // Count 1: Known tag E0040150 -> wfKnownRfid runs with SourceFeedback; wfInactive never runs!
        rfid.SubmitTagRead("CH2", "E0040150", sequence: 1);
        await firstSignal.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        Assert.That(capturedContexts, Has.Count.EqualTo(1));

        // Count 2: Unknown tag 0xDEAD -> counter reaches 2, wfKnownRfid is rejected!
        var unknownProcessed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        counters.SnapshotChanged += (_, _) => unknownProcessed.TrySetResult();
        rfid.SubmitTagRead("CH2", "0xDEAD", sequence: 2);
        await unknownProcessed.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(2UL));
            Assert.That(capturedContexts, Has.Count.EqualTo(1));
        }

        // Count 3: Ambiguous camera frame ["BR 110", "BR 218"] -> counter reaches 3, wfKnownRfid rejected, wfUnrestricted fires!
        cam.SubmitDetection("Z2", (string[])["BR 110", "BR 218"], sequence: 1);
        await secondSignal.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(3UL));
            Assert.That(capturedContexts, Has.Count.EqualTo(2));
            Assert.That(capturedContexts[0].SourceFeedback, Is.Not.Null);
            Assert.That(capturedContexts[0].SourceFeedback!.SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(capturedContexts[0].SourceFeedback!.VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Known(locoKnown.Id, "E0040150")));
            Assert.That(capturedContexts[1].SourceFeedback!.SourceType, Is.EqualTo(FeedbackSourceType.Camera));
            Assert.That(capturedContexts[1].SourceFeedback!.VehicleIdentity.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Ambiguous));
            Assert.That(capturedContexts.Select(c => c.CurrentJourney!.Name), Has.All.EqualTo("Active Journey"));
        }
    }

    [Test]
    public async Task Scenario7_And_8_RuntimeSnapshotAndViewModelsProjectFeedbackHealthAndSourceMetadata_ScopedByProjectId()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 13, 30, 0, TimeSpan.Zero));
        var settings = new UiSettings();
        settings.Counter.CountOfFeedbackPoints = 3;
        settings.Counter.UseTimerFilter = false;

        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));
        var locoId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var project = new Project
        {
            Id = projectId,
            Name = "Status Projection Project",
            Locomotives = [new Locomotive { Id = locoId, Name = "BR 103" }],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-main",
                    Name = "Main Station RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "bad-provider",
                    Name = "Broken Camera Module",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "missing-provider",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "C1", InPort = 2 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { RawIdentifier = "TAG-103", LocomotiveId = locoId, SourceType = FeedbackSourceType.Rfid }
            ]
        };

        var counters = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider]),
            settings, clock, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        await using var countersLifetime = counters.ConfigureAwait(false);
        using var runtime = CreateRuntime(z21.Object, counters, settings, bus, Mock.Of<IWorkflowService>(), clock);

        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(d => d.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(a => a());
        dispatcher.Setup(d => d.InvokeOnUiAsync(It.IsAny<Func<Task>>())).Returns<Func<Task>>(f => f());
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(s => s.GetSettings()).Returns(settings);
        persistence.Setup(s => s.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        var settingsPage = CreateSettingsPage(settings, persistence.Object, dispatcher.Object);
        var session = CreateSolutionSession(new Solution { Projects = [project] }, dispatcher.Object);

        using var counterVm = new InPortCounterViewModel(
            session, runtime, bus, Mock.Of<IRuntimeCommandGateway>(), settingsPage, persistence.Object, NullLogger<InPortCounterViewModel>.Instance);
        using var statusVm = new SystemStatusViewModel(bus, session, settingsPage, clock);

        await runtime.StartAsync().ConfigureAwait(false);
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        var rfid = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();
        rfid.SubmitTagRead("CH1", "TAG-103", sequence: 1);

        var snapshotAfterRead = runtime.Current;
        var stat1 = counterVm.Statistics.Single(s => s.InPort == 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshotAfterRead.ProjectId, Is.EqualTo(projectId));
            Assert.That(snapshotAfterRead.FeedbackSources, Has.Count.EqualTo(2));
            Assert.That(snapshotAfterRead.FeedbackSources[0].State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(snapshotAfterRead.FeedbackSources[1].State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(snapshotAfterRead.FeedbackSources[1].ErrorCode, Is.EqualTo("feedback.unknown_provider"));
            Assert.That(stat1.Count, Is.EqualTo(1UL));
            Assert.That(stat1.LastSourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(stat1.LastLocomotiveId, Is.EqualTo(locoId));
            Assert.That(statusVm.FeedbackSources, Has.Count.EqualTo(2));
            Assert.That(statusVm.FeedbackSourcesStatusText, Does.Contain("Main Station RFID (Connected)"));
            Assert.That(statusVm.FeedbackSourcesStatusText, Does.Contain("Broken Camera Module (Faulted:"));
            Assert.That(statusVm.FeedbackSourcesStatusText, Does.Not.Contain("__default-z21-rbus__"));
        }

        // Transition healthy RFID source -> Disconnected with reason, verify live snapshot and formatted status update.
        rfid.SetHealth(FeedbackSourceConnectionState.Disconnected, "rfid.port_closed", "COM4 offline");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusVm.FeedbackSources[0].State, Is.EqualTo(FeedbackSourceConnectionState.Disconnected));
            Assert.That(statusVm.FeedbackSourcesStatusText, Does.Contain("Main Station RFID (Disconnected: COM4 offline)"));
        }
    }

    [Test]
    public async Task Scenario9_UndoRedoAndSolutionSession_RemainIsolatedFromRuntimeCountersAndSightings()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 14, 0, 0, TimeSpan.Zero));
        var settings = CreateSettings(countOfFeedbackPoints: 2, useTimerFilter: false);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(clock));
        var store = new MemoryCounterStore(new Dictionary<uint, ulong> { [1] = 7 });

        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Undo Isolation",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-iso",
                    Name = "Isolation RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ]
        };

        var counters = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider]),
            settings, clock, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(store), bus);
        await using var countersLifetime = counters.ConfigureAwait(false);
        await counters.TryInitializeAsync().ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(d => d.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(a => a());
        using var runtime = CreateRuntime(z21.Object, counters, settings, bus, Mock.Of<IWorkflowService>(), clock);
        var history = new SolutionHistoryService();
        var session = CreateSolutionSession(new Solution { Projects = [project] }, dispatcher.Object, history);

        var source = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();
        source.SubmitTagRead("CH1", "TAG-X", sequence: 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(8UL));
            Assert.That(session.HasUnsavedChanges, Is.False);
            Assert.That(history.CanUndo, Is.False);
        }

        // Editing persisted domain model (Project.Name) via history + undo/redo does not alter runtime counters.
        var originalName = project.Name;
        project.Name = "Renamed";
        history.Record("Rename project", () => project.Name = originalName, () => project.Name = "Renamed", owner: project);
        history.Undo();
        history.Redo();

        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(8UL));
    }

    private static SettingsPageViewModel CreateSettingsPage(
        UiSettings settings,
        ISettingsService persistence,
        IUiDispatcher dispatcher)
    {
        var toggles = new Mock<IFeatureTogglePageProvider>();
        toggles.Setup(provider => provider.GetToggleablePages()).Returns([]);
        var layout = new LayoutPersistenceService(persistence, new LayoutColumnWidthsViewModel(), NullLogger<LayoutPersistenceService>.Instance);
        return new SettingsPageViewModel(settings, persistence, layout, dispatcher, NullLogger<SettingsPageViewModel>.Instance, toggles.Object, new NullSpeechOutput());
    }

    private static SolutionSession CreateSolutionSession(
        Solution solution,
        IUiDispatcher dispatcher,
        ISolutionHistoryService? history = null)
    {
        var viewModelServices = new SolutionViewModelServices(
            new NullFilePickerService(),
            new NullSoundPlayer(),
            NullLoggerFactory.Instance);
        return new SolutionSession(
            solution,
            Mock.Of<ISolutionIoService>(),
            dispatcher,
            Mock.Of<IProjectRuntimeHost>(),
            NullLogger<SolutionSession>.Instance,
            viewModelServices,
            history);
    }

    private static MobaRuntimeService CreateRuntime(
        IZ21 z21,
        InPortCounterService counters,
        AppSettings settings,
        IEventBus bus,
        IWorkflowService workflowService,
        TimeProvider timeProvider) =>
        new(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext
                {
                    Z21 = z21,
                    SpeechOutput = Mock.Of<ISpeechOutput>(),
                    SoundPlayer = Mock.Of<ISoundPlayer>()
                }),
                Settings = settings,
                EventBus = bus,
                JourneyManagerFactory = new JourneyManagerFactory(
                    workflowService,
                    new JourneyStopTransitionService(),
                    new NullJourneyRuntimeStateStore(),
                    bus,
                    timeProvider,
                    NullLoggerFactory.Instance),
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

    private static AppSettings CreateSettings(int countOfFeedbackPoints, bool useTimerFilter)
    {
        var settings = new AppSettings();
        settings.Counter.CountOfFeedbackPoints = countOfFeedbackPoints;
        settings.Counter.UseTimerFilter = useTimerFilter;
        return settings;
    }

    private sealed class MemoryCounterStore(IReadOnlyDictionary<uint, ulong> initialCounts) : IInPortCounterStore
    {
        private readonly Dictionary<uint, ulong> _counts = new(initialCounts);

        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, ulong>>(new Dictionary<uint, ulong>(_counts));

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default)
        {
            _counts.Clear();
            foreach (var (key, value) in counts)
            {
                _counts[key] = value;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class TrackingProvider(IFeedbackSourceProvider inner) : IFeedbackSourceProvider
    {
        public List<IFeedbackSource> CreatedSources { get; } = [];

        public string ProviderKey => inner.ProviderKey;

        public FeedbackSourceType SourceType => inner.SourceType;

        public IFeedbackSource Create(FeedbackSourceConfig config)
        {
            var source = inner.Create(config);
            CreatedSources.Add(source);
            return source;
        }
    }
}
