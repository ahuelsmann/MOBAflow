// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Backend.Service.Feedback;
using Moba.Backend.Service.ProjectRuntimes;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Feedback.Base;
using Moba.Test.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

[TestFixture]
internal sealed class InPortCounterNormalizationTests
{
    [Test]
    public void Z21OccupancyFeedbackSource_MapsDefaultOneToOneAndReflectsConnectionHealth()
    {
        var z21 = new Mock<IZ21>();
        z21.SetupGet(x => x.IsConnected).Returns(false);

        var config = new FeedbackSourceConfig(
            Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
            Z21OccupancyFeedbackSource.DefaultDisplayName,
            FeedbackSourceType.Occupancy,
            Z21OccupancyFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.Zero,
            "fp");

        using var source = new Z21OccupancyFeedbackSource(z21.Object, config);
        var observations = new List<FeedbackRawObservation>();
        var occupancyChanges = new List<FeedbackOccupancyChanged>();
        var healthChanges = new List<FeedbackSourceHealth>();
        source.ObservationProduced += observations.Add;
        source.OccupancyChanged += occupancyChanges.Add;
        source.HealthChanged += healthChanges.Add;

        z21.Raise(x => x.OnConnectedChanged += null, true);
        z21.Raise(x => x.Received += null, new FeedbackResult(CreateRBusPacket(2)));
        z21.Raise(x => x.FeedbackReleased += null, 2, Guid.NewGuid());
        z21.Raise(x => x.OnConnectionLost += null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observations, Has.Count.EqualTo(1));
            Assert.That(observations[0].InPort, Is.EqualTo(2u));
            Assert.That(observations[0].SourceType, Is.EqualTo(FeedbackSourceType.Occupancy));
            Assert.That(observations[0].SourceInstanceId, Is.EqualTo(Z21OccupancyFeedbackSource.DefaultSourceInstanceId));
            Assert.That(observations[0].VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.None));
            Assert.That(occupancyChanges.Select(c => (c.InPort, c.IsOccupied)), Is.EqualTo(new[] { (2u, true), (2u, false) }));
            Assert.That(healthChanges.Select(h => h.State),
                Is.EqualTo(new[] { FeedbackSourceConnectionState.Connected, FeedbackSourceConnectionState.Disconnected }));
        }
    }

    [Test]
    public async Task ProjectRuntimeFactory_IsolatesZ21FeedbackPerRuntimeLease()
    {
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 4, UseTimerFilter = false } };
        var projectA = new Project { Name = "Layout A", Z21 = new Z21Endpoint { IpAddress = "192.168.0.10" } };
        var projectB = new Project { Name = "Layout B", Z21 = new Z21Endpoint { IpAddress = "192.168.0.20" } };

        var z21A = new Mock<IZ21>();
        var z21B = new Mock<IZ21>();
        var created = 0;
        var registry = new Z21ConnectionRegistry(
            () => new ForwardingEventBus(
                new EventBus(NullLogger<EventBus>.Instance),
                new EventBus(NullLogger<EventBus>.Instance),
                action => action()),
            _ => created++ == 0 ? z21A.Object : z21B.Object);
        await using var registryLifetime = registry.ConfigureAwait(false);

        var services = new ProjectRuntimeServices
        {
            Settings = settings,
            ActionExecutor = Mock.Of<IActionExecutor>(),
            WorkflowDependencies = new WorkflowServiceDependencies
            {
                Validator = new WorkflowValidator(),
                EffectPlanner = new WorkflowEffectPlanner(),
                EventBus = new EventBus(NullLogger<EventBus>.Instance),
                TraceStore = new WorkflowTraceStore(),
                TimeProvider = TimeProvider.System,
                Logger = NullLogger<WorkflowService>.Instance
            },
            SharedExecutionContext = new ActionExecutionContext { Z21 = z21A.Object },
            StopTransitionService = new JourneyStopTransitionService(),
            RuntimeStateStore = new NullJourneyRuntimeStateStore(),
            TimeProvider = TimeProvider.System,
            LoggerFactory = NullLoggerFactory.Instance,
            CounterPersistence = _ => InPortCounterPersistence.InMemory
        };

        var factory = new ProjectRuntimeFactory(registry, services);
        var runtimeA = factory.Create(projectA);
        await using var runtimeALifetime = runtimeA.ConfigureAwait(false);
        var runtimeB = factory.Create(projectB);
        await using var runtimeBLifetime = runtimeB.ConfigureAwait(false);

        await runtimeA.StartAsync().ConfigureAwait(false);
        await runtimeB.StartAsync().ConfigureAwait(false);

        RaiseZ21RBus(z21A, 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runtimeA.Runtime.Current.InPortCounters.Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(runtimeB.Runtime.Current.InPortCounters.Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public async Task ProjectRuntimeFactory_ProjectWithExplicitNonZ21Source_DoesNotAttachDefaultZ21FallbackOnCreate()
    {
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 4, UseTimerFilter = false } };
        var project = new Project
        {
            Name = "RFID Only Project",
            Z21 = new Z21Endpoint { IpAddress = "192.168.0.10" },
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-only",
                    Name = "RFID Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "rfid-1", InPort = 1 }]
                }
            ]
        };

        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var registry = new Z21ConnectionRegistry(
            () => new ForwardingEventBus(
                new EventBus(NullLogger<EventBus>.Instance),
                new EventBus(NullLogger<EventBus>.Instance),
                action => action()),
            _ => z21.Object);
        await using var registryLifetime = registry.ConfigureAwait(false);

        var services = new ProjectRuntimeServices
        {
            Settings = settings,
            ActionExecutor = Mock.Of<IActionExecutor>(),
            WorkflowDependencies = new WorkflowServiceDependencies
            {
                Validator = new WorkflowValidator(),
                EffectPlanner = new WorkflowEffectPlanner(),
                EventBus = new EventBus(NullLogger<EventBus>.Instance),
                TraceStore = new WorkflowTraceStore(),
                TimeProvider = TimeProvider.System,
                Logger = NullLogger<WorkflowService>.Instance
            },
            SharedExecutionContext = new ActionExecutionContext { Z21 = z21.Object },
            StopTransitionService = new JourneyStopTransitionService(),
            RuntimeStateStore = new NullJourneyRuntimeStateStore(),
            TimeProvider = TimeProvider.System,
            LoggerFactory = NullLoggerFactory.Instance,
            CounterPersistence = _ => InPortCounterPersistence.InMemory,
            FeedbackSourceProviders = (IFeedbackSourceProvider[])[new SimulatedRfidFeedbackSourceProvider(TimeProvider.System)]
        };

        var factory = new ProjectRuntimeFactory(registry, services);
        var runtime = factory.Create(project);
        await using var runtimeLifetime = runtime.ConfigureAwait(false);

        var z21Events = new List<IEvent>();
        runtime.Connection.EventBus.Subscribe<FeedbackReceivedEvent>(z21Events.Add);
        runtime.Connection.EventBus.Subscribe<FeedbackStateChangedEvent>(z21Events.Add);

        RaiseZ21RBus(z21, 1);

        var preStartStatuses = runtime.Counters.GetSourceStatuses();
        await runtime.StartAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(preStartStatuses.Select(s => s.SourceInstanceId), Is.EqualTo((string[])["rfid-only"]));
            Assert.That(z21Events, Is.Empty);
            Assert.That(runtime.Runtime.Current.FeedbackSources.Select(s => s.SourceInstanceId), Is.EqualTo((string[])["rfid-only"]));
            Assert.That(runtime.Runtime.Current.InPortCounters.Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public async Task ConfigureProjectSourcesAsync_RetainsUnchangedSourceInstanceOnRoutineUpdateAndReplacesOnProjectSwitch()
    {
        var created = new List<TrackingFeedbackSource>();
        var provider = new Mock<IFeedbackSourceProvider>();
        provider.SetupGet(p => p.ProviderKey).Returns("track-rfid");
        provider.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Rfid);
        provider.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig cfg) =>
            {
                var source = new TrackingFeedbackSource(cfg.SourceInstanceId, cfg.DisplayName);
                created.Add(source);
                return source;
            });

        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 4, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(Mock.Of<IZ21>(), settings, providers: (IFeedbackSourceProvider[])[provider.Object]);

        var projectA = new Project
        {
            Name = "A",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "Reader 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "track-rfid",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);
        Assert.That(created, Has.Count.EqualTo(1));

        // Routine update: add vehicle binding without changing source definition.
        projectA.FeedbackVehicleBindings.Add(new FeedbackVehicleBinding { RawIdentifier = "TAG-1", LocomotiveId = Guid.NewGuid() });
        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(created, Has.Count.EqualTo(1), "Unchanged source instance must be retained in place.");
            Assert.That(created[0].DisposedCount, Is.Zero);
            Assert.That(created[0].BindingUpdates, Is.EqualTo(1));
        }

        // Switching to a different Project.Id must dispose prior sources.
        var projectB = new Project
        {
            Name = "B",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "Reader 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "track-rfid",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(projectB).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(created[0].DisposedCount, Is.EqualTo(1));
            Assert.That(created, Has.Count.EqualTo(2));
        }
    }

    [Test]
    public async Task PerProjectCounters_WaitForProjectSelectionBeforeCountingAndStampAuthoritativeUtc()
    {
        var clock = new OffsetTimeProvider(
            new DateTimeOffset(2026, 7, 1, 10, 0, 0, TimeSpan.FromHours(2)),
            TimeZoneInfo.CreateCustomTimeZone("Test+02", TimeSpan.FromHours(2), "Test+02", "Test+02"));

        var store = new DeferredInPortCounterStore();
        var z21 = new Mock<IZ21>();
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 2, UseTimerFilter = false } };
        var counters = TestRuntimes.Counters(z21.Object, settings, clock, projectStoreFactory: _ => store);
        await using var countersLifetime = counters.ConfigureAwait(false);

        // Before project selection, mobile PerProject counters must not count incoming Z21 signals.
        RaiseZ21RBus(z21, 1);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);

        var projectId = Guid.NewGuid();
        var selectTask = counters.SelectProjectAsync(projectId);
        await store.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(new Project { Id = projectId }).ConfigureAwait(false);

        // Observation arriving while store is still loading must be buffered with UTC intake time.
        RaiseZ21RBus(z21, 1);
        clock.Advance(TimeSpan.FromSeconds(30));
        store.CompleteLoad(new Dictionary<uint, ulong> { [1] = 5 });
        await selectTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        var snapshot = counters.GetSnapshot().Single(c => c.InPort == 1);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshot.Count, Is.EqualTo(6UL));
            Assert.That(snapshot.LastFeedbackTime, Is.EqualTo(new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.Zero)));
            Assert.That(snapshot.LastFeedbackTime!.Value.Offset, Is.EqualTo(TimeSpan.Zero));
        }
    }

    [Test]
    public async Task JourneyManager_ConvertsUtcLastFeedbackTimeUsingTimeProviderLocalTimeZone()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("Test+03", TimeSpan.FromHours(3), "Test+03", "Test+03");
        var clock = new OffsetTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), tz);
        var z21 = new Mock<IZ21>();
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings, clock);

        var journey = new Journey
        {
            IsActive = true,
            EventPlan = new JourneyEventPlan { Events = [new JourneyEvent { InPort = 1, Count = 1 }] }
        };
        var project = new Project { Journeys = [journey] };
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var factory = new JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            new JourneyStopTransitionService(),
            new NullJourneyRuntimeStateStore(),
            bus,
            clock,
            NullLoggerFactory.Instance);
        using var manager = factory.Create(project, new ActionExecutionContext { Z21 = z21.Object }, counters);

        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.FeedbackReceived += (_, _) => updated.TrySetResult();

        RaiseZ21RBus(z21, 1);
        await updated.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        var state = manager.GetState(journey.Id);
        Assert.That(state?.LastFeedbackTime, Is.EqualTo(new DateTime(2026, 7, 1, 15, 0, 0)));
    }

    [Test]
    public void CounterSaturation_AtUlongMaxValue_DoesNotWrapToZero()
    {
        var z21 = new Mock<IZ21>();
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings);
        counters.Set(1, ulong.MaxValue);

        var counted = 0;
        counters.Counted += (_, _) => counted++;
        z21.Raise(x => x.Received += null, new FeedbackResult(CreateRBusPacket(1)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single().Count, Is.EqualTo(ulong.MaxValue));
            Assert.That(counted, Is.Zero);
        }
    }

    private static void RaiseZ21RBus(Mock<IZ21> z21, int inPort) =>
        z21.Raise(x => x.Received += null, new FeedbackResult(CreateRBusPacket(inPort)));

    private static byte[] CreateRBusPacket(int inPort)
    {
        var offset = inPort - 1;
        var packet = new byte[15];
        packet[0] = 0x0F;
        packet[2] = 0x80;
        packet[4] = (byte)(offset / 80);
        packet[5 + (offset % 80 / 8)] = (byte)(1 << (offset % 8));
        return packet;
    }

    private sealed class TrackingFeedbackSource(string sourceInstanceId, string displayName) : IFeedbackSource
    {
        public int DisposedCount { get; private set; }
        public int BindingUpdates { get; private set; }
        public string SourceInstanceId { get; } = sourceInstanceId;
        public FeedbackSourceType SourceType => FeedbackSourceType.Rfid;
        public FeedbackSourceCapabilities Capabilities { get; } = new(FeedbackSourceType.Rfid, true, false, true);
        public FeedbackSourceHealth CurrentHealth { get; } = new(displayName, FeedbackSourceConnectionState.Connected);

        public event Action<FeedbackRawObservation>? ObservationProduced { add { } remove { } }
        public event Action<FeedbackOccupancyChanged>? OccupancyChanged { add { } remove { } }
        public event Action<FeedbackSourceHealth>? HealthChanged { add { } remove { } }

        public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings) => BindingUpdates++;

        public void Dispose() => DisposedCount++;
    }

    private sealed class DeferredInPortCounterStore : IInPortCounterStore
    {
        private readonly TaskCompletionSource<IReadOnlyDictionary<uint, ulong>> _loadTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource LoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default)
        {
            LoadStarted.TrySetResult();
            return _loadTcs.Task.WaitAsync(cancellationToken);
        }

        public void CompleteLoad(IReadOnlyDictionary<uint, ulong> counts) => _loadTcs.TrySetResult(counts);

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class OffsetTimeProvider(DateTimeOffset initialUtcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtcNow.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone { get; } = localTimeZone;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }
}
