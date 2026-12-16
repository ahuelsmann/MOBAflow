// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Backend.Service.Interlocking;
using Moba.Backend.Service.Recording;
using Moba.Backend.Service.TrackPlan;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Feedback.Base;
using Moba.SharedUI.Desktop.Service;
using Moba.Test.Helpers;
using Moba.Test.Mocks;
using Moba.Test.TestData;
using Moq;

[TestFixture]
internal sealed class UnifiedFeedbackConsumersTests
{
    [Test]
    public async Task NonZ21Project_IgnoresUnconfiguredRBusTraffic_WhileModularSourceDrivesAllConsumers()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var receivedEvents = new List<FeedbackReceivedEvent>();
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        try
        {
            using var customSource = new ManualFeedbackSource("rfid-only", FeedbackSourceType.Rfid);
            var provider = new Mock<IFeedbackSourceProvider>();
            provider.SetupGet(p => p.ProviderKey).Returns("rfid-only");
            provider.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Rfid);
            provider.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>())).Returns(customSource);

            var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 6, UseTimerFilter = false } };
            using var counters = TestRuntimes.Counters(z21, settings, eventBus: eventBus, providers: (IFeedbackSourceProvider[])[provider.Object]);

            var workflow = new Workflow { Name = "PlatformAnnouncement" };
            var station = new Station
            {
                Name = "Central",
                Platforms = [new Platform { Number = 1, InPort = 2, WorkflowId = workflow.Id }]
            };
            var locoId = Guid.NewGuid();
            var project = new Project
            {
                Name = "RfidLayout",
                Workflows = [workflow],
                Stations = [station],
                Locomotives = [new Locomotive { Id = locoId, Name = "BR 110", DigitalAddress = 7 }],
                LocomotiveWhistleRules =
                [
                    new LocomotiveWhistleRule { LocomotiveId = locoId, InPort = 2, FunctionIndex = 2, ActiveDurationMilliseconds = 500 }
                ],
                FeedbackSources =
                [
                    new FeedbackSourceDefinition
                    {
                        SourceInstanceId = "rfid-only",
                        Name = "RFID Only",
                        SourceType = FeedbackSourceType.Rfid,
                        ProviderKey = "rfid-only",
                        PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2 }]
                    }
                ],
                Interlocking = new InterlockingDefinition
                {
                    Blocks =
                    [
                        new BlockDefinition
                        {
                            Name = "Block 2",
                            FeedbackInputs =
                            [
                                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
                            ]
                        }
                    ]
                }
            };

            await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

            var trackId = Guid.NewGuid();
            var lookup = new Mock<ITrackFeedbackLookup>();
            lookup.Setup(l => l.GetTrackIdsByFeedbackInPort(2)).Returns((Guid[])[trackId]);
            lookup.Setup(l => l.GetTrackIdsByFeedbackInPort(5)).Returns(Array.Empty<Guid>());

            var railroadState = new RailroadState();
            using var projector = new TrackPlanRailroadStateProjector(eventBus, lookup.Object, railroadState);
            projector.Activate();

            using var highlighter = new TrackPlanFeedbackHighlighter(eventBus, lookup.Object, NullLogger<TrackPlanFeedbackHighlighter>.Instance);
            highlighter.Activate();

            var workflowService = new Mock<IWorkflowService>();
            workflowService.Setup(s => s.ExecuteAsync(It.IsAny<Workflow>(), It.IsAny<ActionExecutionContext>()))
                .Returns(Task.CompletedTask);
            using var platformManager = new PlatformManager(
                eventBus,
                project,
                station,
                workflowService.Object,
                new ActionExecutionContext { Z21 = z21 },
                NullLogger<PlatformManager>.Instance);

            var whistleGateway = new Mock<ILocomotiveFunctionCommandGateway>();
            whistleGateway.SetupGet(g => g.IsConnected).Returns(true);
            var whistleFired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            whistleGateway.Setup(g => g.SetFunctionAsync(7, 2, true, It.IsAny<CancellationToken>()))
                .Callback(() => whistleFired.TrySetResult())
                .Returns(Task.CompletedTask);
            using var whistles = new LocomotiveWhistleAutomationService(
                eventBus,
                whistleGateway.Object,
                NullLogger<LocomotiveWhistleAutomationService>.Instance,
                TimeProvider.System);
            whistles.Activate(project);

            var interlocking = new InterlockingRuntimeService(
                z21,
                eventBus,
                TimeProvider.System,
                NullLogger<InterlockingRuntimeService>.Instance);
            await using var interlockingLifetime = interlocking.ConfigureAwait(false);
            await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

            var stateEvents = new List<FeedbackStateChangedEvent>();
            var countedObservations = new List<FeedbackCountedObservation>();
            eventBus.Subscribe<FeedbackReceivedEvent>(receivedEvents.Add);
            eventBus.Subscribe<FeedbackStateChangedEvent>(stateEvents.Add);
            counters.Counted += (_, obs) => countedObservations.Add(obs);

            // Raw Z21 R-BUS packet must be ignored because the project opted into explicit non-Z21 sources.
            udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(receivedEvents, Is.Empty);
                Assert.That(stateEvents, Is.Empty);
                Assert.That(countedObservations, Is.Empty);
                Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.Zero);
            }

            // Emit an RFID observation on InPort 2 -> drives counter, bus events, platform, track plan, whistle, recorder, interlocking.
            var correlationId = Guid.NewGuid();
            customSource.Emit(2, FeedbackVehicleIdentity.Known(locoId, "TAG-07"), correlationId);
            customSource.EmitOccupancy(2, isOccupied: true, correlationId);
            await whistleFired.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            var mapper = new Z21RecordingEventMapper();
            var recorded = mapper.Map(receivedEvents.Single());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(countedObservations, Has.Count.EqualTo(1));
                Assert.That(countedObservations[0].SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
                Assert.That(countedObservations[0].VehicleIdentity.LocomotiveId, Is.EqualTo(locoId));
                Assert.That(receivedEvents, Has.Count.EqualTo(1));
                Assert.That(receivedEvents[0].InPort, Is.EqualTo(2));
                Assert.That(receivedEvents[0].SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
                Assert.That(receivedEvents[0].LocomotiveId, Is.EqualTo(locoId));
                Assert.That(stateEvents, Has.Count.EqualTo(1));
                Assert.That(stateEvents[0].InPort, Is.EqualTo(2));
                Assert.That(stateEvents[0].IsActive, Is.True);
                Assert.That(platformManager.GetState(station.Platforms[0].Id)?.Counter, Is.EqualTo(1));
                Assert.That(railroadState.GetLastFeedback(trackId), Is.Not.Null);
                Assert.That(highlighter.HasActiveHighlights, Is.True);
                Assert.That(recorded.TypeKey, Is.EqualTo("z21.feedback.activated"));
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }

        Assert.That(receivedEvents, Has.Count.EqualTo(1), "Draining Z21 pipeline must not surface ignored R-BUS InPort 5 traffic.");
    }

    [Test]
    public async Task SimulateFeedbackAsync_RoutesThroughNormalizedFeedbackPipelineWithoutCallingZ21Diagnostics()
    {
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 4, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings, eventBus: bus);
        using var runtime = TestRuntimes.Create(z21.Object, counters, new TestRuntimeOptions { Settings = settings, EventBus = bus });

        var project = new Project
        {
            Name = "SimProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-only",
                    Name = "RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "missing-in-test"
                }
            ]
        };
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);

        var counted = new List<FeedbackCountedObservation>();
        var received = new List<FeedbackReceivedEvent>();
        var states = new List<FeedbackStateChangedEvent>();
        counters.Counted += (_, obs) => counted.Add(obs);
        bus.Subscribe<FeedbackReceivedEvent>(received.Add);
        bus.Subscribe<FeedbackStateChangedEvent>(states.Add);

        await runtime.SimulateFeedbackAsync(3).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            z21.Verify(z => z.SimulateFeedback(It.IsAny<int>()), Times.Never);
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 3).Count, Is.EqualTo(1UL));
            Assert.That(counted, Has.Count.EqualTo(1));
            Assert.That(counted[0].SourceInstanceId, Is.EqualTo("__simulated__"));
            Assert.That(counted[0].SourceType, Is.EqualTo(FeedbackSourceType.Occupancy));
            Assert.That(received, Has.Count.EqualTo(1));
            Assert.That(received[0].InPort, Is.EqualTo(3));
            Assert.That(states, Is.Empty, "Simulated counter pulse must not mutate live interlocking occupancy.");
        }
    }

    private sealed class ManualFeedbackSource(string sourceInstanceId, FeedbackSourceType sourceType) : IFeedbackSource
    {
        public string SourceInstanceId { get; } = sourceInstanceId;
        public FeedbackSourceType SourceType { get; } = sourceType;
        public FeedbackSourceCapabilities Capabilities { get; } = new(sourceType, true, true, true);
        public FeedbackSourceHealth CurrentHealth { get; } = new("RFID Only", FeedbackSourceConnectionState.Connected);

        public event Action<FeedbackRawObservation>? ObservationProduced;
        public event Action<FeedbackOccupancyChanged>? OccupancyChanged;
        public event Action<FeedbackSourceHealth>? HealthChanged { add { } remove { } }

        public void Emit(uint inPort, FeedbackVehicleIdentity identity, Guid correlationId) =>
            ObservationProduced?.Invoke(new FeedbackRawObservation(SourceInstanceId, SourceType, inPort, identity, correlationId));

        public void EmitOccupancy(uint inPort, bool isOccupied, Guid correlationId) =>
            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(SourceInstanceId, inPort, isOccupied, correlationId));

        public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings) { }
        public void Dispose() { }
    }
}
