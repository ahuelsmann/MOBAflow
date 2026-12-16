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
using Moba.Sound;
using Moba.Speech.Base;
using Moba.Test.Helpers;
using Moq;

[TestFixture]
internal sealed class SimulatedFeedbackSourcesTests
{
    [Test]
    public async Task SimulatedRfid_BurstAndRetransmissionAndOutOfOrderAndCooldown_BehaveDeterministically()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var locomotive = new Locomotive { Id = Guid.NewGuid(), Name = "BR 110" };
        var project = new Project
        {
            Name = "RFID Test",
            Locomotives = [locomotive],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-north",
                    Name = "North RFID Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 1000,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 2 }
                    ]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    RawIdentifier = "E0040150",
                    LocomotiveId = locomotive.Id,
                    SourceType = FeedbackSourceType.Rfid
                }
            ]
        };

        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var trackingProvider = new TrackingProvider(rfidProvider);
        var trackingComposer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[trackingProvider]);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var trackedCounter = new InPortCounterService(
            trackingComposer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        var observations = new List<FeedbackCountedObservation>();
        trackedCounter.Counted += (_, observation) => observations.Add(observation);

        await trackedCounter.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var source = (SimulatedRfidFeedbackSource)trackingProvider.CreatedSources.Single();

        // First read -> Count 1, Known identity
        source.SubmitTagRead("ANT-1", "E0040150", sequence: 10);
        // Burst within coalescing window (400ms < 1000ms) -> collapsed (0 increments)
        timeProvider.Advance(TimeSpan.FromMilliseconds(400));
        source.SubmitTagRead("ANT-1", "E0040150", sequence: 11);
        // Duplicate retransmission -> dropped
        source.SubmitTagRead("ANT-1", "E0040150", sequence: 11);
        // Out-of-order older sequence -> dropped
        source.SubmitTagRead("ANT-1", "E0040150", sequence: 9);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(trackedCounter, 2), Is.EqualTo(1UL));
            Assert.That(observations, Has.Count.EqualTo(1));
            Assert.That(observations[0].VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Known(locomotive.Id, "E0040150")));
        }

        // Advance past coalescing window -> delayed genuinely new frame accepted in host arrival order
        timeProvider.Advance(TimeSpan.FromMilliseconds(700));
        var expectedSecondTimestamp = timeProvider.GetUtcNow();
        source.SubmitTagRead("ANT-1", "E0040150", sequence: 12);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(trackedCounter, 2), Is.EqualTo(2UL));
            Assert.That(observations, Has.Count.EqualTo(2));
            Assert.That(observations[1].ObservedAtUtc, Is.EqualTo(expectedSecondTimestamp));
        }
    }

    [Test]
    public async Task SimulatedCamera_CoalescesFrames_DetectsAmbiguousLabels_AndTracksDeparture()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 5, 0, TimeSpan.Zero));
        var cameraProvider = new TrackingProvider(new SimulatedCameraFeedbackSourceProvider(timeProvider));
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var stateEvents = new List<FeedbackStateChangedEvent>();
        bus.Subscribe<FeedbackStateChangedEvent>(stateEvents.Add);

        var loco = new Locomotive { Id = Guid.NewGuid(), Name = "BR 218" };
        var project = new Project
        {
            Name = "Camera Test",
            Locomotives = [loco],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-east",
                    Name = "East Track Camera",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 1500,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-a", InPort = 3 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    RawIdentifier = "BR 218",
                    LocomotiveId = loco.Id,
                    SourceType = FeedbackSourceType.Camera
                }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[cameraProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        var counted = new List<FeedbackCountedObservation>();
        counterService.Counted += (_, obs) => counted.Add(obs);

        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var camera = (SimulatedCameraFeedbackSource)cameraProvider.CreatedSources.Single();

        // Multi-frame pass coalesces into 1 observation
        camera.SubmitDetection("zone-a", (string[])["BR 218"], sequence: 1);
        timeProvider.Advance(TimeSpan.FromMilliseconds(300));
        camera.SubmitDetection("zone-a", (string[])["BR 218"], sequence: 2);
        timeProvider.Advance(TimeSpan.FromMilliseconds(300));
        camera.SubmitDetection("zone-a", (string[])["BR 218"], sequence: 3);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(counterService, 3), Is.EqualTo(1UL));
            Assert.That(counted.Single().VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Known(loco.Id, "BR 218")));
        }

        // Clear zone (isPresent: false) emits unoccupied state without incrementing
        camera.SubmitDetection("zone-a", Array.Empty<string>(), sequence: 4, isPresent: false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(counterService, 3), Is.EqualTo(1UL));
            Assert.That(stateEvents.Last().IsActive, Is.False);
        }

        // Two distinct labels in the same frame resolve to Ambiguous
        camera.SubmitDetection("zone-a", (string[])["BR 218", "ICE 3"], sequence: 5);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(counterService, 3), Is.EqualTo(2UL));
            Assert.That(counted.Last().VehicleIdentity.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Ambiguous));
        }
    }

    [Test]
    public async Task StationaryTag_SurvivesUpdateProjectInPlace_AndSuppressesReconnectSnapshot()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 10, 10, 0, TimeSpan.Zero));
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(timeProvider));
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);

        var loco1 = new Locomotive { Id = Guid.NewGuid(), Name = "BR 103" };
        var loco2 = new Locomotive { Id = Guid.NewGuid(), Name = "BR 140" };
        var sourceId = Guid.NewGuid();
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "Stationary Tag Layout",
            Locomotives = [loco1, loco2],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    Id = sourceId,
                    SourceInstanceId = "rfid-station",
                    Name = "Station RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 1000,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { RawIdentifier = "TAG-A", LocomotiveId = loco1.Id, SourceType = FeedbackSourceType.Rfid }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);

        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var source = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();

        source.SubmitTagRead("CH1", "TAG-A", sequence: 1);
        Assert.That(CountFor(counterService, 1), Is.EqualTo(1UL));

        // Simulate UpdateProjectAsync editing vehicle bindings while the tag sits stationary over the reader.
        timeProvider.Advance(TimeSpan.FromSeconds(5));
        project.FeedbackVehicleBindings.Add(new FeedbackVehicleBinding
        {
            RawIdentifier = "TAG-B",
            LocomotiveId = loco2.Id,
            SourceType = FeedbackSourceType.Rfid
        });
        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        // Source instance was retained in place (Create called only once).
        Assert.That(rfidProvider.CreateCount, Is.EqualTo(1));

        // Reconnect snapshot of same stationary tag produces 0 spurious increments.
        source.SubmitTagRead("CH1", "TAG-A", sequence: 2, isReconnectSnapshot: true);
        Assert.That(CountFor(counterService, 1), Is.EqualTo(1UL));

        // Genuinely different tag arriving on reconnect snapshot is counted and uses updated bindings.
        var counted = new List<FeedbackCountedObservation>();
        counterService.Counted += (_, obs) => counted.Add(obs);
        source.SubmitTagRead("CH1", "TAG-B", sequence: 3, isReconnectSnapshot: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(counterService, 1), Is.EqualTo(2UL));
            Assert.That(counted.Single().VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Known(loco2.Id, "TAG-B")));
        }
    }

    [Test]
    public async Task SharedInPort_RequiresMutualOptIn_UnapprovedCollisionBecomesFaulted()
    {
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(timeProvider));
        var cameraProvider = new TrackingProvider(new SimulatedCameraFeedbackSourceProvider(timeProvider));
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);

        var unapprovedProject = new Project
        {
            Name = "Unapproved Share",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "RFID 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 4, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-1",
                    Name = "Camera 1",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z", InPort = 4, AllowSharedInPort = false }]
                }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider, cameraProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);

        await counterService.ConfigureProjectSourcesAsync(unapprovedProject).ConfigureAwait(false);

        var composedFaulted = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider, cameraProvider])
            .Compose(unapprovedProject);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rfidProvider.CreateCount, Is.Zero, "Unapproved colliding sources must not even be started.");
            Assert.That(cameraProvider.CreateCount, Is.Zero);
            Assert.That(composedFaulted, Has.Count.EqualTo(2));
            Assert.That(composedFaulted.All(p =>
            {
                using var s = p.CreateSource();
                return s.CurrentHealth.State == FeedbackSourceConnectionState.Faulted
                    && s.CurrentHealth.ErrorCode == "feedback.shared_inport_collision";
            }), Is.True);
        }

        // Now enable mutual AllowSharedInPort=true on both sources.
        unapprovedProject.FeedbackSources[1].PortMappings[0].AllowSharedInPort = true;
        await counterService.ConfigureProjectSourcesAsync(unapprovedProject).ConfigureAwait(false);

        var rfid = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();
        var cam = (SimulatedCameraFeedbackSource)cameraProvider.CreatedSources.Single();
        rfid.SubmitTagRead("A", "TAG-1", sequence: 1);
        cam.SubmitDetection("Z", (string[])["CAM-1"], sequence: 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rfid.CurrentHealth.State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(cam.CurrentHealth.State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(CountFor(counterService, 4), Is.EqualTo(2UL));
        }
    }

    [Test]
    public async Task RfidOnlyProject_IgnoresZ21RbusTraffic_WithoutCollision()
    {
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(timeProvider));
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);

        var project = new Project
        {
            Name = "RFID Only",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-only",
                    Name = "RFID Only",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);

        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        RaiseZ21RBus(z21, 1);

        Assert.That(CountFor(counterService, 1), Is.Zero);
        ((SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single()).SubmitTagRead("CH1", "TAG-1", 1);
        Assert.That(CountFor(counterService, 1), Is.EqualTo(1UL));
    }

    [Test]
    public async Task HealthTransitions_DropFramesWhileNotConnected_AndExposeStatusEvents()
    {
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var rfidProvider = new TrackingProvider(new SimulatedRfidFeedbackSourceProvider(timeProvider));
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);

        var project = new Project
        {
            Name = "Health Test",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-health",
                    Name = "RFID Health",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[rfidProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);

        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var source = (SimulatedRfidFeedbackSource)rfidProvider.CreatedSources.Single();
        var healthUpdates = new List<FeedbackSourceHealth>();
        var snapshotChangedCount = 0;
        source.HealthChanged += health => healthUpdates.Add(health);
        counterService.SnapshotChanged += (_, _) => snapshotChangedCount++;

        source.SetHealth(FeedbackSourceConnectionState.Disconnected);
        source.SubmitTagRead("CH1", "TAG-1", sequence: 1);
        Assert.That(CountFor(counterService, 1), Is.Zero);

        source.SetHealth(FeedbackSourceConnectionState.Faulted, "rfid.usb_lost", "USB reader disconnected");
        source.SubmitTagRead("CH1", "TAG-1", sequence: 2);
        Assert.That(CountFor(counterService, 1), Is.Zero);

        source.SetHealth(FeedbackSourceConnectionState.Connected);
        source.SubmitTagRead("CH1", "TAG-1", sequence: 3);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountFor(counterService, 1), Is.EqualTo(1UL));
            Assert.That(healthUpdates, Has.Count.EqualTo(3));
            Assert.That(healthUpdates[1].ErrorCode, Is.EqualTo("rfid.usb_lost"));
            Assert.That(source.CurrentHealth.State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(snapshotChangedCount, Is.GreaterThanOrEqualTo(4));
        }
    }

    [Test]
    public async Task CustomFourthFeedbackSourceProvider_IntegratesEndToEndWithoutCoreChanges()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 11, 0, 0, TimeSpan.Zero));
        var axleProvider = new AxleCounterProvider();
        var settings = CreateSettings(countOfFeedbackPoints: 8, useTimerFilter: false);
        var z21 = new Mock<IZ21>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var workflowExecuted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflowMock = new Mock<IWorkflowService>();
        workflowMock
            .Setup(w => w.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => workflowExecuted.TrySetResult())
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        var workflow = new Workflow { Name = "Axle Triggered" };
        var project = new Project
        {
            Name = "Axle Counter Layout",
            Workflows = [workflow],
            Journeys =
            [
                new Journey
                {
                    Name = "Mainline",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 5, Count = 1, WorkflowId = workflow.Id }]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "axle-1",
                    Name = "Optical Axle Counter",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "axle-counter",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "BEAM-1", InPort = 5 }]
                }
            ]
        };

        using var counterService = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[axleProvider]),
            settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, bus);
        var factory = new JourneyManagerFactory(
            workflowMock.Object,
            new JourneyStopTransitionService(),
            new NullJourneyRuntimeStateStore(),
            bus,
            timeProvider,
            NullLoggerFactory.Instance);
        using var journeyManager = factory.Create(
            project,
            new ActionExecutionContext
            {
                Z21 = z21.Object,
                SpeechOutput = Mock.Of<ISpeechOutput>(),
                SoundPlayer = Mock.Of<ISoundPlayer>()
            },
            counterService);

        await counterService.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        axleProvider.LastCreated!.Pulse("BEAM-1");
        await workflowExecuted.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        Assert.That(CountFor(counterService, 5), Is.EqualTo(1UL));
        workflowMock.Verify(
            w => w.ExecuteAsync(It.Is<WorkflowExecutionRequest>(r => r.Workflow.Id == workflow.Id), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static void RaiseZ21RBus(Mock<IZ21> z21, int inPort) =>
        z21.Raise(x => x.Received += null, new FeedbackResult(CreateRBusPacket(inPort)));

    private static ulong CountFor(InPortCounterService service, uint inPort) =>
        service.GetSnapshot().Single(counter => counter.InPort == inPort).Count;

    private static byte[] CreateRBusPacket(int inPort)
    {
        var packet = new byte[15];
        packet[0] = 0x0F;
        packet[2] = 0x80;
        var bit = inPort - 1;
        packet[5 + (bit / 8)] = (byte)(1 << (bit % 8));
        return packet;
    }

    private static AppSettings CreateSettings(int countOfFeedbackPoints, bool useTimerFilter)
    {
        var settings = new AppSettings();
        settings.Counter.CountOfFeedbackPoints = countOfFeedbackPoints;
        settings.Counter.UseTimerFilter = useTimerFilter;
        return settings;
    }

    private sealed class TrackingProvider(IFeedbackSourceProvider inner) : IFeedbackSourceProvider
    {
        public List<IFeedbackSource> CreatedSources { get; } = [];

        public int CreateCount => CreatedSources.Count;

        public string ProviderKey => inner.ProviderKey;

        public FeedbackSourceType SourceType => inner.SourceType;

        public IFeedbackSource Create(FeedbackSourceConfig config)
        {
            var source = inner.Create(config);
            CreatedSources.Add(source);
            return source;
        }
    }

    private sealed class AxleCounterProvider : IFeedbackSourceProvider
    {
        public AxleCounterSource? LastCreated { get; private set; }

        public string ProviderKey => "axle-counter";

        public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

        public IFeedbackSource Create(FeedbackSourceConfig config)
        {
            LastCreated = new AxleCounterSource(config);
            return LastCreated;
        }
    }

    private sealed class AxleCounterSource(FeedbackSourceConfig config) : IFeedbackSource
    {
        private readonly Dictionary<string, uint[]> _channels = config.PortMappings
            .GroupBy(m => m.TechnicalChannel, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(m => m.InPort).ToArray(), StringComparer.OrdinalIgnoreCase);

        public string SourceInstanceId => config.SourceInstanceId;

        public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

        public FeedbackSourceCapabilities Capabilities { get; } = new(
            FeedbackSourceType.Occupancy,
            SupportsVehicleIdentity: false,
            SupportsOccupancyState: false,
            SupportsMultipleInstances: true);

        public FeedbackSourceHealth CurrentHealth { get; } = new(config.DisplayName, FeedbackSourceConnectionState.Connected);

        public event Action<FeedbackRawObservation>? ObservationProduced;

        public event Action<FeedbackOccupancyChanged>? OccupancyChanged
        {
            add { }
            remove { }
        }

        public event Action<FeedbackSourceHealth>? HealthChanged
        {
            add { }
            remove { }
        }

        public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings) { }

        public void Pulse(string channel)
        {
            if (_channels.TryGetValue(channel, out var ports))
            {
                foreach (var inPort in ports)
                {
                    ObservationProduced?.Invoke(new FeedbackRawObservation(
                        SourceInstanceId, SourceType, inPort, FeedbackVehicleIdentity.None, Guid.NewGuid()));
                }
            }
        }

        public void Dispose() { }
    }
}
