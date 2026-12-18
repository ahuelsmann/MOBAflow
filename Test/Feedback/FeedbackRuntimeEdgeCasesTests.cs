// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Service.Feedback;
using Moba.Backend.Service.Interlocking;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Common.Validation;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.Feedback.Base;
using Moba.Test.Helpers;
using Moba.Test.Mocks;
using Moba.Test.TestData;
using Moq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

[TestFixture]
internal static partial class FeedbackRuntimeEdgeCasesTests
{
    [Test]
    public static async Task SharedInPortOccupancy_StaysOccupiedUntilEveryContributorClears()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var sourceA = new ControllableSource("src-a", FeedbackSourceType.Occupancy);
        using var sourceB = new ControllableSource("src-b", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-a", FeedbackSourceType.Occupancy, sourceA), new SingleSourceProvider("prov-b", FeedbackSourceType.Camera, sourceB)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "SharedOccupancy",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-a",
                    Name = "Occupancy A",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "prov-a",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-b",
                    Name = "Camera B",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "prov-b",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-1", InPort = 2, AllowSharedInPort = true }]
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
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        sourceA.EmitOccupancy(2, isOccupied: true, channel: "ch-1");
        sourceB.EmitOccupancy(2, isOccupied: true, channel: "zone-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks.Values.Single().Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Releasing A while B still reports occupied must keep logical InPort 2 occupied.
        sourceA.EmitOccupancy(2, isOccupied: false, channel: "ch-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks.Values.Single().Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Releasing B too now clears the logical block.
        sourceB.EmitOccupancy(2, isOccupied: false, channel: "zone-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks.Values.Single().Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task DisconnectingOrFaultingSource_InvalidatesOnlyItsBlockOccupancy()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var camera = new ControllableSource("cam-east", FeedbackSourceType.Camera);
        using var z21Occ = new ControllableSource("z21-bus", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam", FeedbackSourceType.Camera, camera), new SingleSourceProvider("occ", FeedbackSourceType.Occupancy, z21Occ)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var blockCam = new BlockDefinition
        {
            Name = "Camera Block",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var blockZ21 = new BlockDefinition
        {
            Name = "Z21 Block",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var project = new Project
        {
            Name = "HealthInvalidation",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "cam-east", Name = "Camera", SourceType = FeedbackSourceType.Camera, ProviderKey = "cam", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z1", InPort = 1 }] },
                new FeedbackSourceDefinition { SourceInstanceId = "z21-bus", Name = "Z21", SourceType = FeedbackSourceType.Occupancy, ProviderKey = "occ", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2 }] }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [blockCam, blockZ21] }
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        camera.EmitOccupancy(1, isOccupied: false, channel: "z1");
        z21Occ.EmitOccupancy(2, isOccupied: true, channel: "2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockCam.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
            Assert.That(interlocking.Current.Blocks[blockZ21.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }

        // Camera disconnects while Z21 stays connected: camera's clear observation becomes Unknown, Z21 stays Occupied.
        camera.SetHealth(FeedbackSourceConnectionState.Disconnected, "cam.lost", "Disconnected");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockCam.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
            Assert.That(interlocking.Current.Blocks[blockZ21.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task RetiredSourceCallback_IsRejectedAfterProjectSwitch_AndSwitchPublishesMatchingProjectId()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var retiredSourceA = new ControllableSource("src-a", FeedbackSourceType.Rfid, ignoreDispose: true);
        using var sourceB = new ControllableSource("src-b", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-a", FeedbackSourceType.Rfid, retiredSourceA), new SingleSourceProvider("prov-b", FeedbackSourceType.Rfid, sourceB)]);

        var storeMap = new Dictionary<Guid, InMemoryCounterStore>();
        using var counters = new InPortCounterService(
            composer,
            settings,
            TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => storeMap.TryGetValue(id, out var s) ? s : storeMap[id] = new InMemoryCounterStore()),
            eventBus);
        using var runtime = TestRuntimes.Create(z21.Object, counters, new TestRuntimeOptions { Settings = settings, EventBus = eventBus });

        var snapshots = new List<MobaRuntimeSnapshot>();
        eventBus.Subscribe<RuntimeSnapshotChangedEvent>(e => snapshots.Add(e.Snapshot));

        var projectA = new Project
        {
            Name = "Project A",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-a", Name = "Reader A", SourceType = FeedbackSourceType.Rfid, ProviderKey = "prov-a" }]
        };
        var projectB = new Project
        {
            Name = "Project B",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-b", Name = "Reader B", SourceType = FeedbackSourceType.Rfid, ProviderKey = "prov-b" }]
        };

        await runtime.ActivateProjectAsync(projectA).ConfigureAwait(false);
        await runtime.ActivateProjectAsync(projectB).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            // No snapshot published during A -> B transition may ever pair B's sources with A's ProjectId.
            Assert.That(
                snapshots.Where(s => s.ProjectId == projectA.Id).SelectMany(s => s.FeedbackSources).Select(fs => fs.SourceInstanceId),
                Does.Not.Contain("src-b"));
            Assert.That(snapshots.Last().ProjectId, Is.EqualTo(projectB.Id));
            Assert.That(snapshots.Last().FeedbackSources.Single().SourceInstanceId, Is.EqualTo("src-b"));
        }

        // Even if the retired Project A instance retains a handler reference and fires late, Project B must ignore it.
        retiredSourceA.EmitObservation(1);
        retiredSourceA.EmitOccupancy(1, isOccupied: true);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
    }

    [Test]
    public static async Task CancelledSelectProjectAsync_PreservesActiveSourcesOfPreviousProject()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var sourceA = new ControllableSource("src-a", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-a", FeedbackSourceType.Rfid, sourceA)]);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        using var counters = new InPortCounterService(
            composer,
            settings,
            TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => id == projectAId ? new BlockingSaveStore(gate) : new InMemoryCounterStore()),
            eventBus);

        await counters.SelectProjectAsync(projectAId).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectAId,
            Name = "A",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-a", Name = "A", SourceType = FeedbackSourceType.Rfid, ProviderKey = "prov-a" }]
        }).ConfigureAwait(false);

        // Trigger a queued save on A, then start switching to B and cancel before flush finishes.
        sourceA.EmitObservation(1);
        using var cts = new CancellationTokenSource();
        var switchTask = counters.SelectProjectAsync(projectBId, cts.Token);
        await cts.CancelAsync().ConfigureAwait(false);
        gate.TrySetResult();

        await Assert.CatchAsync<OperationCanceledException>(async () => await switchTask.ConfigureAwait(false)).ConfigureAwait(false);

        // Project A's source must remain intact and still count once switching aborts.
        Assert.That(sourceA.Disposed, Is.False);
        sourceA.EmitObservation(2);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task OccupancyOutsideHostInPorts_AndAboveIntMaxValue_IsIgnoredWithoutThrowing()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 2);
        using var occSource = new ControllableSource("occ", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("occ-prov", FeedbackSourceType.Occupancy, occSource)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var stateEvents = new List<FeedbackStateChangedEvent>();
        eventBus.Subscribe<FeedbackStateChangedEvent>(stateEvents.Add);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "HostLimit",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "occ",
                    Name = "Occ",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "occ-prov",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ch3", InPort = 3 },
                        new FeedbackPortMapping { TechnicalChannel = "huge", InPort = (uint)int.MaxValue + 5u }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        occSource.EmitOccupancy(3, isOccupied: true, channel: "ch3");
        occSource.EmitOccupancy((uint)int.MaxValue + 5u, isOccupied: true, channel: "huge");
        Assert.That(stateEvents, Is.Empty);
    }

    [Test]
    public static async Task CounterEdit_SuppressesQueuedActivationBusEventInvalidatedWhileSubscriberIsBusy()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 2);
        using var rfid = new ControllableSource("rfid", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("rfid-prov", FeedbackSourceType.Rfid, rfid)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "QueueEdit",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "rfid", Name = "RFID", SourceType = FeedbackSourceType.Rfid, ProviderKey = "rfid-prov" }]
        }).ConfigureAwait(false);

        var received = new List<int>();
        eventBus.Subscribe<FeedbackReceivedEvent>(e => received.Add(e.InPort));

        var editedDuringFirstCallback = false;
        counters.Counted += (_, obs) =>
        {
            if (obs.InPort == 1 && !editedDuringFirstCallback)
            {
                editedDuringFirstCallback = true;
                // Queue a second observation for InPort 2, then overwrite InPort 2's count before publication reaches it.
                rfid.EmitObservation(2);
                counters.Set(2, 99);
            }
        };

        rfid.EmitObservation(1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(received, Is.EqualTo((int[])[1]), "Queued FeedbackReceivedEvent for InPort 2 must be suppressed after Set(2, 99).");
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(99UL));
        }
    }

    [Test]
    public static async Task ComposerAndReconcile_IsolateDuplicateChannels_ReservedIds_NullMappings_AndProviderExceptions()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var healthy = new ControllableSource("healthy", FeedbackSourceType.Rfid);
        var throwingProvider = new Mock<IFeedbackSourceProvider>();
        throwingProvider.SetupGet(p => p.ProviderKey).Returns("throwing");
        throwingProvider.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Camera);
        throwingProvider.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>())).Throws(new InvalidOperationException("USB busy"));

        var explicitZ21Config = new FeedbackSourceConfig(
            Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
            "Explicit Z21",
            FeedbackSourceType.Occupancy,
            Z21OccupancyFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "1", InPort = 4 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.Zero,
            "explicit");
        // Constructing Z21OccupancyFeedbackSource explicitly without isDefaultOneToOne=true must never fall back 1:1.
        using var explicitZ21 = new Z21OccupancyFeedbackSource(z21.Object, explicitZ21Config);
        var explicitObservations = new List<uint>();
        explicitZ21.ObservationProduced += obs => explicitObservations.Add(obs.InPort);
        RaiseZ21Received(z21, new FeedbackResult(Z21Packets.RBusFeedbackInPort5, 5));
        Assert.That(explicitObservations, Is.Empty, "Explicit Z21 adapter must ignore unmapped raw R-BUS channels even with default ID.");

        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("healthy-prov", FeedbackSourceType.Rfid, healthy), throwingProvider.Object]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "FaultIsolation",
            FeedbackSources =
            [
                null!,
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "dup-channel",
                    Name = "Dup Channel",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "healthy-prov",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 2 },
                        new FeedbackPortMapping { TechnicalChannel = "ant-1", InPort = 3 }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
                    Name = "Reserved Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "null-mapping",
                    Name = "Null Mapping",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "healthy-prov",
                    PortMappings = [null!]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "broken-create",
                    Name = "Broken Create",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "throwing"
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy",
                    Name = "Healthy Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "healthy-prov",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-9", InPort = 1 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var statuses = counters.GetSourceStatuses().ToDictionary(s => s.SourceInstanceId);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(statuses["dup-channel"].ErrorCode, Is.EqualTo("feedback.duplicate_technical_channel"));
            Assert.That(statuses[Z21OccupancyFeedbackSource.DefaultSourceInstanceId].ErrorCode, Is.EqualTo("feedback.reserved_source_instance_id"));
            Assert.That(statuses["null-mapping"].ErrorCode, Is.EqualTo("feedback.invalid_port_mapping"));
            Assert.That(statuses["broken-create"].ErrorCode, Is.EqualTo("feedback.provider_create_failed"));
            Assert.That(statuses["healthy"].State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
        }

        // Healthy source still works despite all four sibling faults.
        healthy.EmitObservation(1);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task Z21RBusDispatch_PreservesPipelineFifoOrderBehindQueuedTurnoutEvent()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        using var counters = TestRuntimes.Counters(z21, CreateSettings(countOfFeedbackPoints: 8), eventBus: eventBus);

        using var releaseTurnout = new ManualResetEventSlim();
        var turnoutStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventOrder = new List<string>();
        eventBus.Subscribe<TurnoutInfoChangedEvent>(_ =>
        {
            eventOrder.Add("Turnout");
            turnoutStarted.TrySetResult();
            releaseTurnout.Wait(TimeSpan.FromSeconds(5));
        });
        eventBus.Subscribe<FeedbackReceivedEvent>(_ => eventOrder.Add("Feedback"));

        udp.RaiseReceived([0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x02, 0x45]);
        await turnoutStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // R-BUS arriving behind the blocked turnout consumer must not overtake it on the EventBus,
        // while the counter and host arrival timestamp are captured immediately at packet receipt.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));
            Assert.That(eventOrder, Is.EqualTo((string[])["Turnout"]));
        }

        releaseTurnout.Set();
        await z21.DisposeAsync().ConfigureAwait(false);

        Assert.That(eventOrder, Is.EqualTo((string[])["Turnout", "Feedback"]));
    }

    [Test]
    public static async Task SharedOccupancy_BecomesUnknownWhenOccupiedSensorFaults_EvenIfSiblingIsClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var occClear = new ControllableSource("occ-clear", FeedbackSourceType.Occupancy);
        using var camOccupied = new ControllableSource("cam-occ", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("p1", FeedbackSourceType.Occupancy, occClear), new SingleSourceProvider("p2", FeedbackSourceType.Camera, camOccupied)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "SharedFailSafe",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var project = new Project
        {
            Name = "SharedFailSafeProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "occ-clear", Name = "Occ", SourceType = FeedbackSourceType.Occupancy, ProviderKey = "p1", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 2, AllowSharedInPort = true }] },
                new FeedbackSourceDefinition { SourceInstanceId = "cam-occ", Name = "Cam", SourceType = FeedbackSourceType.Camera, ProviderKey = "p2", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone2", InPort = 2, AllowSharedInPort = true }] }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        occClear.EmitOccupancy(2, isOccupied: false, channel: "zone1");
        camOccupied.EmitOccupancy(2, isOccupied: true, channel: "zone2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Camera drops out while occupied: configured sensor unavailable must yield Unknown, NEVER Free.
        camOccupied.SetHealth(FeedbackSourceConnectionState.Faulted, "cam.lost", "Disconnected");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task TwoExplicitZ21Sources_OnSameRawChannel_UpdateBothLogicalBlocks_AndSeedOnRemap()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var blockA = new BlockDefinition { Name = "B2", FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied }] };
        var blockB = new BlockDefinition { Name = "B3", FeedbackInputs = [new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Occupied }] };
        var project = new Project
        {
            Name = "DualMappedZ21",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "z21-a", Name = "Z21 A", SourceType = FeedbackSourceType.Occupancy, ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName, PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2 }] },
                new FeedbackSourceDefinition { SourceInstanceId = "z21-b", Name = "Z21 B", SourceType = FeedbackSourceType.Occupancy, ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName, PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 3 }] }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [blockA, blockB] }
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() =>
            interlocking.Current.Blocks[blockA.Id].Occupancy == BlockOccupancy.Occupied
            && interlocking.Current.Blocks[blockB.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockA.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(interlocking.Current.Blocks[blockB.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }

        // Remapping z21-a from channel 5 -> InPort 4 while Z21 raw channel 5 is already active seeds InPort 4 without incrementing counts.
        var blockC = new BlockDefinition { Name = "B4", FeedbackInputs = [new BlockFeedbackInput { InPort = 4, Role = BlockFeedbackRole.Occupied }] };
        project.FeedbackSources[0].PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 4 }];
        project.Interlocking.Blocks.Add(blockC);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockC.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        await z21.DisposeAsync().ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 4).Count, Is.Zero, "Seeding occupancy on remap must not count as a new pass.");
            Assert.That(interlocking.Current.Blocks[blockC.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task ShrinkingFeedbackPoints_InvalidatesRemovedPortInInterlocking()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "B4",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 4, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 4, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var project = new Project
        {
            Name = "ShrinkPoints",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "cam", Name = "Cam", SourceType = FeedbackSourceType.Camera, ProviderKey = "cam-p", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z4", InPort = 4 }] }],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        cam.EmitOccupancy(4, isOccupied: false, channel: "z4");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));

        settings.Counter.CountOfFeedbackPoints = 2;
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task FailedStoreLoad_StillPublishesRawFeedback_WhileBufferedRetiredSourceIsDropped()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var sourceA = new ControllableSource("src-a", FeedbackSourceType.Rfid, ignoreDispose: true);
        using var sourceB = new ControllableSource("src-b", FeedbackSourceType.Rfid);
        var loadGate = new TaskCompletionSource<IReadOnlyDictionary<uint, ulong>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Mock<IInPortCounterStore>();
        store.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>())).Returns(loadGate.Task);

        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("pa", FeedbackSourceType.Rfid, sourceA), new SingleSourceProvider("pb", FeedbackSourceType.Rfid, sourceB)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(store.Object), eventBus);

        var rawEvents = new List<int>();
        var countedCount = 0;
        eventBus.Subscribe<FeedbackReceivedEvent>(e => rawEvents.Add(e.InPort));
        counters.Counted += (_, _) => countedCount++;

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "BeforeSwitch",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-a", Name = "A", SourceType = FeedbackSourceType.Rfid, ProviderKey = "pa" }]
        }).ConfigureAwait(false);

        var initTask = counters.TryInitializeAsync();
        // Buffer observation on A while store is still loading, then replace A with B before load completes.
        sourceA.EmitObservation(1);
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "AfterSwitch",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-b", Name = "B", SourceType = FeedbackSourceType.Rfid, ProviderKey = "pb" }]
        }).ConfigureAwait(false);

        loadGate.SetResult(new Dictionary<uint, ulong> { [1] = 0 });
        await initTask.ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero, "Buffered observation from retired sourceA must be discarded.");
            Assert.That(rawEvents, Is.Empty);
        }

        // Now verify failed store keeps raw FeedbackReceivedEvent flowing without counting.
        var failingStore = new Mock<IInPortCounterStore>();
        failingStore.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidDataException("corrupt"));
        using var brokenSource = new ControllableSource("src-broken", FeedbackSourceType.Rfid);
        var brokenComposer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("p-broken", FeedbackSourceType.Rfid, brokenSource)]);
        using var brokenCounters = new InPortCounterService(
            brokenComposer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(failingStore.Object), eventBus);
        brokenCounters.Counted += (_, _) => countedCount++;
        await brokenCounters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "BrokenStore",
            FeedbackSources = [new FeedbackSourceDefinition { SourceInstanceId = "src-broken", Name = "Broken", SourceType = FeedbackSourceType.Rfid, ProviderKey = "p-broken" }]
        }).ConfigureAwait(false);
        Assert.That(await brokenCounters.TryInitializeAsync().ConfigureAwait(false), Is.False);

        brokenSource.EmitObservation(2);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rawEvents, Is.EqualTo((int[])[2]), "Raw whistle/highlighter activations must keep flowing when store load failed.");
            Assert.That(countedCount, Is.Zero);
            Assert.That(brokenCounters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task StationaryReconnectSnapshot_AndCaseInsensitiveChannel_AndResetPreservingOccupancy_AndDuplicateReservedIds()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[camProvider]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "CamBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var project = new Project
        {
            Name = "CamAndValidation",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
                    Name = "DupReserved1",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
                    Name = "DupReserved2",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        };

        // Reconciling twice with duplicate reserved IDs must succeed with unique placeholder keys.
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        Assert.That(counters.GetSourceStatuses(), Has.Count.EqualTo(2));

        // Validate null FeedbackSources rejection.
        Assert.Throws<ArgumentNullException>(() => project.FeedbackSources = null!);

        // Switch to camera source and verify stationary reconnect occupancy restoration + case-insensitive channel clear.
        var cameraDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam-1",
            Name = "Camera 1",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }]
        };
        using var cam = (SimulatedCameraFeedbackSource)camProvider.Create(new FeedbackSourceConfig(
            "cam-1", "Camera 1", FeedbackSourceType.Camera, SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(), TimeSpan.Zero, "fp"));
        var singleComposer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider(SimulatedCameraFeedbackSource.ProviderKeyName, FeedbackSourceType.Camera, cam)]);
        using var camCounters = new InPortCounterService(
            singleComposer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        await camCounters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CamSingle",
            FeedbackSources = [cameraDef],
            Interlocking = project.Interlocking
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        cam.SubmitDetection("Zone1", (string[])["ICE 1"], sequence: 1);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Disconnect invalidates occupancy, reconnect with stationary snapshot restores Occupied without recounting.
        cam.SetHealth(FeedbackSourceConnectionState.Disconnected, "lost", "Disconnected");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        cam.SetHealth(FeedbackSourceConnectionState.Connected);
        cam.SubmitDetection("Zone1", (string[])["ICE 1"], sequence: 2, isReconnectSnapshot: true);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(camCounters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }

        // Case-insensitive departure ("zone1" vs "Zone1") + concurrent ResetAll still clears interlocking to Free.
        camCounters.Counted += (_, _) => camCounters.ResetAll();
        cam.SubmitDetection("zone1", Array.Empty<string>(), sequence: 3, isPresent: false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task SharedOccupancy_DelayedZ21ClearBehindTurnout_DoesNotClobberSynchronousCameraOccupied()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var cam = new ControllableSource("cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "SharedOrder",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var project = new Project
        {
            Name = "SharedOrderProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-shared",
                    Name = "Z21 Shared",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam",
                    Name = "Cam Shared",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-2", InPort = 2, AllowSharedInPort = true }]
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(project.Interlocking).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        cam.EmitOccupancy(2, isOccupied: false, channel: "zone-2");
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using var releaseTurnout = new ManualResetEventSlim();
        var turnoutStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<TurnoutInfoChangedEvent>(_ =>
        {
            turnoutStarted.TrySetResult();
            releaseTurnout.Wait(TimeSpan.FromSeconds(5));
        });

        // Hold the Z21 event pipeline behind a slow turnout message, then send Z21 all-clear.
        udp.RaiseReceived([0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x02, 0x45]);
        await turnoutStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);

        // Before Z21's queued Clear dispatches, camera synchronously marks the shared port Occupied.
        cam.EmitOccupancy(2, isOccupied: true, channel: "zone-2");
        releaseTurnout.Set();

        await z21.DisposeAsync().ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
    }

    [Test]
    public static async Task ReconcileSharedPort_AddingSensorOrReplacingSameSourceId_InvalidatesAlreadyClearPort()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var occA1 = new ControllableSource("occ-a", FeedbackSourceType.Occupancy);
        using var occA2 = new ControllableSource("occ-a", FeedbackSourceType.Occupancy);
        using var camB = new ControllableSource("cam-b", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("prov-a1", FeedbackSourceType.Occupancy, occA1),
                new SingleSourceProvider("prov-a2", FeedbackSourceType.Occupancy, occA2),
                new SingleSourceProvider("prov-b", FeedbackSourceType.Camera, camB)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "ReconcileBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        var sourceDefA1 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "occ-a",
            Name = "Occ A",
            SourceType = FeedbackSourceType.Occupancy,
            ProviderKey = "prov-a1",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 2, AllowSharedInPort = true }]
        };
        var sourceDefB = new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam-b",
            Name = "Cam B",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = "prov-b",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-2", InPort = 2, AllowSharedInPort = true }]
        };

        var project = new Project { Name = "ReconcileProject", FeedbackSources = [sourceDefA1] };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        occA1.EmitOccupancy(2, isOccupied: false, channel: "ch-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));

        // Adding an unreported second sensor on the already-clear port must fail-safe to Unknown.
        project.FeedbackSources = [sourceDefA1, sourceDefB];
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        camB.EmitOccupancy(2, isOccupied: false, channel: "zone-2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));

        // Replacing occ-a under the same SourceInstanceId with a new config must also invalidate until the replacement reports.
        var sourceDefA2 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "occ-a",
            Name = "Occ A Replaced",
            SourceType = FeedbackSourceType.Occupancy,
            ProviderKey = "prov-a2",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-2", InPort = 2, AllowSharedInPort = true }]
        };
        project.FeedbackSources = [sourceDefA2, sourceDefB];
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        occA2.EmitOccupancy(2, isOccupied: false, channel: "ch-2");
        camB.EmitOccupancy(2, isOccupied: false, channel: "zone-2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));

        // Switching to another Project.Id must also invalidate previously observed ports fail-safely.
        await counters.ConfigureProjectSourcesAsync(new Project { Name = "DifferentProject" }).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task SimulatedCamera_ReportDepartureWhileDisconnected_IsIgnoredAndBlockStaysUnknown()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)camProvider.Create(new FeedbackSourceConfig(
            "cam-depart", "Camera Depart", FeedbackSourceType.Camera, SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(), TimeSpan.Zero, "fp-depart"));
        var composer = new FeedbackSourceComposer(
            z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider(SimulatedCameraFeedbackSource.ProviderKeyName, FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "CamDepartBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CamDepart",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-depart",
                    Name = "Camera Depart",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        cam.SubmitDetection("Zone1", (string[])["ICE 4"], sequence: 1);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        cam.SetHealth(FeedbackSourceConnectionState.Disconnected, "cam.lost", "Disconnected");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        cam.ReportDeparture("Zone1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task Z21Reconnect_WithStationaryRBusTrain_RestoresOccupancyWithoutRecounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var counters = TestRuntimes.Counters(z21, settings, eventBus: eventBus);

        var block = new BlockDefinition
        {
            Name = "StationaryRBus",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await WaitUntilAsync(() => z21.IsConnected).ConfigureAwait(false);

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));

        await z21.DisconnectAsync().ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await WaitUntilAsync(() => z21.IsConnected).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task TwoSharedRBusChannels_OneStartsClearOnGroupSnapshot_ReleasingOtherClearsBlock()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "SharedRBus",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedRBusProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-shared-a",
                    Name = "Z21 Shared 5",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-shared-b",
                    Name = "Z21 Shared 6",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2, AllowSharedInPort = true }]
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        // Initial group report has InPort 5 occupied and InPort 6 clear.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        // Releasing InPort 5 alone (without cycling InPort 6) must clear the shared block to Free.
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task MobaRuntimeService_ActivateProject_OnConnectedZ21_SeedsInitialAndRetainedRBusOccupancy()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var counters = TestRuntimes.Counters(z21, settings, eventBus: eventBus);
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        using var runtime = TestRuntimes.Create(
            z21,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, InterlockingRuntime = interlocking });

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(group => group.ActivePorts.Contains(5))).ConfigureAwait(false);
        await WaitUntilAsync(() => counters.GetSnapshot().Single(c => c.InPort == 5).Count == 1UL).ConfigureAwait(false);

        var block1 = new BlockDefinition { Name = "B1", FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied }] };
        await runtime.ActivateProjectAsync(new Project
        {
            Name = "First",
            Interlocking = new InterlockingDefinition { Blocks = [block1] }
        }).ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block1.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        // Re-activating another project retaining the default Z21 source must also seed its interlocking block without recounting.
        var block2 = new BlockDefinition { Name = "B2", FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied }] };
        await runtime.ActivateProjectAsync(new Project
        {
            Name = "Second",
            Interlocking = new InterlockingDefinition { Blocks = [block2] }
        }).ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[block2.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task Z21ConnectionLost_InvalidatesOnlyOccupancyBlocks_PreservingCameraBlocks()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var camera = new ControllableSource("cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, camera)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var camBlock = new BlockDefinition { Name = "Cam", FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied }] };
        var z21Block = new BlockDefinition { Name = "Z21", FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied }] };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [camBlock, z21Block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "MixedLoss",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "cam", Name = "Cam", SourceType = FeedbackSourceType.Camera, ProviderKey = "cam-p", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z1", InPort = 1 }] },
                new FeedbackSourceDefinition { SourceInstanceId = "z21", Name = "Z21", SourceType = FeedbackSourceType.Occupancy, ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName, PortMappings = [new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2 }] }
            ]
        }).ConfigureAwait(false);

        camera.EmitOccupancy(1, isOccupied: true, channel: "z1");
        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x02], 2));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        eventBus.Publish(new Z21ConnectionLostEvent());
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[camBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(interlocking.Current.Blocks[z21Block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
        }
    }

    [Test]
    public static async Task SimulatedCamera_CaseInsensitivePassSignature_DeduplicatesWithinCooldownAndReconnect()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)camProvider.Create(new FeedbackSourceConfig(
            "cam-case", "Cam Case", FeedbackSourceType.Camera, SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(), TimeSpan.FromSeconds(5), "fp-case"));
        var composer = new FeedbackSourceComposer(
            z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider(SimulatedCameraFeedbackSource.ProviderKeyName, FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "CaseBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CaseProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-case",
                    Name = "Cam Case",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        cam.SubmitDetection("Zone1", (string[])["TAG-4711"], sequence: 1);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        cam.SubmitDetection("Zone1", (string[])["tag-4711"], sequence: 2);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));

        cam.SetHealth(FeedbackSourceConnectionState.Disconnected, "lost", "Lost");
        cam.SetHealth(FeedbackSourceConnectionState.Connected);
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        cam.SubmitDetection("Zone1", (string[])["tag-4711"], sequence: 3, isReconnectSnapshot: true);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task SharedRBusReport_TrainMovesFromLowerToHigherChannel_NeverDipsToFree()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var states = new List<bool>();
        eventBus.Subscribe<FeedbackStateChangedEvent>(e =>
        {
            if (e.InPort == 2 && !e.IsInvalidated)
            {
                states.Add(e.IsActive);
            }
        });

        var block = new BlockDefinition
        {
            Name = "SharedRBusMove",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedMoveProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-move",
                    Name = "Z21 Move",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2, AllowSharedInPort = true },
                        new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2, AllowSharedInPort = true }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        // Channel 1 occupied (bit 0).
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        // Train moves from channel 1 -> channel 2 in a single report (bit 0 clear, bit 1 set).
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await z21.DisposeAsync().ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(states, Is.Not.Empty);
            Assert.That(states, Has.All.True, "Moving occupancy across shared R-BUS channels in one report must never dip to False.");
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task Z21Reconnect_OnlySeedsRefreshedGroup_LeavesUnrefreshedGroupUntouched()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await WaitUntilAsync(() => z21.IsConnected).ConfigureAwait(false);

        // Receive both Group 0 (InPort 5) and Group 1 (InPort 81) on first connection.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        Assert.That(z21.GetReportedRBusGroups().Select(g => g.GroupNumber), Is.EqualTo((int[])[0, 1]));

        await z21.DisconnectAsync().ConfigureAwait(false);
        Assert.That(z21.GetReportedRBusGroups(), Is.Empty);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await WaitUntilAsync(() => z21.IsConnected).ConfigureAwait(false);

        // After reconnect, only Group 0 reports; Group 1 must NOT appear for seeding until it refreshes on this connection.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        Assert.That(z21.GetReportedRBusGroups().Select(g => g.GroupNumber), Is.EqualTo((int[])[0]));
    }

    [Test]
    public static async Task MobileProjectSwitch_DropsDelayedQueuedOccupancyFromPreviousProject()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var camB = new ControllableSource("cam-b", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, camB)]);
        using var counters = new InPortCounterService(
            composer,
            settings,
            TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(_ => new InMemoryCounterStore()),
            eventBus);

        var projectA = new Project { Name = "ProjA" };
        var projectB = new Project
        {
            Name = "ProjB",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-b",
                    Name = "Cam B",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-5", InPort = 5 }]
                }
            ]
        };
        var blockB = new BlockDefinition
        {
            Name = "B5",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };

        await counters.SelectProjectAsync(projectA.Id).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);

        using var releaseTurnout = new ManualResetEventSlim();
        var turnoutStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<TurnoutInfoChangedEvent>(_ =>
        {
            turnoutStarted.TrySetResult();
            releaseTurnout.Wait(TimeSpan.FromSeconds(5));
        });

        udp.RaiseReceived([0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x02, 0x45]);
        await turnoutStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Enqueue R-BUS occupancy during Project A while Z21 pipeline is paused behind turnout.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        await counters.SelectProjectAsync(projectB.Id).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(projectB).ConfigureAwait(false);
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [blockB] }).ConfigureAwait(false);

        releaseTurnout.Set();
        await z21.DisposeAsync().ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[blockB.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task FailedOccupancyDetector_OnSharedPort_PreventsHealthyCameraFromMarkingBlockFree()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam-healthy", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam),
                new FailingCreateProvider("broken-occ-p", FeedbackSourceType.Occupancy)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "PartialFailureBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "PartialFailProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "occ-broken",
                    Name = "Broken Occ",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "broken-occ-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-healthy",
                    Name = "Healthy Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-2", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        cam.EmitObservation(2);
        cam.EmitOccupancy(2, isOccupied: false, channel: "zone-2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
        }
    }

    [Test]
    public static async Task RBusNonCanonicalChannel_ZeroPadded01_MatchesLiveEdgeAndDetectsDuplicate()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "ZeroPaddedBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ZeroPaddedProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-padded",
                    Name = "Z21 Padded",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "01", InPort = 2, AllowSharedInPort = true },
                        new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2, AllowSharedInPort = true }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        // Mapping "01" and "1" on the same Z21 source must be diagnosed as a duplicate channel.
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DupPaddedProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-dup",
                    Name = "Z21 Dup",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "01", InPort = 2 },
                        new FeedbackPortMapping { TechnicalChannel = "1", InPort = 3 }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        Assert.That(counters.GetSourceStatuses().Single().ErrorCode, Is.EqualTo("feedback.duplicate_technical_channel"));
    }

    [Test]
    public static async Task SimulatedCamera_ConcurrentSubmissions_DrainInAcceptedSequenceOrder()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var provider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "cam-seq", "Cam Seq", FeedbackSourceType.Camera, SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(), TimeSpan.Zero, "fp-seq"));

        var observationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseObservation = new ManualResetEventSlim();
        var recordedOccupancy = new List<bool>();

        cam.ObservationProduced += _ =>
        {
            observationStarted.TrySetResult();
            releaseObservation.Wait(TimeSpan.FromSeconds(5));
        };
        cam.OccupancyChanged += e => recordedOccupancy.Add(e.IsOccupied);

        var submitTask = Task.Run(() => cam.SubmitDetection("Zone1", (string[])["ICE 1"], sequence: 1));
        await observationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Concurrent newer departure accepted while sequence 1 is paused mid-observation must still publish AFTER sequence 1.
        cam.ReportDeparture("Zone1");
        releaseObservation.Set();
        await submitTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(recordedOccupancy, Is.EqualTo((bool[])[true, false]));
    }

    [Test]
    public static async Task Z21ConnectionLost_PreservesIndependentNonZ21OccupancySource()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var independentOcc = new ControllableSource("indep-occ", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("indep-p", FeedbackSourceType.Occupancy, independentOcc)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var blockZ21 = new BlockDefinition { Name = "Z21Block", FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied }] };
        var blockIndep = new BlockDefinition { Name = "IndepBlock", FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied }] };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "IndependentOccProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-a",
                    Name = "Z21 A",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "indep-occ",
                    Name = "CAN Occupancy",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "indep-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "can-2", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [blockZ21, blockIndep] }).ConfigureAwait(false);

        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x01], 1));
        independentOcc.EmitOccupancy(2, isOccupied: true, channel: "can-2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        eventBus.Publish(new Z21ConnectionLostEvent());
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockZ21.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
            Assert.That(interlocking.Current.Blocks[blockIndep.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task OmittedTechnicalChannel_UnambiguousResolvesToConfiguredChannel_AndAmbiguousIsRejected()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var singleMap = new ControllableSource("single-map", FeedbackSourceType.Camera);
        using var multiMap = new ControllableSource("multi-map", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("p-single", FeedbackSourceType.Camera, singleMap),
                new SingleSourceProvider("p-multi", FeedbackSourceType.Camera, multiMap)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var singleBlock = new BlockDefinition
        {
            Name = "SingleOmitted",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var multiBlock = new BlockDefinition
        {
            Name = "MultiOmitted",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "OmittedChannelProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "single-map",
                    Name = "Single Map",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "p-single",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-single", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "multi-map",
                    Name = "Multi Map",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "p-multi",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "zone-a", InPort = 3, AllowSharedInPort = true },
                        new FeedbackPortMapping { TechnicalChannel = "zone-b", InPort = 3, AllowSharedInPort = true }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [singleBlock, multiBlock] }).ConfigureAwait(false);

        // Unambiguous omission matches configured channel "zone-single" cleanly through Occupied -> Free.
        singleMap.EmitOccupancy(2, isOccupied: true, channel: null);
        singleMap.EmitOccupancy(2, isOccupied: false, channel: null);

        // Ambiguous omission (two channels configured on InPort 3) must be rejected.
        multiMap.EmitOccupancy(3, isOccupied: true, channel: null);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[singleBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
            Assert.That(interlocking.Current.Blocks[multiBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
        }
    }

    [Test]
    public static async Task ThrowingProviderDuringReconcile_StillDrainsQueuedEvents()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var throwingSource = new ControllableSource("throw-dispose", FeedbackSourceType.Camera, throwOnDispose: true);
        using var healthyCam = new ControllableSource("healthy-cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("p-throw", FeedbackSourceType.Camera, throwingSource),
                new SingleSourceProvider("p-healthy", FeedbackSourceType.Camera, healthyCam)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var sharedBlock = new BlockDefinition
        {
            Name = "ReconcileThrow",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [sharedBlock] }).ConfigureAwait(false);

        var project = new Project
        {
            Name = "ThrowReconcile",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "throw-dispose",
                    Name = "Throw Dispose",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "p-throw",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "t1", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy-cam",
                    Name = "Healthy Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "p-healthy",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "h1", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        throwingSource.EmitOccupancy(2, isOccupied: true, channel: "t1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[sharedBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Removing throwingSource invokes Dispose() which throws while queued invalidation is pending.
        project.FeedbackSources = [project.FeedbackSources[1]];
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[sharedBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // Healthy source must keep counting and delivering occupancy after provider Dispose threw.
        healthyCam.EmitObservation(2);
        healthyCam.EmitOccupancy(2, isOccupied: false, channel: "h1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
            Assert.That(interlocking.Current.Blocks[sharedBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
        }
    }

    [Test]
    public static async Task ResizeFeedbackPoints_ShrinkAndGrow_PreservesConfiguredSharedContributors()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam", FeedbackSourceType.Camera);
        using var occ = new ControllableSource("occ", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam),
                new SingleSourceProvider("occ-p", FeedbackSourceType.Occupancy, occ)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "ResizedBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 4, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 4, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ResizeShared",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "cam", Name = "Cam", SourceType = FeedbackSourceType.Camera, ProviderKey = "cam-p", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z4", InPort = 4, AllowSharedInPort = true }] },
                new FeedbackSourceDefinition { SourceInstanceId = "occ", Name = "Occ", SourceType = FeedbackSourceType.Occupancy, ProviderKey = "occ-p", PortMappings = [new FeedbackPortMapping { TechnicalChannel = "o4", InPort = 4, AllowSharedInPort = true }] }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 2;
        settings.Counter.CountOfFeedbackPoints = 4;

        // Only cam clears on restored port 4: occ is still configured and silent, so block must remain Unknown.
        cam.EmitOccupancy(4, isOccupied: false, channel: "z4");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        occ.EmitOccupancy(4, isOccupied: false, channel: "o4");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task Interlocking_RejectsDelayedOccupancyEventFromPreviousMobileProject()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var blockB = new BlockDefinition
        {
            Name = "B2",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [blockB] }, projectBId).ConfigureAwait(false);

        // Stale event from Project A delivered after Project B activated must be ignored.
        eventBus.Publish(new FeedbackStateChangedEvent(2, IsActive: false, Guid.NewGuid(), SourceType: FeedbackSourceType.Camera, IsZ21Backed: false, ProjectId: projectAId));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[blockB.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        eventBus.Publish(new FeedbackStateChangedEvent(2, IsActive: false, Guid.NewGuid(), SourceType: FeedbackSourceType.Camera, IsZ21Backed: false, ProjectId: projectBId));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[blockB.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task RemappedFaultedSource_RefreshesConfiguredOccupancyContributors()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block3 = new BlockDefinition
        {
            Name = "RemapFaultBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var faultedDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "faulted-occ",
            Name = "Missing Occ",
            SourceType = FeedbackSourceType.Occupancy,
            ProviderKey = "nonexistent-provider",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 2, AllowSharedInPort = true }]
        };
        var camDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam",
            Name = "Cam",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = "cam-p",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z3", InPort = 3, AllowSharedInPort = true }]
        };

        var project = new Project { Name = "RemapFault", FeedbackSources = [faultedDef, camDef] };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        // Move faulted source from InPort 2 -> InPort 3 (same provider error): InPort 3 must now require its clear confirmation.
        faultedDef.PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 3, AllowSharedInPort = true }];
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block3] }).ConfigureAwait(false);

        cam.EmitOccupancy(3, isOccupied: false, channel: "z3");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block3.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task SimulatedCamera_FaultDuringQueuedObservation_DoesNotRestoreOccupancyFromPreFaultClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)camProvider.Create(new FeedbackSourceConfig(
            "cam-fault-race", "Cam Fault Race", FeedbackSourceType.Camera, SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(), TimeSpan.Zero, "fp-race"));
        var composer = new FeedbackSourceComposer(
            z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider(SimulatedCameraFeedbackSource.ProviderKeyName, FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "FaultRaceBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "FaultRace",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-fault-race",
                    Name = "Cam Fault Race",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Zone1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        var observationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseObservation = new ManualResetEventSlim();
        cam.ObservationProduced += _ =>
        {
            observationStarted.TrySetResult();
            releaseObservation.Wait(TimeSpan.FromSeconds(5));
        };

        var submitTask = Task.Run(() => cam.SubmitDetection("Zone1", (string[])["BR 101"], sequence: 1));
        await observationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Enqueue a departure clear frame, then immediately fault the camera before the drain delivers it.
        cam.ReportDeparture("Zone1");
        cam.SetHealth(FeedbackSourceConnectionState.Faulted, "cam.lost", "Hardware fault");
        releaseObservation.Set();
        await submitTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task SelectProjectAsync_ContinuesLoadingNextProject_WhenPreviousProviderDisposeThrows()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var throwingSource = new ControllableSource("throw-switch", FeedbackSourceType.Rfid, throwOnDispose: true);
        var stores = new Dictionary<Guid, InMemoryCounterStore>();
        var projectA = new Project
        {
            Name = "A",
            FeedbackSources =
            [
                new FeedbackSourceDefinition { SourceInstanceId = "throw-switch", Name = "Throw", SourceType = FeedbackSourceType.Rfid, ProviderKey = "p-throw" }
            ]
        };
        var projectB = new Project { Name = "B" };
        var storeA = new InMemoryCounterStore();
        var storeB = new InMemoryCounterStore();
        await storeB.SaveAsync(new Dictionary<uint, ulong> { [1] = 42 }).ConfigureAwait(false);
        stores[projectA.Id] = storeA;
        stores[projectB.Id] = storeB;

        var composer = new FeedbackSourceComposer(
            z21.Object, settings, (IFeedbackSourceProvider[])[new SingleSourceProvider("p-throw", FeedbackSourceType.Rfid, throwingSource)]);
        using var counters = new InPortCounterService(
            composer,
            settings,
            TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => stores[id]),
            eventBus);

        await counters.SelectProjectAsync(projectA.Id).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);

        await counters.SelectProjectAsync(projectB.Id).ConfigureAwait(false);

        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(42UL));
    }

    [Test]
    public static void JsonOptionsDefault_DeserializesStringAndIntegerFeedbackSourceTypes()
    {
        var locoId = Guid.NewGuid();
        var json = $$"""
        {
          "name": "Schema Compat Solution",
          "schemaVersion": {{Solution.CurrentSchemaVersion}},
          "projects": [
            {
              "id": "{{Guid.NewGuid()}}",
              "name": "Schema Compat",
              "feedbackSources": [
                {
                  "id": "{{Guid.NewGuid()}}",
                  "sourceInstanceId": "cam-1",
                  "name": "Camera 1",
                  "sourceType": "Camera",
                  "providerKey": "sim-camera",
                  "isEnabled": true,
                  "coalescingWindowMilliseconds": 500,
                  "portMappings": [{ "technicalChannel": "Z1", "inPort": 1, "allowSharedInPort": true }]
                },
                {
                  "id": "{{Guid.NewGuid()}}",
                  "sourceInstanceId": "z21-1",
                  "name": "Z21 1",
                  "sourceType": 0,
                  "providerKey": "z21-rbus",
                  "isEnabled": true,
                  "coalescingWindowMilliseconds": 0,
                  "portMappings": [{ "technicalChannel": "2", "inPort": 2, "allowSharedInPort": false }]
                }
              ],
              "feedbackVehicleBindings": [
                { "id": "{{Guid.NewGuid()}}", "rawIdentifier": "TAG-1", "locomotiveId": "{{locoId}}", "sourceType": "Rfid" }
              ],
              "journeys": [
                {
                  "id": "{{Guid.NewGuid()}}",
                  "name": "Loop",
                  "eventPlan": {
                    "events": [
                      { "id": "{{Guid.NewGuid()}}", "inPort": 1, "count": 1, "enabled": true, "requiredSourceType": "Camera", "requiredLocomotiveId": "{{locoId}}" }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;

        var validation = JsonValidationService.Validate(json, Solution.CurrentSchemaVersion);
        var solution = JsonSerializer.Deserialize<Solution>(json, JsonOptions.Default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(validation.IsValid, Is.True, validation.ErrorMessage ?? string.Empty);
            Assert.That(solution, Is.Not.Null);
            Assert.That(solution!.Projects[0].FeedbackSources[0].SourceType, Is.EqualTo(FeedbackSourceType.Camera));
            Assert.That(solution.Projects[0].FeedbackSources[1].SourceType, Is.EqualTo(FeedbackSourceType.Occupancy));
            Assert.That(solution.Projects[0].FeedbackVehicleBindings[0].SourceType, Is.EqualTo(FeedbackSourceType.Rfid));
            Assert.That(solution.Projects[0].Journeys[0].EventPlan!.Events[0].RequiredSourceType, Is.EqualTo(FeedbackSourceType.Camera));
        }
    }

    [TestCase("zone-1", TestName = "{m}(non_numeric)")]
    [TestCase("0", TestName = "{m}(zero)")]
    [TestCase("161", TestName = "{m}(above_rbus_max)")]
    public static async Task Composer_InvalidZ21RBusChannel_ProducesFaultedStatus(string invalidChannel)
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "InvalidZ21Runtime",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-bad",
                    Name = "Bad Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = invalidChannel, InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var status = counters.GetSourceStatuses().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(status.ErrorCode, Is.EqualTo("feedback.invalid_technical_channel"));
        }
    }

    [Test]
    public static async Task FaultedSourceWithNullAndValidSharedMapping_KeepsHealthySiblingBlockUnknownOnClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var healthyCam = new ControllableSource("healthy-cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, healthyCam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "MixedFaultBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "NullAndValidMappingProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy-cam",
                    Name = "Healthy Camera",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-1", InPort = 1, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "faulted-occ",
                    Name = "Faulted Occupancy",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1, AllowSharedInPort = true },
                        null!
                    ]
                }
            ]
        }).ConfigureAwait(false);

        healthyCam.EmitOccupancy(1, isOccupied: true, channel: "zone-1");
        healthyCam.EmitOccupancy(1, isOccupied: false, channel: "zone-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
            Assert.That(counters.GetSourceStatuses().Single(s => s.SourceInstanceId == "faulted-occ").ErrorCode, Is.EqualTo("feedback.invalid_port_mapping"));
        }
    }

    [Test]
    public static async Task RetiredZ21Source_DropsQueuedBusDispatch_AfterDisable()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DisableWhilePublishing",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-a",
                    Name = "Z21 A",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var receivedEvents = new List<FeedbackReceivedEvent>();
        eventBus.Subscribe<FeedbackReceivedEvent>(receivedEvents.Add);

        var pipelinePaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releasePipeline = new ManualResetEventSlim();
        Assert.That(z21.TryEnqueueRBusDispatch(() =>
        {
            pipelinePaused.TrySetResult();
            releasePipeline.Wait(TimeSpan.FromSeconds(5));
        }), Is.True);
        await pipelinePaused.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(group => group.ActivePorts.Contains(5))).ConfigureAwait(false);

        // Retire the active Z21 source while its FeedbackReceivedEvent is waiting behind the pipeline barrier.
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DisableWhilePublishing",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "other-rfid",
                    Name = "Other",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    IsEnabled = false
                }
            ]
        }).ConfigureAwait(false);

        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        releasePipeline.Set();
        Assert.That(z21.TryEnqueueRBusDispatch(() => drained.TrySetResult()), Is.True);
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(receivedEvents, Is.Empty);
    }

    [Test]
    public static async Task DirectSource_RetiredDuringCountedCallback_DropsQueuedClearAndNeverReportsFree()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var rfidTrigger = new ControllableSource("rfid-trigger", FeedbackSourceType.Rfid);
        using var camSource = new ControllableSource("cam-a", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("rfid-p", FeedbackSourceType.Rfid, rfidTrigger),
                new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, camSource)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "DirectRetireWhileDraining",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-trigger",
                    Name = "Trigger",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "rfid-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "t-1", InPort = 2 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-a",
                    Name = "Camera A",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1 }]
                }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        var observedStates = new List<(bool IsActive, bool IsInvalidated)>();
        eventBus.Subscribe<FeedbackStateChangedEvent>(e =>
        {
            if (e.InPort == 1)
            {
                observedStates.Add((e.IsActive, e.IsInvalidated));
            }
        });

        camSource.EmitOccupancy(1, isOccupied: true, channel: "z-1");
        observedStates.Clear();

        counters.Counted += (_, _) =>
        {
            // Camera queues Clear while _publishingCounts is active, then gets disabled before drain completes.
            camSource.EmitOccupancy(1, isOccupied: false, channel: "z-1");
            counters.ConfigureProjectSourcesAsync(new Project
            {
                Name = "DirectRetireWhileDraining",
                FeedbackSources =
                [
                    project.FeedbackSources[0]
                ]
            }).GetAwaiter().GetResult();
        };

        rfidTrigger.EmitObservation(2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observedStates.Any(s => !s.IsActive && !s.IsInvalidated), Is.False);
            Assert.That(observedStates, Is.EqualTo((ValueTuple<bool, bool>[])[(false, true)]));
        }
    }

    [Test]
    public static async Task Z21RBusFeedback_WhenAnotherSourceIsDraining_ReservesZ21PipelineOrderAheadOfSubsequentTurnout()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        using var camTrigger = new ControllableSource("cam-slow", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, camTrigger)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "PipelineOrder",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-slow",
                    Name = "Slow Camera",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-bus",
                    Name = "Z21 Bus",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var eventOrder = new List<string>();
        var turnoutObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<FeedbackReceivedEvent>(e =>
        {
            if (e.InPort == 2)
            {
                eventOrder.Add("FeedbackReceived");
            }
        });
        eventBus.Subscribe<FeedbackStateChangedEvent>(e =>
        {
            if (e.InPort == 2)
            {
                eventOrder.Add("FeedbackStateChanged");
            }
        });
        eventBus.Subscribe<TurnoutInfoChangedEvent>(_ =>
        {
            eventOrder.Add("TurnoutInfo");
            turnoutObserved.TrySetResult();
        });

        var insideCounted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCounted = new ManualResetEventSlim();
        counters.Counted += (_, obs) =>
        {
            if (obs.InPort == 1)
            {
                insideCounted.TrySetResult();
                releaseCounted.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var slowDrainTask = Task.Run(() => camTrigger.EmitObservation(1));
        await insideCounted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // While Counted on InPort 1 holds _publishingCounts, raise Z21 R-BUS then Z21 TurnoutInfo in order.
            udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
            await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(g => g.ActivePorts.Contains(5))).ConfigureAwait(false);

            // LAN_X_TURNOUT_INFO: len=0x09 0x00, header=0x40 0x00, X-Header=0x43, Addr_MSB=0x00, Addr_LSB=0x04, ZZ=0x01, XOR=0x46
            byte[] turnoutPacket = [0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x01, 0x46];
            udp.RaiseReceived(turnoutPacket);
            await turnoutObserved.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        finally
        {
            releaseCounted.Set();
            await slowDrainTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }

        Assert.That(eventOrder, Is.EqualTo((string[])["FeedbackReceived", "FeedbackStateChanged", "TurnoutInfo"]));
    }

    [Test]
    public static void DirectSource_ResetOrSetDuringCountedCallback_DropsStaleFeedbackReceivedEvent()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var rfid = new ControllableSource("rfid-direct", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("rfid-p", FeedbackSourceType.Rfid, rfid)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "RevisionRecheck",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-direct",
                    Name = "Direct RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "rfid-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 1 }]
                }
            ]
        }).GetAwaiter().GetResult();

        var published = new List<FeedbackReceivedEvent>();
        eventBus.Subscribe<FeedbackReceivedEvent>(published.Add);
        counters.Counted += (_, _) => counters.Set(1, 0);

        rfid.EmitObservation(1);

        Assert.That(published, Is.Empty);
    }

    [Test]
    public static async Task DisposeAsync_WhenProviderThrowsOnDispose_DisposesRemainingSourcesAndUnblocksWriter()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var throwingSource = new ControllableSource("throwing", FeedbackSourceType.Rfid, throwOnDispose: true);
        using var healthySource = new ControllableSource("healthy", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[
                new SingleSourceProvider("p-throw", FeedbackSourceType.Rfid, throwingSource),
                new SingleSourceProvider("p-ok", FeedbackSourceType.Camera, healthySource)
            ]);
        var store = new InMemoryCounterStore();
        var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(store), eventBus);
        await counters.InitializeAsync().ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DisposeIsolation",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "throwing",
                    Name = "Throwing",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "p-throw",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "r-1", InPort = 1 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy",
                    Name = "Healthy",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "p-ok",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "c-1", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        throwingSource.EmitObservation(1);
        await counters.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(throwingSource.Disposed, Is.True);
            Assert.That(healthySource.Disposed, Is.True);
            Assert.That((await store.LoadAsync().ConfigureAwait(false))[1], Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task Composer_FiltersOutVehicleBindingsReferencingMissingLocomotive()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var innerProvider = new SimulatedRfidFeedbackSourceProvider(TimeProvider.System);
        SimulatedRfidFeedbackSource? rfidSource = null;
        var providerMock = new Mock<IFeedbackSourceProvider>();
        providerMock.SetupGet(p => p.ProviderKey).Returns(innerProvider.ProviderKey);
        providerMock.SetupGet(p => p.SourceType).Returns(innerProvider.SourceType);
        providerMock.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig cfg) =>
            {
                rfidSource = (SimulatedRfidFeedbackSource)innerProvider.Create(cfg);
                return rfidSource;
            });
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[providerMock.Object]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var validLoco = new Locomotive { Id = Guid.NewGuid(), Name = "BR 101" };
        var missingLocoId = Guid.NewGuid();
        var observations = new List<FeedbackCountedObservation>();
        counters.Counted += (_, obs) => observations.Add(obs);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "MissingLocoBinding",
            Locomotives = [validLoco],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-1",
                    Name = "RFID 1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { RawIdentifier = "TAG-VALID", LocomotiveId = validLoco.Id, SourceType = FeedbackSourceType.Rfid },
                new FeedbackVehicleBinding { RawIdentifier = "TAG-STALE", LocomotiveId = missingLocoId, SourceType = FeedbackSourceType.Rfid }
            ]
        }).ConfigureAwait(false);

        Assert.That(rfidSource, Is.Not.Null);
        rfidSource!.SubmitTagRead("CH1", "TAG-STALE", sequence: 1);
        rfidSource.SubmitTagRead("CH1", "TAG-VALID", sequence: 2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observations, Has.Count.EqualTo(2));
            Assert.That(observations[0].VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Unknown("TAG-STALE")));
            Assert.That(observations[1].VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.Known(validLoco.Id, "TAG-VALID")));
        }
    }

    [Test]
    public static async Task ExpandingFeedbackPoints_RestoresCachedRBusOccupancyWithoutIncrementingCount()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "ExpandedBlock",
            FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied }]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(group => group.ActivePorts.Contains(5))).ConfigureAwait(false);

        // InPort 5 was outside the initial inventory (4) so it could neither count nor occupy yet.
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // Expand feedback inventory to include InPort 5; cached R-BUS occupancy must restore without incrementing count.
        settings.Counter.CountOfFeedbackPoints = 8;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(counters.GetSnapshot().Single(s => s.InPort == 5).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task OccupancySourceTransitioningToConnecting_InvalidatesBlockToUnknown()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var source = new ControllableSource("occ-1", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("occ-p", FeedbackSourceType.Occupancy, source)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "ReconnectBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ReconnectInvalidation",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "occ-1",
                    Name = "Occupancy 1",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "occ-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        source.EmitOccupancy(1, isOccupied: false, channel: "1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));

        source.SetHealth(FeedbackSourceConnectionState.Connecting);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static async Task FaultedDuplicateAndReservedSourceId_RetainsSharedMappingsAndKeepsBlockUnknownOnClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var healthyCam = new ControllableSource("healthy-cam", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, healthyCam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var dupBlock = new BlockDefinition
        {
            Name = "DupShared",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var reservedBlock = new BlockDefinition
        {
            Name = "ReservedShared",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [dupBlock, reservedBlock] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DuplicateAndReservedFaults",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy-cam",
                    Name = "Healthy Camera",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1, AllowSharedInPort = true },
                        new FeedbackPortMapping { TechnicalChannel = "z-2", InPort = 2, AllowSharedInPort = true }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "healthy-cam",
                    Name = "Duplicate Occupancy",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
                    Name = "Reserved Occupancy",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        healthyCam.EmitOccupancy(1, isOccupied: true, channel: "z-1");
        healthyCam.EmitOccupancy(1, isOccupied: false, channel: "z-1");
        healthyCam.EmitOccupancy(2, isOccupied: true, channel: "z-2");
        healthyCam.EmitOccupancy(2, isOccupied: false, channel: "z-2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[dupBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
            Assert.That(interlocking.Current.Blocks[reservedBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
        }
    }

    [Test]
    public static async Task Z21OccupancyFeedbackSource_DisconnectBeforeSeed_SuppressesStaleSnapshot()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(g => g.ActivePorts.Contains(5))).ConfigureAwait(false);

        var config = new FeedbackSourceConfig(
            "z21-disc-seed",
            "Z21 Disc",
            FeedbackSourceType.Occupancy,
            Z21OccupancyFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.Zero,
            "fp-disc");
        using var source = new Z21OccupancyFeedbackSource(z21, config);

        var occupancyEvents = new List<FeedbackOccupancyChanged>();
        source.OccupancyChanged += occupancyEvents.Add;

        await z21.DisconnectAsync().ConfigureAwait(false);
        source.SeedInitialOccupancy();

        Assert.That(occupancyEvents, Is.Empty);
    }

    [Test]
    public static async Task UnrelatedProjectEdit_PreservesQueuedRBusOccupancyAheadOfTurnout()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "Station v1",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-bus",
                    Name = "Z21 Bus",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 1 }]
                }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var eventOrder = new List<string>();
        var turnoutObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<FeedbackStateChangedEvent>(e =>
        {
            if (e.InPort == 1)
            {
                eventOrder.Add(e.IsActive ? "OccActive" : "OccClear");
            }
        });
        eventBus.Subscribe<TurnoutInfoChangedEvent>(_ =>
        {
            eventOrder.Add("TurnoutInfo");
            turnoutObserved.TrySetResult();
        });

        var barrierPaused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseBarrier = new ManualResetEventSlim();
        Assert.That(z21.TryEnqueueRBusDispatch(() =>
        {
            barrierPaused.TrySetResult();
            releaseBarrier.Wait(TimeSpan.FromSeconds(5));
        }), Is.True);
        await barrierPaused.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // While Z21EventPipeline is paused behind barrier, enqueue R-BUS Occupied then Turnout, plus an unrelated project edit.
            udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
            await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(g => g.ActivePorts.Contains(5))).ConfigureAwait(false);

            project.Name = "Station v2";
            await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

            byte[] turnoutPacket = [0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x01, 0x46];
            udp.RaiseReceived(turnoutPacket);
        }
        finally
        {
            releaseBarrier.Set();
        }

        await turnoutObserved.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        Assert.That(eventOrder, Is.EqualTo((string[])["OccActive", "TurnoutInfo"]));
    }

    [Test]
    public static async Task ExclusiveExplicitRBusMapping_SeedsConfirmedClearStateFromGroupSnapshot()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var clearBlock = new BlockDefinition
        {
            Name = "ExclusiveClearBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [clearBlock] }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        // Group 0 snapshot reports port 5 occupied and port 6 clear BEFORE source remap.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(g => g.ActivePorts.Contains(5))).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ExclusiveRBusProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-excl",
                    Name = "Exclusive Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2, AllowSharedInPort = false }]
                }
            ]
        }).ConfigureAwait(false);

        await WaitUntilAsync(() => interlocking.Current.Blocks[clearBlock.Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[clearBlock.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static void SimulatedCamera_SamePassRefiningRecognitionLabels_CoalescesIntoSingleObservation()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 1, 0, 0, TimeSpan.Zero));
        var provider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "cam-refine",
            "Cam Refine",
            FeedbackSourceType.Camera,
            SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromSeconds(10),
            "fp-refine"));

        var observations = new List<FeedbackRawObservation>();
        cam.ObservationProduced += observations.Add;

        cam.SubmitDetection("z-1", Array.Empty<string>(), sequence: 1);
        timeProvider.Advance(TimeSpan.FromMilliseconds(500));
        cam.SubmitDetection("z-1", (string[])["BR 218"], sequence: 2);
        timeProvider.Advance(TimeSpan.FromMilliseconds(500));
        cam.SubmitDetection("z-1", (string[])["ICE 3"], sequence: 3, passId: "pass-2");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observations, Has.Count.EqualTo(2));
            Assert.That(observations[0].VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.None));
            Assert.That(observations[1].VehicleIdentity.Kind, Is.EqualTo(FeedbackVehicleIdentityKind.Unknown));
        }
    }

    [Test]
    public static async Task Z21_LateRBusClearAfterDisconnect_IsIgnoredAndDoesNotEmitClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "LateClearBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "LateClearProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-late",
                    Name = "Z21 Late",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
        await WaitUntilAsync(() => z21.IsConnected).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        await z21.DisconnectAsync().ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // Simulate late all-clear R-BUS frame arriving after disconnect before socket teardown completes.
        var snapshotEvents = new List<int>();
        z21.RBusGroupSnapshotReceived += (group, _, _) => snapshotEvents.Add(group);
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshotEvents, Is.Empty);
            Assert.That(z21.GetReportedRBusGroups(), Is.Empty);
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
        }
    }

    [Test]
    public static async Task ActivateProjectAsync_RetainingSameCameraSource_RestoresOccupancyWithoutRecounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 1, 30, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? cam = null;
        var wrapper = new Mock<IFeedbackSourceProvider>();
        wrapper.SetupGet(p => p.ProviderKey).Returns(camProvider.ProviderKey);
        wrapper.SetupGet(p => p.SourceType).Returns(camProvider.SourceType);
        wrapper.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig cfg) =>
            {
                cam = (SimulatedCameraFeedbackSource)camProvider.Create(cfg);
                return cam;
            });

        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[wrapper.Object]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, InterlockingRuntime = interlocking });

        var block = new BlockDefinition { Name = "CamBlock", FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied }] };
        var project = new Project
        {
            Name = "CameraReactivate",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-keep",
                    Name = "Cam Keep",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-1", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition { Blocks = [block] }
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        cam!.SubmitDetection("zone-1", (string[])["BR 101"], sequence: 1);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Reactivating the exact same project resets interlocking first, then must restore camera occupancy without recounting.
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task DefaultZ21_ExpandedInventoryPort_SurvivesUnrelatedProjectEdit()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project { Name = "Default v1" };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        var block = new BlockDefinition { Name = "Port5Block", FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied }] };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 8;
        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x10], 5));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));

        // Unrelated edit retains default 1:1 Z21 source; expanded port 5 must remain Occupied (not invalidated).
        project.Name = "Default v2";
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
    }

    [Test]
    public static async Task ActivateProjectAsync_CancellationAfterCommit_CompletesSourceActivation()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[new SimulatedRfidFeedbackSourceProvider(TimeProvider.System)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        using var cts = new CancellationTokenSource();
        var interlockingMock = new Mock<IInterlockingRuntime>();
        interlockingMock
            .Setup(i => i.ActivateAsync(It.IsAny<InterlockingDefinition>(), It.IsAny<CancellationToken>()))
            .Callback(() => cts.Cancel())
            .Returns(Task.CompletedTask);

        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, InterlockingRuntime = interlockingMock.Object });

        var project = new Project
        {
            Name = "CommitAtomicity",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-atomic",
                    Name = "Atomic RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        };

        await runtime.ActivateProjectAsync(project, cts.Token).ConfigureAwait(false);

        Assert.That(counters.GetSourceStatuses().Select(s => s.SourceInstanceId), Is.EqualTo((string[])["rfid-atomic"]));
    }

    [Test]
    public static async Task Composer_MappingWithDelimiterTokens_DoesNotCollideWithMultiMappingFingerprint()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var createdCount = 0;
        var provider = new Mock<IFeedbackSourceProvider>();
        provider.SetupGet(p => p.ProviderKey).Returns("track-cam");
        provider.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Camera);
        provider.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig cfg) =>
            {
                createdCount++;
                return new ControllableSource($"{cfg.SourceInstanceId}-{createdCount}", FeedbackSourceType.Camera);
            });

        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[provider.Object]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "FingerprintDelimiter",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-1",
                    Name = "Cam 1",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "track-cam",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "zone-a->1:E|zone-b", InPort = 2 }]
                }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        project.FeedbackSources[0].PortMappings =
        [
            new FeedbackPortMapping { TechnicalChannel = "zone-a", InPort = 1 },
            new FeedbackPortMapping { TechnicalChannel = "zone-b", InPort = 2 }
        ];
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        Assert.That(createdCount, Is.EqualTo(2));
    }

    [Test]
    public static async Task Composer_NullEntryInFeedbackSources_ProducesFaultedStatusWithoutDefaultFallback()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "NullEntryList",
            FeedbackSources = [null!]
        }).ConfigureAwait(false);

        var status = counters.GetSourceStatuses().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(status.ErrorCode, Is.EqualTo("feedback.invalid_source_definition"));
        }
    }

    [Test]
    public static async Task Z21_DisconnectMidRBusDelivery_RejectsGroupSnapshotBeforeMarkingFree()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var snapshots = new List<int>();
        z21.RBusGroupSnapshotReceived += (group, _, _) => snapshots.Add(group);
        z21.Received += _ => z21.MarkFeedbackReconnectPending();

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.FeedbackConnectionEpoch > 0).ConfigureAwait(false);

        Assert.That(snapshots, Is.Empty);
    }

    [Test]
    public static async Task TwoExplicitZ21Sources_SamePhysicalChannelAndLogicalInPort_CountsOncePerEdge()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DuplicateZ21Edge",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-a",
                    Name = "Z21 A",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-b",
                    Name = "Z21 B",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        var received = new List<FeedbackReceivedEvent>();
        eventBus.Subscribe<FeedbackReceivedEvent>(received.Add);

        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x10], 5));
        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x10], 5));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(s => s.InPort == 2).Count, Is.EqualTo(2UL));
            Assert.That(received, Has.Count.EqualTo(2));
        }
    }

    [Test]
    public static async Task CounterStoreLoadFailure_PublishesBufferedRawFeedbackWithoutCounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam-load", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam)]);

        var loadGate = new TaskCompletionSource<IReadOnlyDictionary<uint, ulong>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failingStore = new Mock<IInPortCounterStore>();
        failingStore.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>())).Returns(loadGate.Task);

        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(failingStore.Object), eventBus);
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "LoadFailProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-load",
                    Name = "Cam Load",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var received = new List<FeedbackReceivedEvent>();
        eventBus.Subscribe<FeedbackReceivedEvent>(received.Add);

        var loadTask = counters.TryInitializeAsync();
        cam.EmitObservation(1);
        loadGate.SetException(new InvalidDataException("corrupt"));
        var initialized = await loadTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialized, Is.False);
            Assert.That(counters.PersistenceError, Does.Contain("corrupt"));
            Assert.That(received.Select(e => e.InPort), Is.EqualTo((int[])[1]));
            Assert.That(counters.GetSnapshot().Single(s => s.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task ExpandingFeedbackPoints_DoesNotAttachPhantomMappingsToFaultedReservedIdSource()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var cam = new ControllableSource("cam-5", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("cam-p", FeedbackSourceType.Camera, cam)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "Port5Cam",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ReservedResizeProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-5",
                    Name = "Cam 5",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-p",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-5", InPort = 5 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = Z21OccupancyFeedbackSource.DefaultSourceInstanceId,
                    Name = "Faulted Reserved",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 8;
        cam.EmitOccupancy(5, isOccupied: true, channel: "z-5");
        cam.EmitOccupancy(5, isOccupied: false, channel: "z-5");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
    }

    [Test]
    public static async Task FaultedUnknownProviderSource_RenamedInPlace_UpdatesDisplayNameInStatus()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "RenameFaulted",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "unknown-1",
                    Name = "Old Broken Name",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "missing-provider",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        };
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        Assert.That(counters.GetSourceStatuses().Single().DisplayName, Is.EqualTo("Old Broken Name"));

        project.FeedbackSources[0].Name = "New Broken Name";
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        Assert.That(counters.GetSourceStatuses().Single().DisplayName, Is.EqualTo("New Broken Name"));
    }

    [Test]
    public static async Task Z21OccupancyFeedbackSource_SeedInitialOccupancy_DoesNotOverwriteLiveRisingEdgeWithStaleClearSeed()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        // Initial group 0 report: port 5 active, port 6 inactive.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await WaitUntilAsync(() => z21.GetReportedRBusGroups().Any(group => group.ActivePorts.Contains(5))).ConfigureAwait(false);

        var config = new FeedbackSourceConfig(
            "z21-race",
            "Z21 Race",
            FeedbackSourceType.Occupancy,
            Z21OccupancyFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2, AllowSharedInPort = true }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.Zero,
            "fp-race");
        using var source = new Z21OccupancyFeedbackSource(z21, config);

        var notifications = new List<bool>();
        var liveEdgeArrived = false;
        source.OccupancyChanged += change =>
        {
            notifications.Add(change.IsOccupied);
            if (!change.IsOccupied && !liveEdgeArrived)
            {
                liveEdgeArrived = true;
                // Re-entrant live rising edge on port 6 arrives while initial seed clear notification is being delivered.
                udp.RaiseReceived(Moba.Backend.Protocol.Z21FeedbackParser.BuildDataChanged(6));
            }
        };

        source.SeedInitialOccupancy();
        await WaitUntilAsync(() => notifications.Count >= 2 && notifications[^1]).ConfigureAwait(false);

        Assert.That(notifications[^1], Is.True);
    }

    [Test]
    public static async Task MobaRuntimeService_UpdateProjectAsync_PreCancelledToken_ThrowsWithoutPartialUpdate()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus });

        var initialProject = new Project
        {
            Name = "Initial",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-initial",
                    Name = "Initial Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        };
        await runtime.ActivateProjectAsync(initialProject).ConfigureAwait(false);

        var updatedProject = new Project
        {
            Id = initialProject.Id,
            Name = "Updated",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-updated",
                    Name = "Updated Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2 }]
                }
            ]
        };

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync().ConfigureAwait(false);

        var cancelled = false;
        try
        {
            await runtime.UpdateProjectAsync(updatedProject, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled, Is.True);
            Assert.That(counters.GetSourceStatuses().Select(s => s.SourceInstanceId), Is.EqualTo((string[])["z21-initial"]));
        }
    }

    [Test]
    public static async Task SharedInPort_DelayedCameraClearBehindBusyCountedSubscriber_DoesNotOverrideLaterRBusOccupied()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camSource = null;
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, source => camSource = (SimulatedCameraFeedbackSource)source)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "SharedRaceBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedRaceProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-shared",
                    Name = "Z21 Shared",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "6", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-shared",
                    Name = "Cam Shared",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        // Seed both Z21 channel 6 and camera initial Clear so InPort 2 starts confirmed Free.
        udp.RaiseReceived([0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        camSource!.SubmitDetection("z-1", Array.Empty<string>(), sequence: 1, isPresent: false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        var countedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseCounted = new ManualResetEventSlim();
        counters.Counted += (_, obs) =>
        {
            if (obs.InPort == 1)
            {
                countedEntered.TrySetResult();
                releaseCounted.Wait(TimeSpan.FromSeconds(5));
            }
        };

        // Stall _pendingCounts drain inside a slow Counted subscriber for InPort 1.
        var busyDrainTask = Task.Run(() => counters.SimulateFeedback(1));
        await countedEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // Camera occupies and then clears InPort 2 into _pendingCounts behind the stalled Counted loop.
            camSource!.SubmitDetection("z-1", (string[])["BR 218"], sequence: 2, isPresent: true);
            camSource!.SubmitDetection("z-1", Array.Empty<string>(), sequence: 3, isPresent: false);

            // While camera clear is still queued, Z21 R-BUS reports channel 6 occupied through Z21EventPipeline.
            byte[] rbusPort6Active = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x20, 0, 0, 0, 0, 0, 0, 0, 0, 0];
            udp.RaiseReceived(rbusPort6Active);
            await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        }
        finally
        {
            releaseCounted.Set();
        }

        await busyDrainTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        // Drain a fresh event on InterlockingRuntimeService to flush any remaining bus work items.
        await interlocking.SynchronizeAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
    }

    [Test]
    public static async Task Z21_DisconnectInterruptingMultiPortRBusReport_DoesNotSuppressReconnectCountForUndeliveredPorts()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var interruptedOnce = false;
        z21.Received += feedback =>
        {
            if (!interruptedOnce && feedback.InPort == 1)
            {
                interruptedOnce = true;
                z21.MarkFeedbackReconnectPending();
            }
        };

        // Both port 1 and port 2 rise in one report; disconnect interrupts right after port 1.
        byte[] ports1And2Active = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        udp.RaiseReceived(ports1And2Active);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.Zero);
        }

        // After reconnect, port 1 stays stationary (no double-count) while undelivered port 2 rises and counts.
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(ports1And2Active);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task MobaRuntimeService_SimulateFeedbackDuringProjectSwitchStoreLoad_DoesNotIncrementNextProjectStore()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var projectA = new Project { Name = "Project A" };
        var projectB = new Project { Name = "Project B" };
        var storeA = new InMemoryCounterStore();
        var blockingStoreB = new BlockingLoadStore();
        using var counters = TestRuntimes.Counters(
            z21.Object,
            settings,
            eventBus: eventBus,
            projectStoreFactory: id => id == projectB.Id ? blockingStoreB : storeA);
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus });

        await runtime.ActivateProjectAsync(projectA).ConfigureAwait(false);

        var switchTask = runtime.ActivateProjectAsync(projectB);
        await blockingStoreB.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Project A is still _activeProjectContext while Project B's store is loading; simulation must be rejected.
        await runtime.SimulateFeedbackAsync(1).ConfigureAwait(false);
        var statusDuringSwitch = runtime.Current.StatusText;

        blockingStoreB.CompleteLoad(new Dictionary<uint, ulong> { [1] = 5 });
        await switchTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var countAfterSwitch = counters.GetSnapshot().Single(c => c.InPort == 1).Count;

        // Once Project B is fully active, simulation increments Project B cleanly.
        await runtime.SimulateFeedbackAsync(1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(statusDuringSwitch, Does.StartWith("Error:"));
            Assert.That(countAfterSwitch, Is.EqualTo(5UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(6UL));
        }
    }

    [Test]
    public static void SimulatedCamera_ExplicitPassId_StaysSuppressedPastCoalescingWindowUntilDeparture()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 2, 0, 0, TimeSpan.Zero));
        var provider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var cam = (SimulatedCameraFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "cam-long-pass",
            "Cam Long Pass",
            FeedbackSourceType.Camera,
            SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromSeconds(1),
            "fp-long-pass"));

        var observations = new List<FeedbackRawObservation>();
        cam.ObservationProduced += observations.Add;

        cam.SubmitDetection("z-1", Array.Empty<string>(), sequence: 1, passId: "track-42");
        timeProvider.Advance(TimeSpan.FromSeconds(5));
        cam.SubmitDetection("z-1", (string[])["BR 218"], sequence: 2, passId: "track-42");
        timeProvider.Advance(TimeSpan.FromSeconds(5));
        cam.SubmitDetection("z-1", (string[])["BR 218"], sequence: 3, passId: "track-42");

        // Departure allows the same passId to be counted fresh; a distinct passId also counts fresh.
        cam.ReportDeparture("z-1");
        cam.SubmitDetection("z-1", (string[])["BR 218"], sequence: 4, passId: "track-42");
        cam.SubmitDetection("z-1", (string[])["ICE 3"], sequence: 5, passId: "track-43");

        Assert.That(observations, Has.Count.EqualTo(3));
    }

    [Test]
    public static async Task Z21_RemapDuringPausedRBusRisingDelivery_SeedsOccupiedRatherThanStaleClear()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "RemapPausedDeliveryBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "InitialChannelProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-remap",
                    Name = "Z21 Remap",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "6", InPort = 3 }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var pausedInDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseDelivery = new ManualResetEventSlim();
        z21.Received += feedback =>
        {
            if (feedback.InPort == 5)
            {
                pausedInDelivery.TrySetResult();
                releaseDelivery.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var raiseTask = Task.Run(() => udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5));
        await pausedInDelivery.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // Remap channel 5 onto InPort 2 while the initial rising edge delivery is paused in-flight.
            await counters.ConfigureProjectSourcesAsync(new Project
            {
                Name = "RemappedChannelProject",
                FeedbackSources =
                [
                    new FeedbackSourceDefinition
                    {
                        SourceInstanceId = "z21-remap",
                        Name = "Z21 Remap",
                        SourceType = FeedbackSourceType.Occupancy,
                        ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                        PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2 }]
                    }
                ]
            }).ConfigureAwait(false);
        }
        finally
        {
            releaseDelivery.Set();
        }

        await raiseTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
    }

    [Test]
    public static async Task UpdateProjectAsync_AppliesJourneyRulesAndFeedbackMappingsAtomically()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var activeSources = new System.Collections.Concurrent.ConcurrentBag<SimulatedRfidFeedbackSource>();
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, source => activeSources.Add((SimulatedRfidFeedbackSource)source))]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var workflowTriggered = 0;
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowExecutionRequest, CancellationToken>((_, _) => Interlocked.Increment(ref workflowTriggered))
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, WorkflowService = workflowService.Object });

        var workflow = new Workflow { Id = Guid.NewGuid(), Name = "MismatchGuard" };
        var projectId = Guid.NewGuid();
        var journeyId = Guid.NewGuid();

        static JourneyEvent[] BuildEvents(uint inPort, Guid workflowId) =>
            Enumerable.Range(1, 50)
                .Select(c => new JourneyEvent { InPort = inPort, Count = (ulong)c, WorkflowId = workflowId, Enabled = true })
                .ToArray();

        // Pre-edit: source maps "ANT-1" -> InPort 1, while journey only listens on InPort 2.
        var initialProject = new Project
        {
            Id = projectId,
            Name = "AtomicEdit",
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-atomic",
                    Name = "Atomic RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "Atomic Journey",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan { Events = [.. BuildEvents(2, workflow.Id)] }
                }
            ]
        };

        // Post-edit: source moves "ANT-1" -> InPort 2, while journey now listens on InPort 1.
        // An atomic transition must never combine old InPort 1 mapping with new InPort 1 journey rule.
        var updatedProject = new Project
        {
            Id = projectId,
            Name = "AtomicEdit",
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-atomic",
                    Name = "Atomic RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 2 }]
                }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "Atomic Journey",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan { Events = [.. BuildEvents(1, workflow.Id)] }
                }
            ]
        };

        await runtime.ActivateProjectAsync(initialProject).ConfigureAwait(false);

        using var stopEmit = new CancellationTokenSource();
        var emitTask = Task.Run(() =>
        {
            long seq = 1;
            while (!stopEmit.IsCancellationRequested && seq <= 45)
            {
                foreach (var src in activeSources)
                {
                    src.SubmitTagRead("ANT-1", $"TAG-{seq}", sequence: seq);
                }

                seq++;
                Thread.SpinWait(500);
            }
        });

        await Task.Delay(5).ConfigureAwait(false);
        await runtime.UpdateProjectAsync(updatedProject).ConfigureAwait(false);
        await stopEmit.CancelAsync().ConfigureAwait(false);
        await emitTask.ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        Assert.That(Volatile.Read(ref workflowTriggered), Is.Zero);
    }

    [TestCase(false, TestName = "{m}(original_order)")]
    [TestCase(true, TestName = "{m}(reversed_order)")]
    public static async Task DuplicateSourceDefinitions_ConflictingChannelAcrossDefinitions_FaultsBothOrders(bool reverseOrder)
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero));
        var createdSources = new List<SimulatedRfidFeedbackSource>();
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, s => createdSources.Add((SimulatedRfidFeedbackSource)s))]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var def1 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "rfid-dup",
            Name = "Reader First",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH-1", InPort = 1 }]
        };
        var def2 = new FeedbackSourceDefinition
        {
            SourceInstanceId = "rfid-dup",
            Name = "Reader Second",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 2 }]
        };

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ConflictingDuplicate",
            FeedbackSources = reverseOrder ? [def2, def1] : [def1, def2]
        }).ConfigureAwait(false);

        var statuses = counters.GetSourceStatuses();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(createdSources, Is.Empty, "Neither conflicting definition may start.");
            Assert.That(statuses, Has.Count.EqualTo(2));
            Assert.That(statuses.All(s => s.State == FeedbackSourceConnectionState.Faulted), Is.True);
        }
    }

    [Test]
    public static void SimulatedRfid_InterleavedTagReadsWithinCoalescingWindow_DeduplicatesPerTag()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero));
        var provider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        using var rfid = (SimulatedRfidFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "rfid-interleaved",
            "RFID Interleaved",
            FeedbackSourceType.Rfid,
            SimulatedRfidFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromSeconds(5),
            "fp-interleaved"));

        var observations = new List<FeedbackRawObservation>();
        rfid.ObservationProduced += observations.Add;

        rfid.SubmitTagRead("ANT-1", "TAG-A", sequence: 1);
        timeProvider.Advance(TimeSpan.FromMilliseconds(200));
        rfid.SubmitTagRead("ANT-1", "TAG-B", sequence: 2);
        timeProvider.Advance(TimeSpan.FromMilliseconds(200));
        rfid.SubmitTagRead("ANT-1", "TAG-A", sequence: 3);
        timeProvider.Advance(TimeSpan.FromMilliseconds(200));
        rfid.SubmitTagRead("ANT-1", "TAG-B", sequence: 4);

        Assert.That(observations, Has.Count.EqualTo(2));

        // Once the coalescing window elapses, TAG-A counts fresh again.
        timeProvider.Advance(TimeSpan.FromSeconds(6));
        rfid.SubmitTagRead("ANT-1", "TAG-A", sequence: 5);
        Assert.That(observations, Has.Count.EqualTo(3));
    }

    [Test]
    public static async Task UpdateProjectAsync_AppliesVehicleBindingsAtomicallyWithJourneyRules()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 30, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var createdSources = new System.Collections.Concurrent.ConcurrentBag<SimulatedRfidFeedbackSource>();
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, s => createdSources.Add((SimulatedRfidFeedbackSource)s))]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var workflowTriggered = 0;
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowExecutionRequest, CancellationToken>((_, _) => Interlocked.Increment(ref workflowTriggered))
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, WorkflowService = workflowService.Object });

        var locoA = new Locomotive { Name = "Loco A", DigitalAddress = 3 };
        var locoB = new Locomotive { Name = "Loco B", DigitalAddress = 5 };
        var workflow = new Workflow { Id = Guid.NewGuid(), Name = "BindingMismatchGuard" };
        var projectId = Guid.NewGuid();
        var journeyId = Guid.NewGuid();

        static JourneyEvent[] BuildLocoEvents(Guid locoId, Guid workflowId) =>
            Enumerable.Range(1, 50)
                .Select(c => new JourneyEvent { InPort = 1, Count = (ulong)c, RequiredLocomotiveId = locoId, WorkflowId = workflowId, Enabled = true })
                .ToArray();

        // Pre-edit: TAG-1 resolves to locoA while journey expects locoB.
        var initialProject = new Project
        {
            Id = projectId,
            Name = "AtomicBindingEdit",
            Locomotives = [locoA, locoB],
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-bind",
                    Name = "Binding RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { SourceType = FeedbackSourceType.Rfid, RawIdentifier = "TAG-1", LocomotiveId = locoA.Id }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "Atomic Binding Journey",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan { Events = [.. BuildLocoEvents(locoB.Id, workflow.Id)] }
                }
            ]
        };

        // Post-edit: TAG-1 resolves to locoB while journey expects locoA.
        var updatedProject = new Project
        {
            Id = projectId,
            Name = "AtomicBindingEdit",
            Locomotives = [locoA, locoB],
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-bind",
                    Name = "Binding RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { SourceType = FeedbackSourceType.Rfid, RawIdentifier = "TAG-1", LocomotiveId = locoB.Id }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "Atomic Binding Journey",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan { Events = [.. BuildLocoEvents(locoA.Id, workflow.Id)] }
                }
            ]
        };

        await runtime.ActivateProjectAsync(initialProject).ConfigureAwait(false);
        var rfid = createdSources.Single();

        using var stopEmit = new CancellationTokenSource();
        var emitTask = Task.Run(() =>
        {
            long seq = 1;
            while (!stopEmit.IsCancellationRequested && seq <= 45)
            {
                rfid.SubmitTagRead("ANT-1", "TAG-1", sequence: seq);
                seq++;
                Thread.SpinWait(500);
            }
        });

        await Task.Delay(5).ConfigureAwait(false);
        await runtime.UpdateProjectAsync(updatedProject).ConfigureAwait(false);
        await stopEmit.CancelAsync().ConfigureAwait(false);
        await emitTask.ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(createdSources, Has.Count.EqualTo(1), "Retained source must update bindings in place.");
            Assert.That(Volatile.Read(ref workflowTriggered), Is.Zero);
        }
    }

    [Test]
    public static async Task Z21_DisconnectSplittingMultipleExplicitSourcesOnSameChannel_CountsMissedSourceOnReconnectWithoutDoubleCountingFirst()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SplitDeliveryProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-a",
                    Name = "Z21 A",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-b",
                    Name = "Z21 B",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 3 }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var splitOnce = false;
        counters.Counted += (_, obs) =>
        {
            // Disconnect fires synchronously after z21-a delivers InPort 2, before z21-b handles the event.
            if (!splitOnce && obs.InPort == 2)
            {
                splitOnce = true;
                z21.MarkFeedbackReconnectPending();
            }
        };

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 3).Count, Is.Zero);
        }

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL), "Already-counted mapping must not double-count.");
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 3).Count, Is.EqualTo(1UL), "Missed mapping must count on reconnect.");
        }
    }

    [Test]
    public static async Task DuplicateSourceDefinition_WhoseFaultIdMatchesRealSourceId_KeepsOccupancyContributorsDistinct()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var camPrimary = new ControllableSource("reader", FeedbackSourceType.Camera);
        using var camCollidingId = new ControllableSource("reader#duplicate-1", FeedbackSourceType.Camera);
        var sources = new Dictionary<string, IFeedbackSource>(StringComparer.Ordinal)
        {
            ["reader"] = camPrimary,
            ["reader#duplicate-1"] = camCollidingId
        };
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new LookupProvider("cam-lookup", FeedbackSourceType.Camera, sources)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "DistinctFaultIdentityBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "FaultIdentityCollision",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "reader",
                    Name = "Primary",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-lookup",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-1", InPort = 1, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "reader",
                    Name = "Duplicate",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-lookup",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 1, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "reader#duplicate-1",
                    Name = "Colliding Real Source",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "cam-lookup",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ch-1", InPort = 1, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        camPrimary.EmitOccupancy(1, isOccupied: false, channel: "z-1");
        camCollidingId.EmitOccupancy(1, isOccupied: false, channel: "ch-1");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[block.Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static void SimulatedRfid_EmptyOrWhitespaceTag_IsRejectedWithoutAdvancingCounterOrSequence()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 30, 0, TimeSpan.Zero));
        var provider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        using var rfid = (SimulatedRfidFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "rfid-empty",
            "RFID Empty",
            FeedbackSourceType.Rfid,
            SimulatedRfidFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.Zero,
            "fp-empty"));

        var observations = new List<FeedbackRawObservation>();
        rfid.ObservationProduced += observations.Add;

        rfid.SubmitTagRead("CH1", null, sequence: 10);
        rfid.SubmitTagRead("CH1", "   ", sequence: 11);
        Assert.That(observations, Is.Empty);

        // Sequence 10 must still be accepted because blank reads never mutated LastAcceptedSequence.
        rfid.SubmitTagRead("CH1", "TAG-1", sequence: 10);
        Assert.That(observations, Has.Count.EqualTo(1));
    }

    [Test]
    public static void SimulatedRfid_ReconnectReplaysMultipleStationaryTags_SuppressesAllStillPresentTagsUntilDeparture()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 30, 0, TimeSpan.Zero));
        var provider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        using var rfid = (SimulatedRfidFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "rfid-multi-stationary",
            "RFID Multi Stationary",
            FeedbackSourceType.Rfid,
            SimulatedRfidFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromSeconds(5),
            "fp-multi-stationary"));

        var observations = new List<FeedbackRawObservation>();
        rfid.ObservationProduced += observations.Add;

        rfid.SubmitTagRead("CH1", "TAG-A", sequence: 1);
        rfid.SubmitTagRead("CH1", "TAG-B", sequence: 2);
        Assert.That(observations, Has.Count.EqualTo(2));

        rfid.SetHealth(FeedbackSourceConnectionState.Disconnected);
        rfid.SetHealth(FeedbackSourceConnectionState.Connected);

        rfid.SubmitTagRead("CH1", "TAG-A", sequence: 3, isReconnectSnapshot: true);
        rfid.SubmitTagRead("CH1", "TAG-B", sequence: 4, isReconnectSnapshot: true);
        Assert.That(observations, Has.Count.EqualTo(2));

        rfid.ReportDeparture("CH1");
        rfid.SubmitTagRead("CH1", "TAG-A", sequence: 5);
        Assert.That(observations, Has.Count.EqualTo(3));
    }

    [Test]
    public static async Task ExpandFeedbackPoints_RestoresActiveCameraOccupancyWithoutIncrementingCounter()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 30, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? cam = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => cam = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var block = new BlockDefinition
        {
            Name = "CameraRestoreBlock",
            FeedbackInputs =
            [
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Occupied },
                new BlockFeedbackInput { InPort = 3, Role = BlockFeedbackRole.Clear, ActiveState = false }
            ]
        };
        var interlocking = new InterlockingRuntimeService(z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition { Blocks = [block] }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CameraExpandRestore",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-restore",
                    Name = "Camera Restore",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "z-3", InPort = 3 }]
                }
            ]
        }).ConfigureAwait(false);

        cam!.SubmitDetection("z-3", (string[])["BR 218"], sequence: 1, passId: "pass-hold");
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 3).Count, Is.EqualTo(1UL));

        // Shrink inventory past InPort 3 -> removed and invalidated.
        settings.Counter.CountOfFeedbackPoints = 2;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        // Expand inventory back to 4 -> camera occupancy restores without incrementing the new counter.
        settings.Counter.CountOfFeedbackPoints = 4;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block.Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 3).Count, Is.Zero);
    }

    [Test]
    public static async Task FeedbackSourceComposer_BlankTechnicalChannel_EmitsFaultAndRetainsSharedMapping()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 3, 30, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[rfidProvider]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "BlankChannelFault",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-blank",
                    Name = "Blank Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "   ", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var status = counters.GetSourceStatuses().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(status.ErrorCode, Is.EqualTo("feedback.invalid_technical_channel"));
        }
    }

    [Test]
    public static async Task JourneyManager_DstFallbackRepeatedHour_PreservesExactUtcArrivalInJourneyStationReachedEvent()
    {
        var fallbackRule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 29),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 25));
        var dstZone = TimeZoneInfo.CreateCustomTimeZone(
            "Test-Fallback-TZ",
            TimeSpan.FromHours(1),
            "Test Fallback",
            "Standard",
            "Daylight",
            (TimeZoneInfo.AdjustmentRule[])[fallbackRule]);

        // 2026-10-25 00:30 UTC is the FIRST 02:30 local occurrence (+02:00, not standard 02:30 +01:00 = 01:30Z).
        var firstOccurrenceUtc = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);
        var clock = new FixedZoneTimeProvider(firstOccurrenceUtc, dstZone);

        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var counters = new InPortCounterService(
            new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>()),
            settings,
            clock,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InMemory,
            eventBus);
        var stop1 = new Station { Name = "Start" };
        var stop2 = new Station { Name = "Next" };
        var stopAction = new WorkflowAction
        {
            Type = Moba.Domain.Enum.ActionType.ChangeJourneyStop,
            ChangeJourneyStop = new ChangeJourneyStopActionPayload { MoveToNextStop = false, TargetStationId = stop2.Id }
        };
        var workflow = new Workflow { Id = Guid.NewGuid(), Name = "AdvanceStop", Actions = [stopAction] };
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async (WorkflowExecutionRequest req, CancellationToken ct) =>
            {
                await TestWorkflowServices.ChangeJourneyStop().ExecuteAsync(stopAction, req.Context, ct).ConfigureAwait(false);
                return new WorkflowExecutionResult
                {
                    ExecutionId = Guid.NewGuid(),
                    WorkflowId = req.Workflow.Id,
                    SourceCorrelationId = req.SourceCorrelationId,
                    Status = WorkflowExecutionStatus.Succeeded
                };
            });
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus, WorkflowService = workflowService.Object });

        var reached = new List<JourneyStationReachedEvent>();
        eventBus.Subscribe<JourneyStationReachedEvent>(reached.Add);

        var project = new Project
        {
            Name = "DstProject",
            Workflows = [workflow],
            Journeys =
            [
                new Journey
                {
                    Name = "DST Express",
                    IsActive = true,
                    Stations = [stop1, stop2],
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflow.Id, Enabled = true }]
                    }
                }
            ]
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        await runtime.SimulateFeedbackAsync(1).ConfigureAwait(false);
        await WaitUntilAsync(() => reached.Count == 1).ConfigureAwait(false);

        Assert.That(reached[0].OccurredAt.ToUniversalTime(), Is.EqualTo(firstOccurrenceUtc));
    }

    private sealed class LookupProvider(
        string key,
        FeedbackSourceType type,
        IReadOnlyDictionary<string, IFeedbackSource> sources) : IFeedbackSourceProvider
    {
        public string ProviderKey => key;
        public FeedbackSourceType SourceType => type;
        public IFeedbackSource Create(FeedbackSourceConfig config) => sources[config.SourceInstanceId];
    }

    private sealed class FixedZoneTimeProvider(DateTimeOffset utcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => localTimeZone;
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Test]
    public static async Task ReactivatingSameProjectWithChangedMappings_SwitchesMappingsBeforeEnablingNewJourneyRules()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 4, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var createdSources = new System.Collections.Concurrent.ConcurrentBag<SimulatedRfidFeedbackSource>();
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, s => createdSources.Add((SimulatedRfidFeedbackSource)s))]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var activateCallCount = 0;
        var secondActivateEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondActivate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interlocking = new Mock<IInterlockingRuntime>();
        interlocking.Setup(i => i.ActivateAsync(It.IsAny<InterlockingDefinition>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                if (Interlocked.Increment(ref activateCallCount) == 2)
                {
                    secondActivateEntered.TrySetResult();
                    await releaseSecondActivate.Task.ConfigureAwait(false);
                }
            });

        var workflowTriggered = 0;
        var workflowService = new Mock<IWorkflowService>();
        workflowService
            .Setup(s => s.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<WorkflowExecutionRequest, CancellationToken>((_, _) => Interlocked.Increment(ref workflowTriggered))
            .ReturnsAsync((WorkflowExecutionRequest req, CancellationToken _) => new WorkflowExecutionResult
            {
                ExecutionId = Guid.NewGuid(),
                WorkflowId = req.Workflow.Id,
                SourceCorrelationId = req.SourceCorrelationId,
                Status = WorkflowExecutionStatus.Succeeded
            });

        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions
            {
                Settings = settings,
                EventBus = eventBus,
                WorkflowService = workflowService.Object,
                InterlockingRuntime = interlocking.Object
            });

        var workflow = new Workflow { Id = Guid.NewGuid(), Name = "ReactivateGuard" };
        var projectId = Guid.NewGuid();
        var journeyId = Guid.NewGuid();

        var initialProject = new Project
        {
            Id = projectId,
            Name = "ReactivateProject",
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-reactivate",
                    Name = "Reactivate RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 2, Count = 1, WorkflowId = workflow.Id, Enabled = true }]
                    }
                }
            ]
        };

        var reactivatedProject = new Project
        {
            Id = projectId,
            Name = "ReactivateProject",
            Workflows = [workflow],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-reactivate",
                    Name = "Reactivate RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 2 }]
                }
            ],
            Journeys =
            [
                new Journey
                {
                    Id = journeyId,
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflow.Id, Enabled = true }]
                    }
                }
            ]
        };

        await runtime.ActivateProjectAsync(initialProject).ConfigureAwait(false);
        var oldSource = createdSources.Single();

        var reactivateTask = runtime.ActivateProjectAsync(reactivatedProject);
        await secondActivateEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // Pulse arriving on the retired source while ActivateAsync is pending must not trigger the new InPort 1 rule.
            oldSource.SubmitTagRead("ANT-1", "TAG-1", sequence: 1);
        }
        finally
        {
            releaseSecondActivate.TrySetResult();
        }

        await reactivateTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        Assert.That(Volatile.Read(ref workflowTriggered), Is.Zero);
    }

    [Test]
    public static async Task QueuedSimulatedObservation_SupersededByBindingUpdate_IsRejectedBeforeCounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 4, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        SimulatedRfidFeedbackSource? rfid = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, s => rfid = (SimulatedRfidFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var locoA = new Locomotive { Name = "Loco A", DigitalAddress = 3 };
        var locoB = new Locomotive { Name = "Loco B", DigitalAddress = 5 };
        var project = new Project
        {
            Name = "QueuedBindingProject",
            Locomotives = [locoA, locoB],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-q",
                    Name = "Queued RFID",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding { SourceType = FeedbackSourceType.Rfid, RawIdentifier = "TAG-1", LocomotiveId = locoA.Id }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        var pausedFirstObservation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirstObservation = new ManualResetEventSlim();
        rfid!.ObservationProduced += obs =>
        {
            if (obs.CorrelationId != Guid.Empty && !pausedFirstObservation.Task.IsCompleted)
            {
                pausedFirstObservation.TrySetResult();
                releaseFirstObservation.Wait(TimeSpan.FromSeconds(5));
            }
        };

        var firstEmit = Task.Run(() => rfid.SubmitTagRead("ANT-1", "TAG-1", sequence: 1));
        await pausedFirstObservation.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        try
        {
            // Frame 2 is queued inside SimulatedRfidFeedbackSource._pendingNotifications with old BindingRevision.
            rfid.SubmitTagRead("ANT-1", "TAG-1", sequence: 2);

            // Reconcile bindings -> TAG-1 now resolves to locoB; queued Frame 2 must be dropped cleanly.
            project.FeedbackVehicleBindings[0].LocomotiveId = locoB.Id;
            await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        }
        finally
        {
            releaseFirstObservation.Set();
        }

        await firstEmit.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task Z21_DisconnectSplittingTwoExplicitSourcesMappedToSameLogicalInPort_DeduplicatesStationaryReconnectCount()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedLogicalSplitProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-first",
                    Name = "Z21 First",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-second",
                    Name = "Z21 Second",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 2, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        var splitOnce = false;
        counters.Counted += (_, obs) =>
        {
            if (!splitOnce && obs.InPort == 2)
            {
                splitOnce = true;
                z21.MarkFeedbackReconnectPending();
            }
        };

        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task MultiChannelSourceWithOneCollidingPort_KeepsNonCollidingChannelsActiveWhileReportingFault()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 4, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedRfidFeedbackSource? rfid = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])
            [
                new CapturingProvider(rfidProvider, s => rfid = (SimulatedRfidFeedbackSource)s),
                camProvider
            ]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "PartialCollisionProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-multi",
                    Name = "Multi Reader",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "CH-OK", InPort = 1, AllowSharedInPort = false },
                        new FeedbackPortMapping { TechnicalChannel = "CH-COLLIDE", InPort = 2, AllowSharedInPort = false }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-other",
                    Name = "Cam Other",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z-2", InPort = 2, AllowSharedInPort = false }]
                }
            ]
        }).ConfigureAwait(false);

        var statuses = counters.GetSourceStatuses().ToDictionary(s => s.SourceInstanceId);
        rfid!.SubmitTagRead("CH-OK", "TAG-1", sequence: 1);
        rfid.SubmitTagRead("CH-COLLIDE", "TAG-2", sequence: 2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(statuses["rfid-multi"].State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(statuses["rfid-multi"].ErrorCode, Is.EqualTo("feedback.shared_inport_collision"));
            Assert.That(statuses["cam-other"].ErrorCode, Is.EqualTo("feedback.shared_inport_collision"));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL), "Valid non-colliding channel must stay active.");
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.Zero, "Colliding channel must remain suppressed.");
        }
    }

    [Test]
    public static async Task ConfigureProjectSourcesAsync_CancelledAfterCommit_StillDisposesRetiredSources()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var oldSource = new ControllableSource("src-old", FeedbackSourceType.Rfid);
        using var newSource = new ControllableSource("src-new", FeedbackSourceType.Rfid);
        using var cts = new CancellationTokenSource();
        var cancellingProvider = new Mock<IFeedbackSourceProvider>();
        cancellingProvider.SetupGet(p => p.ProviderKey).Returns("prov-cancel");
        cancellingProvider.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Rfid);
        cancellingProvider.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig _) =>
            {
                cts.Cancel();
                return newSource;
            });

        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])
            [
                new SingleSourceProvider("prov-old", FeedbackSourceType.Rfid, oldSource),
                cancellingProvider.Object
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "Initial",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-old",
                    Name = "Old",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-old",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "Updated",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-new",
                    Name = "New",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-cancel",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        }, cts.Token).ConfigureAwait(false);

        Assert.That(oldSource.Disposed, Is.True);
    }

    [Test]
    public static async Task UpdateVehicleBindings_ThrowsOnRetainedSource_QuarantinesFailingSourceWithoutBreakingSiblings()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var failingSource = new ControllableSource("src-bad-bindings", FeedbackSourceType.Rfid) { ThrowOnUpdateBindings = true };
        using var healthySource = new ControllableSource("src-good-bindings", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])
            [
                new SingleSourceProvider("prov-bad", FeedbackSourceType.Rfid, failingSource),
                new SingleSourceProvider("prov-good", FeedbackSourceType.Rfid, healthySource)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "BindingUpdateFaultProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-bad-bindings",
                    Name = "Bad Bindings Source",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-bad",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-good-bindings",
                    Name = "Good Bindings Source",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-good",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "B", InPort = 2 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);

        failingSource.EmitObservation(1);
        healthySource.EmitObservation(2);

        var statuses = counters.GetSourceStatuses().ToDictionary(s => s.SourceInstanceId);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(failingSource.Disposed, Is.True);
            Assert.That(statuses["src-bad-bindings"].State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(statuses["src-bad-bindings"].ErrorCode, Is.EqualTo("feedback.provider_binding_update_failed"));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
            Assert.That(statuses["src-good-bindings"].State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
        }
    }

    [TestCase(false, TestName = "{m}(load_succeeds)")]
    [TestCase(true, TestName = "{m}(load_fails)")]
    public static async Task PreLoadBufferedObservation_SupersededByBindingEdit_IsRejectedOnReplayAndLoadFailure(bool failLoad)
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 5, 0, 0, TimeSpan.Zero));
        var rfidProvider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        SimulatedRfidFeedbackSource? rfid = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(rfidProvider, s => rfid = (SimulatedRfidFeedbackSource)s)]);
        var blockingStore = new BlockingLoadStore();
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(blockingStore), eventBus);

        var oldLocoId = Guid.NewGuid();
        var newLocoId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var oldBinding = new FeedbackVehicleBinding
        {
            SourceType = FeedbackSourceType.Rfid,
            RawIdentifier = "TAG-99",
            LocomotiveId = oldLocoId
        };
        var sourceDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "rfid-preload",
            Name = "Preload RFID",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
            CoalescingWindowMilliseconds = 0,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
        };

        var locomotives = new List<Locomotive>
        {
            new() { Id = oldLocoId, Name = "Loco Old" },
            new() { Id = newLocoId, Name = "Loco New" }
        };
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectId,
            Name = "PreloadBindingProject",
            Locomotives = locomotives,
            FeedbackSources = [sourceDef],
            FeedbackVehicleBindings = [oldBinding]
        }).ConfigureAwait(false);

        var receivedEvents = new List<FeedbackReceivedEvent>();
        var countedObservations = new List<FeedbackCountedObservation>();
        eventBus.Subscribe<FeedbackReceivedEvent>(e => receivedEvents.Add(e));
        counters.Counted += (_, obs) => countedObservations.Add(obs);

        var loadTask = counters.TryInitializeAsync();
        await blockingStore.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Buffer observation resolved against the old locomotive binding while the store is still loading.
        rfid!.SubmitTagRead("ANT-1", "TAG-99", sequence: 1);

        // Edit the locomotive binding while still loading; retains the source and advances ExpectedBindingRevision.
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectId,
            Name = "PreloadBindingProject",
            Locomotives = locomotives,
            FeedbackSources = [sourceDef],
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    SourceType = FeedbackSourceType.Rfid,
                    RawIdentifier = "TAG-99",
                    LocomotiveId = newLocoId
                }
            ]
        }).ConfigureAwait(false);

        if (failLoad)
        {
            blockingStore.FailLoad(new IOException("Simulated store read failure"));
            Assert.That(await loadTask.ConfigureAwait(false), Is.False);
        }
        else
        {
            blockingStore.CompleteLoad(new Dictionary<uint, ulong>());
            Assert.That(await loadTask.ConfigureAwait(false), Is.True);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(countedObservations, Is.Empty, "Buffered observation from superseded binding must not count.");
            Assert.That(receivedEvents, Is.Empty, "Buffered observation from superseded binding must not emit bus events.");
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task OccupancyReportedDuringInterlockingActivation_IsReplayedAfterActivateWithoutRecounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 5, 5, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var projectId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        var project = new Project
        {
            Id = projectId,
            Name = "ActivationGapProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-gap",
                    Name = "Gap Camera",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ZONE-1", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition
            {
                Blocks =
                [
                    new BlockDefinition
                    {
                        Id = blockId,
                        Name = "B1",
                        FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                    }
                ]
            }
        };

        var work = counters.BeginProjectSourceUpdate(project, seedRetainedOccupancy: true);

        // Camera reports occupied BEFORE ActivateAsync resets InterlockingRuntimeService state.
        camera!.SubmitDetection("ZONE-1", (string[])["LOC-1"], sequence: 1);

        await interlocking.ActivateAsync(project.Interlocking, projectId).ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[blockId].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        await counters.CompleteProjectSourceUpdateAsync(work, publishSnapshot: false).ConfigureAwait(false);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockId].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task MovedPortCollision_OnMultiChannelSource_RefreshesRetainedMappingsAndFaultMessage()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 5, 10, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        using var camOther = new ControllableSource("cam-other", FeedbackSourceType.Camera);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])
            [
                camProvider,
                new SingleSourceProvider("prov-other", FeedbackSourceType.Camera, camOther)
            ]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block2Id = Guid.NewGuid();
        var interlockingDef = new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }]
                }
            ]
        };
        await interlocking.ActivateAsync(interlockingDef).ConfigureAwait(false);

        var multiDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam-multi",
            Name = "Multi Cam",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings =
            [
                new FeedbackPortMapping { TechnicalChannel = "Z-1", InPort = 1, AllowSharedInPort = false },
                new FeedbackPortMapping { TechnicalChannel = "Z-3", InPort = 2, AllowSharedInPort = false }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CollisionMoveProject",
            FeedbackSources =
            [
                multiDef,
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-other",
                    Name = "Other Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "prov-other",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "B", InPort = 2, AllowSharedInPort = false }]
                }
            ]
        }).ConfigureAwait(false);

        var beforeFault = counters.GetSourceStatuses().Single(s => s.SourceInstanceId == "cam-multi");
        Assert.That(beforeFault.ErrorMessage, Does.Contain("2"));

        // Move collision on cam-multi from InPort 2 to InPort 3; healthy mapping moves to Z-1 -> InPort 1 stays same active port!
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "CollisionMoveProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-multi",
                    Name = "Multi Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "Z-1", InPort = 1, AllowSharedInPort = false },
                        new FeedbackPortMapping { TechnicalChannel = "Z-3", InPort = 3, AllowSharedInPort = false }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-other",
                    Name = "Other Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "prov-other",
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "B2", InPort = 2, AllowSharedInPort = false },
                        new FeedbackPortMapping { TechnicalChannel = "B3", InPort = 3, AllowSharedInPort = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        // Now cam-other alone owns InPort 2 and should be able to confirm InPort 2 Free.
        camOther.EmitOccupancy(2, isOccupied: false, channel: "B2");
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        var afterFault = counters.GetSourceStatuses().Single(s => s.SourceInstanceId == "cam-multi");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(afterFault.ErrorCode, Is.EqualTo("feedback.shared_inport_collision"));
            Assert.That(afterFault.ErrorMessage, Does.Contain("3"));
            Assert.That(afterFault.ErrorMessage, Does.Not.Contain(" 2 "));
            Assert.That(interlocking.Current.Blocks[block2Id].Occupancy, Is.EqualTo(BlockOccupancy.Free));
        }
    }

    [Test]
    public static async Task Z21OccupancyCountedObservation_RemainsCurrentAcrossVehicleBindingUpdate()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var projectId = Guid.NewGuid();
        var baseProject = new Project
        {
            Id = projectId,
            Name = "Z21AcrossBindingEdit",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-main",
                    Name = "Main R-BUS",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 5 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(baseProject).ConfigureAwait(false);

        FeedbackCountedObservation? z21Counted = null;
        counters.Counted += (_, obs) =>
        {
            if (obs.InPort == 5)
            {
                z21Counted = obs;
            }
        };

        RaiseZ21Received(z21, new FeedbackResult(Z21Packets.RBusFeedbackInPort5, 5));
        Assert.That(z21Counted, Is.Not.Null);
        Assert.That(z21Counted!.RequiresVehicleBindingMatch, Is.False);

        // Routine edit changing only FeedbackVehicleBindings must NOT invalidate already-counted Z21 triggers.
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectId,
            Name = "Z21AcrossBindingEdit",
            FeedbackSources = baseProject.FeedbackSources,
            FeedbackVehicleBindings =
            [
                new FeedbackVehicleBinding
                {
                    SourceType = FeedbackSourceType.Rfid,
                    RawIdentifier = "TAG-NEW",
                    LocomotiveId = Guid.NewGuid()
                }
            ]
        }).ConfigureAwait(false);

        Assert.That(counters.IsCurrent(z21Counted), Is.True);
    }

    [Test]
    public static async Task DefaultZ21FeedbackPointsShrinkAndExpand_RestoresConfirmedClearState()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 6);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block5Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block5Id,
                    Name = "B5",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project { Name = "DefaultClearRestore" }).ConfigureAwait(false);
        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);

        // R-BUS group 0 reports port 5 occupied, then clear (so group 0 is confirmed clear on InPort 5).
        byte[] allClearGroup0 = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        udp.RaiseReceived(allClearGroup0);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        // Lower CountOfFeedbackPoints below 5 (invalidating port 5 -> Unknown), then raise back to 6.
        settings.Counter.CountOfFeedbackPoints = 4;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 6;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);
    }

    [Test]
    public static async Task CanceledProjectSwitchDuringFlush_ReplaysOccupancyObservedWhileSwitching()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 6, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storeA = new BlockingSaveStoreWithSignal(flushStarted, flushGate.Task);
        using var counters = new InPortCounterService(
            composer,
            settings,
            timeProvider,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(_ => storeA),
            eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        var projectA = new Project
        {
            Id = projectAId,
            Name = "SwitchAbortA",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-a",
                    Name = "Cam A",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z-1", InPort = 1 }]
                }
            ]
        };

        await counters.SelectProjectAsync(projectAId).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = blockId,
                    Name = "B1",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        // Start clear, then trigger an initial count so FlushAsync waits on storeA.SaveAsync.
        camera!.SubmitDetection("Z-1", Array.Empty<string>(), sequence: 1, isPresent: false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);
        camera.SubmitDetection("Z-1", (string[])["LOC-1"], sequence: 2);
        await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        camera.SubmitDetection("Z-1", Array.Empty<string>(), sequence: 3, isPresent: false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        using var switchCts = new CancellationTokenSource();
        var switchTask = counters.SelectProjectAsync(projectBId, switchCts.Token);

        // Train re-enters while _switchingProject == true, then the switch is canceled.
        camera.SubmitDetection("Z-1", (string[])["LOC-1"], sequence: 4);
        await switchCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await switchTask.ConfigureAwait(false);
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            flushGate.TrySetResult();
        }

        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
    }

    [Test]
    public static async Task PreHandshakeRBusDisconnect_InvalidatesClearOccupancyInInterlocking()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block5Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block5Id,
                    Name = "B5",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "PreHandshakeProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-explicit",
                    Name = "Explicit Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 5 }]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        Assert.That(z21.IsConnected, Is.False);

        // Pre-handshake R-BUS group report marks port 5 Clear -> Block Free without ever confirming IsConnected.
        byte[] allClearGroup0 = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        udp.RaiseReceived(allClearGroup0);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        await z21.DisconnectAsync().ConfigureAwait(false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);
    }

    [Test]
    public static async Task ConcurrentSnapshotPublishDuringProjectSwitch_NeverPairsOldProjectIdWithNewSources()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var blockingStoreB = new BlockingLoadStore();
        var memoryStoreA = new InMemoryCounterStore();
        using var counters = TestRuntimes.Counters(
            z21.Object,
            settings,
            eventBus: eventBus,
            projectStoreFactory: id => id == projectBId ? blockingStoreB : memoryStoreA);
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus });

        var publishedSnapshots = new System.Collections.Concurrent.ConcurrentQueue<MobaRuntimeSnapshot>();
        eventBus.Subscribe<RuntimeSnapshotChangedEvent>(e => publishedSnapshots.Enqueue(e.Snapshot));

        await runtime.ActivateProjectAsync(new Project
        {
            Id = projectAId,
            Name = "Project A",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-a",
                    Name = "Cam A",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var switchTask = runtime.ActivateProjectAsync(new Project
        {
            Id = projectBId,
            Name = "Project B",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-b",
                    Name = "Cam B",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2 }]
                }
            ]
        });

        await blockingStoreB.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        RaiseZ21Connected(z21, true);

        blockingStoreB.CompleteLoad(new Dictionary<uint, ulong>());
        await switchTask.ConfigureAwait(false);

        Assert.That(
            publishedSnapshots.Where(s => s.ProjectId == projectAId),
            Has.All.Matches<MobaRuntimeSnapshot>(s =>
                s is not null
                && s.FeedbackSources.Count > 0
                && s.FeedbackSources.All(src => src.SourceInstanceId == "cam-a")),
            "No published snapshot may pair Project A's ID with non-A sources or empty switched modules.");
    }

    [Test]
    public static void SimulatedCamera_InterleavedExplicitPassIdsPastCoalescingWindow_SuppressesUntilDeparture()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 6, 10, 0, TimeSpan.Zero));
        var config = new FeedbackSourceConfig(
            "cam-multi-train",
            "Multi Train Cam",
            FeedbackSourceType.Camera,
            SimulatedCameraFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "ZONE-1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromMilliseconds(500),
            "fp");
        using var cam = new SimulatedCameraFeedbackSource(config, clock);
        var observations = new List<FeedbackRawObservation>();
        cam.ObservationProduced += observations.Add;

        cam.SubmitDetection("ZONE-1", (string[])["L1"], sequence: 1, passId: "pass-A");
        cam.SubmitDetection("ZONE-1", (string[])["L2"], sequence: 2, passId: "pass-B");

        clock.Advance(TimeSpan.FromSeconds(2));
        cam.SubmitDetection("ZONE-1", (string[])["L1"], sequence: 3, passId: "pass-A");

        Assert.That(observations, Has.Count.EqualTo(2));

        cam.ReportDeparture("ZONE-1");
        cam.SubmitDetection("ZONE-1", (string[])["L1"], sequence: 4, passId: "pass-A");

        Assert.That(observations, Has.Count.EqualTo(3));
    }

    [Test]
    public static async Task ArrivalAndDepartureSharingCallerCorrelationId_BothUpdateInterlockingBlockState()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 6, 15, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var blockId = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = blockId,
                    Name = "B1",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedPassCorrelationProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-pass",
                    Name = "Pass Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var passCorrelationId = Guid.NewGuid();
        camera!.SubmitDetection("Z1", (string[])["L1"], sequence: 1, correlationId: passCorrelationId);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        camera.ReportDeparture("Z1", correlationId: passCorrelationId);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        camera.SubmitDetection("Z1", (string[])["L1"], sequence: 2, correlationId: passCorrelationId);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
    }

    [Test]
    public static async Task PartialCollisionFault_RemainsVisibleWhenSourceIsDisconnected()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(false);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SimulatedRfidFeedbackSourceProvider(TimeProvider.System)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "DisconnectedCollisionProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-multi",
                    Name = "Z21 Multi",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1, AllowSharedInPort = false },
                        new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2, AllowSharedInPort = false }
                    ]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-other",
                    Name = "RFID Other",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT", InPort = 2, AllowSharedInPort = false }]
                }
            ]
        }).ConfigureAwait(false);

        var z21Status = counters.GetSourceStatuses().Single(s => s.SourceInstanceId == "z21-multi");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(z21Status.State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(z21Status.ErrorCode, Is.EqualTo("feedback.shared_inport_collision"));
            Assert.That(z21Status.ErrorMessage, Does.Contain("2"));
        }
    }

    [Test]
    public static void SimulateFeedback_SupportsLogicalInPortAbove512WithinConfiguredInventory()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 600);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        counters.SimulateFeedback(513);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 513).Count, Is.EqualTo(1UL));
            Assert.Throws<ArgumentOutOfRangeException>(() => counters.SimulateFeedback(601));
        }
    }

    [Test]
    public static async Task CanceledProjectSwitchDuringFlush_ReplaysSoleDetectorInvalidation()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 7, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storeA = new BlockingSaveStoreWithSignal(flushStarted, flushGate.Task);
        using var counters = new InPortCounterService(
            composer,
            settings,
            timeProvider,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(_ => storeA),
            eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        await counters.SelectProjectAsync(projectAId).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectAId,
            Name = "FaultDuringAbortA",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-a",
                    Name = "Cam A",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z-1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = blockId,
                    Name = "B1",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }]
                }
            ]
        }).ConfigureAwait(false);

        camera!.SubmitDetection("Z-1", Array.Empty<string>(), sequence: 1, isPresent: false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        // Trigger one save so FlushAsync waits, leaving the sole detector clear.
        camera.SubmitDetection("Z-1", (string[])["L1"], sequence: 2);
        await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        camera.SubmitDetection("Z-1", Array.Empty<string>(), sequence: 3, isPresent: false);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        using var switchCts = new CancellationTokenSource();
        var switchTask = counters.SelectProjectAsync(projectBId, switchCts.Token);

        // Sole detector faults while _switchingProject == true (removing its clear contributor), then switch aborts.
        camera.SetHealth(FeedbackSourceConnectionState.Faulted, "cam.lost", "Disconnected");
        await switchCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await switchTask.ConfigureAwait(false);
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            flushGate.TrySetResult();
        }

        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);
    }

    [Test]
    public static async Task SimulatedCamera_DisconnectAndReconnectBeforeFreshFrame_DoesNotSeedStaleOccupancyOnInventoryExpand()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 3);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 7, 5, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block2Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "StaleReconnectSeedProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-seed",
                    Name = "Seed Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        camera!.SubmitDetection("Z2", (string[])["L1"], sequence: 1);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        // Shrink inventory invalidating port 2, disconnect, then reconnect WITHOUT fresh camera frame.
        settings.Counter.CountOfFeedbackPoints = 1;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        camera.SetHealth(FeedbackSourceConnectionState.Disconnected);
        camera.SetHealth(FeedbackSourceConnectionState.Connected);

        settings.Counter.CountOfFeedbackPoints = 3;
        await interlocking.WhenIdleAsync().ConfigureAwait(false);
        Assert.That(interlocking.Current.Blocks[block2Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // Fresh frame on the new connection confirms occupancy again.
        camera.SubmitDetection("Z2", (string[])["L1"], sequence: 2, isReconnectSnapshot: true);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
    }

    [Test]
    public static async Task ActivateProjectAsync_WhenInterlockingActivationThrows_StillDisposesRetiredSources()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var oldSource = new ControllableSource("src-old", FeedbackSourceType.Rfid);
        using var newSource = new ControllableSource("src-new", FeedbackSourceType.Rfid);
        var callCount = 0;
        var providerMock = new Mock<IFeedbackSourceProvider>();
        providerMock.SetupGet(p => p.ProviderKey).Returns("prov-swap");
        providerMock.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Rfid);
        providerMock.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig _) => Interlocked.Increment(ref callCount) == 1 ? oldSource : newSource);

        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[providerMock.Object]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new Mock<IInterlockingRuntime>();
        interlocking.SetupSequence(i => i.ActivateAsync(It.IsAny<InterlockingDefinition>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask)
            .ThrowsAsync(new InvalidOperationException("Simulated interlocking activation failure"));

        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions
            {
                Settings = settings,
                EventBus = eventBus,
                InterlockingRuntime = interlocking.Object
            });

        var projectId = Guid.NewGuid();
        await runtime.ActivateProjectAsync(new Project
        {
            Id = projectId,
            Name = "InterlockingFailProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-1",
                    Name = "S1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-swap",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        try
        {
            await runtime.ActivateProjectAsync(new Project
            {
                Id = projectId,
                Name = "InterlockingFailProject",
                FeedbackSources =
                [
                    new FeedbackSourceDefinition
                    {
                        SourceInstanceId = "src-1",
                        Name = "S1 Updated",
                        SourceType = FeedbackSourceType.Rfid,
                        ProviderKey = "prov-swap",
                        PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 2 }]
                    }
                ]
            }).ConfigureAwait(false);
            Assert.Fail("Expected InvalidOperationException");
        }
        catch (InvalidOperationException)
        {
        }

        Assert.That(oldSource.Disposed, Is.True);
    }

    [Test]
    public static async Task PreQueuedOccupiedTransition_SupersededBySwitchAbort_IsReplayedOnAbort()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storeA = new BlockingSaveStoreWithSignal(flushStarted, flushGate.Task);
        using var counters = new InPortCounterService(
            composer,
            settings,
            TimeProvider.System,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(_ => storeA),
            eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var block5Id = Guid.NewGuid();
        await counters.SelectProjectAsync(projectAId).ConfigureAwait(false);
        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectAId,
            Name = "QueuedAbortProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-queued-abort",
                    Name = "Z21 Abort",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "5", InPort = 5 }]
                }
            ]
        }).ConfigureAwait(false);
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block5Id,
                    Name = "B5",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        byte[] allClearGroup0 = [0x0F, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] serialReply = [0x08, 0x00, 0x10, 0x00, 0x01, 0x00, 0x00, 0x00];

        // Establish initial clear state on port 5, plus trigger one save for FlushAsync.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        udp.RaiseReceived(allClearGroup0);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        // Hold Z21EventPipeline on Z21ConnectionEstablishedEvent so the next R-BUS occupied event sits queued on Z21EventPipeline.
        using var pipelineHold = new ManualResetEventSlim(false);
        using var pipelineEntered = new ManualResetEventSlim(false);
        eventBus.Subscribe<Z21ConnectionEstablishedEvent>(_ =>
        {
            pipelineEntered.Set();
            pipelineHold.Wait(TimeSpan.FromSeconds(5));
        });
        udp.RaiseReceived(serialReply);
        Assert.That(pipelineEntered.Wait(TimeSpan.FromSeconds(5)), Is.True);

        // Queue occupied transition into Z21EventPipeline while _switchingProject is still false.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        using var switchCts = new CancellationTokenSource();
        var switchTask = counters.SelectProjectAsync(projectBId, switchCts.Token);

        // Release Z21EventPipeline while _switchingProject == true (IsBusDispatchCurrent suppresses it).
        pipelineHold.Set();
        await Task.Delay(50).ConfigureAwait(false);

        // Abort switch; the suppressed pre-queued occupied transition must be replayed.
        await switchCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await switchTask.ConfigureAwait(false);
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            flushGate.TrySetResult();
        }

        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
    }

    [Test]
    public static async Task RecreatedRuntimeWhileZ21Disconnected_DoesNotRecountStationaryRBusInputOnReconnect()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var store = new InMemoryCounterStore();

        var firstComposer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using (var firstCounters = new InPortCounterService(
            firstComposer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(store), eventBus))
        {
            await firstCounters.InitializeAsync().ConfigureAwait(false);
            await firstCounters.ConfigureProjectSourcesAsync(new Project { Name = "Runtime1" }).ConfigureAwait(false);
            await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
            udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
            Assert.That(firstCounters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));
            await z21.DisconnectAsync().ConfigureAwait(false);
        }

        var secondComposer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        using var secondCounters = new InPortCounterService(
            secondComposer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(store), eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        var block5Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block5Id,
                    Name = "B5",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 5, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        await secondCounters.InitializeAsync().ConfigureAwait(false);
        await secondCounters.ConfigureProjectSourcesAsync(new Project { Name = "Runtime2" }).ConfigureAwait(false);

        await z21.ConnectAsync(System.Net.IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);

        await WaitUntilAsync(() => interlocking.Current.Blocks[block5Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        Assert.That(secondCounters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task LoadSavedCountsDuringMobileSwitch_DoesNotPublishNewProjectCountsUnderEmptyProjectId()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var storeA = new InMemoryCounterStore();
        var blockingStoreB = new BlockingLoadStore();
        using var counters = TestRuntimes.Counters(
            z21.Object,
            settings,
            eventBus: eventBus,
            projectStoreFactory: id => id == projectBId ? blockingStoreB : storeA);
        using var runtime = TestRuntimes.Create(
            z21.Object,
            counters,
            new TestRuntimeOptions { Settings = settings, EventBus = eventBus });

        var published = new System.Collections.Concurrent.ConcurrentQueue<MobaRuntimeSnapshot>();
        eventBus.Subscribe<RuntimeSnapshotChangedEvent>(e => published.Enqueue(e.Snapshot));

        await runtime.ActivateProjectAsync(new Project { Id = projectAId, Name = "Project A" }).ConfigureAwait(false);

        var switchTask = runtime.ActivateProjectAsync(new Project { Id = projectBId, Name = "Project B" });
        await blockingStoreB.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Completing store B load fires SnapshotChanged BEFORE ActivateProjectCoreAsync installs Project B's context.
        blockingStoreB.CompleteLoad(new Dictionary<uint, ulong> { [1] = 42 });
        await switchTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                published.Where(s => s.ProjectId == Guid.Empty),
                Has.All.Matches<MobaRuntimeSnapshot>(s => s is not null && s.InPortCounters.All(c => c.Count == 0)),
                "Persisted counts from Project B must never publish under Guid.Empty before Project B's context is active.");
            Assert.That(runtime.Current.ProjectId, Is.EqualTo(projectBId));
            Assert.That(runtime.Current.InPortCounters.Single(c => c.InPort == 1).Count, Is.EqualTo(42UL));
        }
    }

    [Test]
    public static async Task CustomVehicleAwareProvider_PreLoadBufferedObservation_SupersededByBindingEdit_IsRejected()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var customSource = new ControllableSource("custom-rfid", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-custom-rfid", FeedbackSourceType.Rfid, customSource)]);
        var blockingStore = new BlockingLoadStore();
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(blockingStore), eventBus);

        var oldLocoId = Guid.NewGuid();
        var newLocoId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var locomotives = new List<Locomotive>
        {
            new() { Id = oldLocoId, Name = "Loco 1" },
            new() { Id = newLocoId, Name = "Loco 2" }
        };
        var sourceDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = "custom-rfid",
            Name = "Custom RFID",
            SourceType = FeedbackSourceType.Rfid,
            ProviderKey = "prov-custom-rfid",
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "CH1", InPort = 1 }]
        };

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectId,
            Name = "CustomPreloadBinding",
            Locomotives = locomotives,
            FeedbackSources = [sourceDef],
            FeedbackVehicleBindings = [new FeedbackVehicleBinding { SourceType = FeedbackSourceType.Rfid, RawIdentifier = "T1", LocomotiveId = oldLocoId }]
        }).ConfigureAwait(false);

        var loadTask = counters.TryInitializeAsync();
        await blockingStore.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Emit observation from custom (non-SimulatedFeedbackSourceBase) vehicle-aware source while loading.
        customSource.EmitObservation(1, FeedbackVehicleIdentity.Known(oldLocoId));

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Id = projectId,
            Name = "CustomPreloadBinding",
            Locomotives = locomotives,
            FeedbackSources = [sourceDef],
            FeedbackVehicleBindings = [new FeedbackVehicleBinding { SourceType = FeedbackSourceType.Rfid, RawIdentifier = "T1", LocomotiveId = newLocoId }]
        }).ConfigureAwait(false);

        blockingStore.CompleteLoad(new Dictionary<uint, ulong>());
        var loaded = await loadTask.ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(loaded, Is.True);
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task ActivateProjectAsync_WhenJourneyCreationThrows_PreservesRunningProjectAndSources()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var oldSource = new ControllableSource("src-old", FeedbackSourceType.Rfid);
        using var newSource = new ControllableSource("src-new", FeedbackSourceType.Rfid);
        var providerCalls = 0;
        var providerMock = new Mock<IFeedbackSourceProvider>();
        providerMock.SetupGet(p => p.ProviderKey).Returns("prov-journey-fail");
        providerMock.SetupGet(p => p.SourceType).Returns(FeedbackSourceType.Rfid);
        providerMock.Setup(p => p.Create(It.IsAny<FeedbackSourceConfig>()))
            .Returns((FeedbackSourceConfig _) => Interlocked.Increment(ref providerCalls) == 1 ? oldSource : newSource);

        var composer = new FeedbackSourceComposer(z21.Object, settings, (IFeedbackSourceProvider[])[providerMock.Object]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var loggerCalls = 0;
        var loggerFactoryMock = new Mock<Microsoft.Extensions.Logging.ILoggerFactory>();
        loggerFactoryMock.Setup(f => f.CreateLogger(It.IsAny<string>()))
            .Returns((string _) => Interlocked.Increment(ref loggerCalls) == 1
                ? NullLogger.Instance
                : throw new InvalidOperationException("Simulated journey creation failure"));

        var workflowId = Guid.NewGuid();
        var station1 = new Station { Name = "S1" };
        var station2 = new Station { Name = "S2" };
        var feedbackEvaluated = 0;
        eventBus.Subscribe<JourneyRuntimeTransitionEvent>(e =>
        {
            if (e.Kind == JourneyRuntimeTransitionKind.FeedbackAccepted && e.InPort == 1)
            {
                Interlocked.Increment(ref feedbackEvaluated);
            }
        });
        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            loggerFactoryMock.Object);

        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var projectId = Guid.NewGuid();
        var journey = new Journey
        {
            Name = "J1",
            IsActive = true,
            Stations = [station1, station2],
            EventPlan = new JourneyEventPlan
            {
                Events = [new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflowId, Enabled = true }]
            }
        };
        await runtime.ActivateProjectAsync(new Project
        {
            Id = projectId,
            Name = "JourneyFailProject",
            Workflows = [new Workflow { Id = workflowId, Name = "W1" }],
            Journeys = [journey],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-j",
                    Name = "J1",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-journey-fail",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        try
        {
            await runtime.ActivateProjectAsync(new Project
            {
                Id = projectId,
                Name = "JourneyFailProject",
                Workflows = [new Workflow { Id = workflowId, Name = "W1" }],
                Journeys = [journey],
                FeedbackSources =
                [
                    new FeedbackSourceDefinition
                    {
                        SourceInstanceId = "src-j",
                        Name = "J1 Updated",
                        SourceType = FeedbackSourceType.Rfid,
                        ProviderKey = "prov-journey-fail",
                        PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 2 }]
                    }
                ]
            }).ConfigureAwait(false);
            Assert.Fail("Expected InvalidOperationException");
        }
        catch (InvalidOperationException)
        {
        }

        // Running project and sources must remain alive and continue evaluating feedback.
        oldSource.EmitObservation(1);
        await WaitUntilAsync(() => Volatile.Read(ref feedbackEvaluated) == 1).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(oldSource.Disposed, Is.False);
            Assert.That(runtime.Current.ProjectId, Is.EqualTo(projectId));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task SharedPort_RejectedZ21QueueDispatch_PreservesCameraOccupancyAndReconcilesState()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var rejectZ21Queue = false;
        var baseComposer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        var composer = new DispatchOverrideComposer(
            baseComposer,
            sourceId => string.Equals(sourceId, "z21-shared", StringComparison.Ordinal)
                ? dispatch =>
                {
                    if (rejectZ21Queue)
                    {
                        return false;
                    }

                    _ = Task.Run(dispatch);
                    return true;
                }
            : null);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block1Id = Guid.NewGuid();
        var block2Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block1Id,
                    Name = "B1",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                },
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "SharedQueueReject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-shared",
                    Name = "Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1, AllowSharedInPort = true }]
                },
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-shared",
                    Name = "Z21",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1, AllowSharedInPort = true }]
                }
            ]
        }).ConfigureAwait(false);

        // Hold _pendingCounts worker thread busy on an unrelated InPort 2 event while InPort 1 updates queue.
        var barrierEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseBarrier = new ManualResetEventSlim();
        eventBus.Subscribe<FeedbackReceivedEvent>(e =>
        {
            if (e.InPort == 2)
            {
                barrierEntered.TrySetResult();
                releaseBarrier.Wait(TimeSpan.FromSeconds(5));
            }
        });

        try
        {
            var holdTask = Task.Run(() => counters.SimulateFeedback(2));
            await barrierEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            // Camera emits Occupied on shared InPort 1 while _pendingCounts worker is blocked,
            // then Z21 queue rejects an Occupied transition for the same port.
            camera!.SubmitDetection("Z1", (string[])["L1"], sequence: 1);
            rejectZ21Queue = true;
            RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x01], 1));
            releaseBarrier.Set();
            await holdTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

            await WaitUntilAsync(() => interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        }
        finally
        {
            releaseBarrier.Set();
        }
    }

    [Test]
    public static async Task InventoryShrunkDuringAbortedProjectSwitch_InvalidatesRemovedPortOnAbort()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 3);
        var switchSaveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var switchReleaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var projectAId = Guid.NewGuid();
        var projectBId = Guid.NewGuid();
        var blockingStoreA = new BlockingSaveStoreWithSignal(switchSaveStarted, switchReleaseSave.Task);
        var storeB = new InMemoryCounterStore();

        var switchComposer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var switchCounters = new InPortCounterService(
            switchComposer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => id == projectAId ? blockingStoreA : storeB), eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block2Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        using var switchCts = new CancellationTokenSource();
        await switchCounters.SelectProjectAsync(projectAId).ConfigureAwait(false);
        await switchCounters.ConfigureProjectSourcesAsync(new Project { Id = projectAId, Name = "ProjA" }).ConfigureAwait(false);
        switchCounters.Set(2, 1);
        await switchSaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        RaiseZ21Received(z21, new FeedbackResult([0x0F, 0x00, 0x80, 0x00, 0x00, 0x02], 2));
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        var switchTask = switchCounters.SelectProjectAsync(projectBId, switchCts.Token);
        settings.Counter.CountOfFeedbackPoints = 1;
        await switchCts.CancelAsync().ConfigureAwait(false);
        switchReleaseSave.TrySetResult();

        try
        {
            await switchTask.ConfigureAwait(false);
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
        }

        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);
    }

    [Test]
    public static async Task DesktopPreActivationSourceHealthChange_DoesNotPublishEmptyProjectSnapshot()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var source = new ControllableSource("pre-src", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-pre", FeedbackSourceType.Rfid, source)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var publishedSnapshots = new List<MobaRuntimeSnapshot>();
        eventBus.Subscribe<RuntimeSnapshotChangedEvent>(e => publishedSnapshots.Add(e.Snapshot));

        var project = new Project
        {
            Name = "DesktopPreActivate",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "pre-src",
                    Name = "Pre Source",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-pre",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(project).ConfigureAwait(false);
        source.SetHealth(FeedbackSourceConnectionState.Disconnected, "offline", "Disconnected before activation");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(publishedSnapshots.Where(s => s.ProjectId == Guid.Empty && s.FeedbackSources.Count > 0), Is.Empty);
            Assert.That(runtime.Current.FeedbackSources, Is.Empty);
        }
    }

    [Test]
    public static async Task DesktopTakeoverConnectedZ21_DuringCounterLoad_PreservesZ21FifoOrderWithTurnoutEvents()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await using var z21Lifetime = z21.ConfigureAwait(false);
        var settings = CreateSettings(countOfFeedbackPoints: 8);
        var composer = new FeedbackSourceComposer(z21, settings, Array.Empty<IFeedbackSourceProvider>());
        var blockingStore = new BlockingLoadStore();
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InStore(blockingStore), eventBus);

        var observedTypes = new List<string>();
        var feedbackCount = 0;
        var allObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        eventBus.Subscribe<FeedbackReceivedEvent>(e =>
        {
            Interlocked.Increment(ref feedbackCount);
            lock (observedTypes)
            {
                observedTypes.Add($"Feedback:{e.InPort}");
                if (observedTypes.Count >= 2)
                {
                    allObserved.TrySetResult();
                }
            }
        });
        eventBus.Subscribe<TurnoutInfoChangedEvent>(e =>
        {
            lock (observedTypes)
            {
                observedTypes.Add($"Turnout:{e.FunctionAddress}");
                if (observedTypes.Count >= 2)
                {
                    allObserved.TrySetResult();
                }
            }
        });

        var initTask = counters.TryInitializeAsync();
        await blockingStore.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Raise R-BUS activation before turnout packet while counter store load is still pending.
        udp.RaiseReceived(Z21Packets.RBusFeedbackInPort5);
        udp.RaiseReceived([0x09, 0x00, 0x40, 0x00, 0x43, 0x00, 0x04, 0x02, 0x45]);

        await allObserved.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        blockingStore.CompleteLoad(new Dictionary<uint, ulong> { [5] = 10 });
        await initTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await z21.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(observedTypes, Is.EqualTo((string[])["Feedback:5", "Turnout:4"]));
            Assert.That(feedbackCount, Is.EqualTo(1));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 5).Count, Is.EqualTo(11UL));
        }
    }

    private sealed class DispatchOverrideComposer(
        IFeedbackSourceComposer inner,
        Func<string, Func<Action, bool>?> dispatchResolver) : IFeedbackSourceComposer
    {
        public IReadOnlyList<FeedbackSourceBindingPlan> Compose(Project? project) =>
            inner.Compose(project)
                .Select(plan => dispatchResolver(plan.SourceInstanceId) is { } dispatcher
                    ? plan with { EnqueueBusDispatch = dispatcher }
                    : plan)
                .ToArray();
    }

    [Test]
    public static async Task ReactivateSameProject_RejectsStaleClearEventFromEarlierActivation()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);
        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            timeProvider,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = interlocking,
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var projectId = Guid.NewGuid();
        var blockId = Guid.NewGuid();
        var blockDef = new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = blockId,
                    Name = "B1",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        };

        await runtime.ActivateProjectAsync(new Project
        {
            Id = projectId,
            Name = "StaleActivationProj",
            Interlocking = blockDef,
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-1",
                    Name = "Cam 1",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        FeedbackStateChangedEvent? capturedClear = null;
        eventBus.Subscribe<FeedbackStateChangedEvent>(e =>
        {
            if (!e.IsActive && !e.IsInvalidated && e.InPort == 1)
            {
                capturedClear = e;
            }
        });

        camera!.SubmitDetection("Z1", (string[])["L1"], sequence: 1);
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        camera.ReportDeparture("Z1");
        await WaitUntilAsync(() => interlocking.Current.Blocks[blockId].Occupancy == BlockOccupancy.Free && capturedClear is not null).ConfigureAwait(false);

        // Reactivate the same project without the detector mapped to InPort 1; block must stay Unknown.
        await runtime.ActivateProjectAsync(new Project
        {
            Id = projectId,
            Name = "StaleActivationProj",
            Interlocking = blockDef,
            FeedbackSources = []
        }).ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[blockId].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // Replay the delayed Clear event from the earlier activation (same ProjectId, old ActivationRevision).
        eventBus.Publish(capturedClear!);
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        Assert.That(interlocking.Current.Blocks[blockId].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
    }

    [Test]
    public static void SimulatedRfid_ReconnectSnapshotAfterElapsedCoalescing_RestartsCoalescingForStationaryTag()
    {
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 11, 5, 0, TimeSpan.Zero));
        var provider = new SimulatedRfidFeedbackSourceProvider(timeProvider);
        using var rfid = (SimulatedRfidFeedbackSource)provider.Create(new FeedbackSourceConfig(
            "rfid-coalesce",
            "RFID Coalesce",
            FeedbackSourceType.Rfid,
            SimulatedRfidFeedbackSource.ProviderKeyName,
            (FeedbackPortMapping[])[new FeedbackPortMapping { TechnicalChannel = "reader-1", InPort = 1 }],
            Array.Empty<FeedbackVehicleBinding>(),
            TimeSpan.FromSeconds(10),
            "fp-rfid-coalesce"));

        var observations = new List<FeedbackRawObservation>();
        rfid.ObservationProduced += observations.Add;

        rfid.SubmitTagRead("reader-1", "TAG-42", sequence: 1);
        Assert.That(observations, Has.Count.EqualTo(1));

        rfid.SetHealth(FeedbackSourceConnectionState.Disconnected, "offline", "Disconnect");
        timeProvider.Advance(TimeSpan.FromSeconds(30));
        rfid.SetHealth(FeedbackSourceConnectionState.Connected);

        rfid.SubmitTagRead("reader-1", "TAG-42", sequence: 2, isReconnectSnapshot: true);
        rfid.SubmitTagRead("reader-1", "TAG-42", sequence: 3, isReconnectSnapshot: false);
        Assert.That(observations, Has.Count.EqualTo(1));

        timeProvider.Advance(TimeSpan.FromSeconds(11));
        rfid.SubmitTagRead("reader-1", "TAG-42", sequence: 4, isReconnectSnapshot: false);
        Assert.That(observations, Has.Count.EqualTo(2));
    }

    [Test]
    public static async Task ProjectRuntimeHost_ReplaceAsync_SnapshotsEditorListsBeforeAsyncHandoff()
    {
        var appBus = new EventBus(NullLogger<EventBus>.Instance);
        var registry = new Moba.Backend.Service.ProjectRuntimes.Z21ConnectionRegistry(
            () => new ForwardingEventBus(new EventBus(NullLogger<EventBus>.Instance), appBus),
            _ => Mock.Of<IZ21>());
        await using var registryLifetime = registry.ConfigureAwait(false);
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStore = true;
        var services = new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeServices
        {
            Settings = CreateSettings(countOfFeedbackPoints: 4),
            ActionExecutor = Mock.Of<IActionExecutor>(),
            WorkflowDependencies = new WorkflowServiceDependencies
            {
                Validator = Mock.Of<IWorkflowValidator>(),
                EffectPlanner = Mock.Of<IWorkflowEffectPlanner>(),
                EventBus = Mock.Of<IEventBus>(),
                TraceStore = Mock.Of<IWorkflowTraceStore>(),
                TimeProvider = TimeProvider.System,
                Logger = NullLogger<WorkflowService>.Instance
            },
            SharedExecutionContext = new ActionExecutionContext { Z21 = Mock.Of<IZ21>() },
            StopTransitionService = new JourneyStopTransitionService(),
            RuntimeStateStore = Mock.Of<IJourneyRuntimeStateStore>(),
            TimeProvider = TimeProvider.System,
            LoggerFactory = NullLoggerFactory.Instance,
            CounterPersistence = _ =>
            {
                if (firstStore)
                {
                    firstStore = false;
                    return InPortCounterPersistence.InStore(new BlockingSaveStoreWithSignal(saveStarted, releaseSave.Task));
                }

                return InPortCounterPersistence.InMemory;
            }
        };

        var host = new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeHost(
            new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeFactory(registry, services),
            NullLogger<Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeHost>.Instance,
            new Moba.Backend.Service.Validation.LocomotiveTrainReferenceAnalyzer());
        await using var hostLifetime = host.ConfigureAwait(false);

        var project = new Project
        {
            Name = "SnapshotBeforeAsync",
            Z21 = { IpAddress = "127.0.0.1" },
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "early-src",
                    Name = "Early Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        };

        await host.AddAsync(project).ConfigureAwait(false);
        host.Get(project.Id)!.Counters.Set(1, 2);
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Start ReplaceAsync; it blocks in RemoveCoreAsync flushing the first runtime's pending counter save.
        var replaceTask = host.ReplaceAsync(project);

        // Concurrent UI edit mutates the caller's Project lists while ReplaceAsync is awaiting teardown.
        var lateLoco = new Locomotive { Name = "LateEditLoco" };
        project.Locomotives.Add(lateLoco);
        project.FeedbackSources.Add(new FeedbackSourceDefinition
        {
            SourceInstanceId = "late-src",
            Name = "Late Cam",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2 }]
        });

        releaseSave.TrySetResult();
        await replaceTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var rebuilt = host.Get(project.Id)!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(rebuilt.Project, Is.SameAs(project));
            Assert.That(rebuilt.Runtime.Current.FeedbackSources.Select(s => s.SourceInstanceId), Is.EqualTo((string[])["early-src"]));
            Assert.That(rebuilt.Runtime.Current.LocomotiveFleet, Is.Empty);
        }
    }

    [Test]
    public static async Task DeactivateProjectAsync_RetiresNonZ21SourcesAndJourneyContext_PreventsPostDeselectionIncrementsAndWorkflows()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var nonZ21Source = new ControllableSource("rfid-mobile", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-rfid-mobile", FeedbackSourceType.Rfid, nonZ21Source)]);
        var projectId = Guid.NewGuid();
        var stores = new Dictionary<Guid, InMemoryCounterStore> { [projectId] = new() };
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => stores[id]), eventBus);

        var journeyTransitions = 0;
        eventBus.Subscribe<JourneyRuntimeTransitionEvent>(e =>
        {
            if (e.Kind == JourneyRuntimeTransitionKind.FeedbackAccepted)
            {
                Interlocked.Increment(ref journeyTransitions);
            }
        });

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var project = new Project
        {
            Id = projectId,
            Name = "MobileDeselect",
            Workflows = [new Workflow { Name = "W" }],
            Journeys =
            [
                new Journey
                {
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events =
                        [
                            new JourneyEvent { InPort = 1, Count = 1, Enabled = true },
                            new JourneyEvent { InPort = 1, Count = 2, Enabled = true }
                        ]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-mobile",
                    Name = "RFID Mobile",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-rfid-mobile",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        nonZ21Source.EmitObservation(1);
        await WaitUntilAsync(() => Volatile.Read(ref journeyTransitions) == 1).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));

        await runtime.DeactivateProjectAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nonZ21Source.Disposed, Is.True);
            Assert.That(runtime.Current.ProjectId, Is.EqualTo(Guid.Empty));
            Assert.That(runtime.Current.FeedbackSources, Is.Empty);
        }

        // Emitting again on the retired non-Z21 source must neither increment saved counts nor trigger journeys.
        nonZ21Source.EmitObservation(1);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref journeyTransitions), Is.EqualTo(1));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
            Assert.That((await stores[projectId].LoadAsync().ConfigureAwait(false))[1], Is.EqualTo(1UL));
        }
    }

    [Test]
    public static async Task Interlocking_DelayedZ21ConnectionLostEvent_DoesNotClearFreshOccupancyFromNewerConnectionEpoch()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(true);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var blockOldId = Guid.NewGuid();
        var blockFreshId = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = blockOldId,
                    Name = "OldEpochBlock",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                },
                new BlockDefinition
                {
                    Id = blockFreshId,
                    Name = "FreshEpochBlock",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        // Session 1 (epoch 1) marks blockOld Occupied; Session 2 (epoch 3) marks blockFresh Occupied ahead of delayed loss (epoch 2).
        eventBus.Publish(new FeedbackStateChangedEvent(
            1, IsActive: true, Guid.NewGuid(), IsZ21Backed: true, Z21ConnectionEpoch: 1));
        eventBus.Publish(new FeedbackStateChangedEvent(
            2, IsActive: true, Guid.NewGuid(), IsZ21Backed: true, Z21ConnectionEpoch: 3));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        // Delayed Z21ConnectionLostEvent from the disconnect at epoch 2 arrives after epoch 3 occupancy.
        eventBus.Publish(new Z21ConnectionLostEvent(ConnectionEpoch: 2));
        await interlocking.WhenIdleAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(interlocking.Current.Blocks[blockOldId].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));
            Assert.That(interlocking.Current.Blocks[blockFreshId].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task SimulatedCamera_ConfirmedClearThenInventoryShrinkAndExpand_RestoresFreeState()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 3);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 7, 15, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block2Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs =
                    [
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true },
                        new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Clear, ActiveState = false }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ClearSeedProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-clear",
                    Name = "Clear Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 0,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2 }]
                }
            ]
        }).ConfigureAwait(false);

        camera!.SubmitDetection("Z2", (string[])["L1"], sequence: 1);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        camera.ReportDeparture("Z2");
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 1;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        settings.Counter.CountOfFeedbackPoints = 3;
        await WaitUntilAsync(() => interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Free).ConfigureAwait(false);
    }

    [Test]
    public static async Task DeactivateProjectAsync_WhenCounterFlushThrows_StillRetiresSourcesJourneyAndInterlocking()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var nonZ21Source = new ControllableSource("rfid-fail-flush", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-rfid-flush", FeedbackSourceType.Rfid, nonZ21Source)]);
        var projectId = Guid.NewGuid();
        var store = new ToggleFailingSaveStore();
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(_ => store), eventBus);

        var journeyTransitions = 0;
        eventBus.Subscribe<JourneyRuntimeTransitionEvent>(e =>
        {
            if (e.Kind == JourneyRuntimeTransitionKind.FeedbackAccepted)
            {
                Interlocked.Increment(ref journeyTransitions);
            }
        });

        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = interlocking,
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var blockId = Guid.NewGuid();
        var project = new Project
        {
            Id = projectId,
            Name = "FlushFailureDeselect",
            Workflows = [new Workflow { Name = "W" }],
            Journeys =
            [
                new Journey
                {
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events =
                        [
                            new JourneyEvent { InPort = 1, Count = 1, Enabled = true },
                            new JourneyEvent { InPort = 1, Count = 2, Enabled = true }
                        ]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-fail-flush",
                    Name = "RFID Flush",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-rfid-flush",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition
            {
                Blocks =
                [
                    new BlockDefinition
                    {
                        Id = blockId,
                        Name = "B1",
                        FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                    }
                ]
            }
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        nonZ21Source.EmitOccupancy(1, isOccupied: true, channel: "A");
        nonZ21Source.EmitObservation(1);
        await WaitUntilAsync(() =>
            Volatile.Read(ref journeyTransitions) == 1
            && interlocking.Current.Blocks.TryGetValue(blockId, out var state)
            && state.Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        store.ThrowOnNextSave = true;
        counters.Set(2, 1);
        await Assert.ThrowsAsync<IOException>(async () => await runtime.DeactivateProjectAsync().ConfigureAwait(false)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nonZ21Source.Disposed, Is.True);
            Assert.That(runtime.Current.ProjectId, Is.EqualTo(Guid.Empty));
            Assert.That(runtime.Current.FeedbackSources, Is.Empty);
            Assert.That(interlocking.Current.Blocks, Is.Empty);
        }

        nonZ21Source.EmitObservation(1);
        await Task.Delay(50).ConfigureAwait(false);
        Assert.That(Volatile.Read(ref journeyTransitions), Is.EqualTo(1));
    }

    [Test]
    public static void BeginProjectSourceUpdate_WithReplacementJourneyHandler_NeverDropsCountDuringConcurrentSwap()
    {
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var source = new ControllableSource("src-swap", FeedbackSourceType.Occupancy);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-swap", FeedbackSourceType.Occupancy, source)]);
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var project = new Project
        {
            Name = "AtomicHandlerSwap",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "src-swap",
                    Name = "Occupancy Swap",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = "prov-swap",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        };

        var totalHandled = 0;
        var oldHandled = 0;
        var newHandled = 0;
        counters.SetJourneyFeedbackHandler((_, _) =>
        {
            Interlocked.Increment(ref oldHandled);
            Interlocked.Increment(ref totalHandled);
        });
        counters.ConfigureProjectSourcesAsync(project).GetAwaiter().GetResult();

        using var startedEmitting = new ManualResetEventSlim(false);
        const int emitCount = 200;
        var producer = Task.Run(() =>
        {
            for (var i = 0; i < emitCount; i++)
            {
                if (i == 20)
                {
                    startedEmitting.Set();
                }

                source.EmitObservation(1);
            }
        });

        Assert.That(startedEmitting.Wait(TimeSpan.FromSeconds(5)), Is.True);
        var work = counters.BeginProjectSourceUpdate(
            project,
            seedRetainedOccupancy: false,
            advanceActivationRevision: true,
            nextJourneyFeedbackHandler: (_, _) =>
            {
                Interlocked.Increment(ref newHandled);
                Interlocked.Increment(ref totalHandled);
            });
        counters.CompleteProjectSourceUpdateAsync(work, publishSnapshot: false).GetAwaiter().GetResult();
        producer.GetAwaiter().GetResult();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref totalHandled), Is.EqualTo(emitCount));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo((ulong)emitCount));
            Assert.That(Volatile.Read(ref oldHandled) + Volatile.Read(ref newHandled), Is.EqualTo(emitCount));
        }
    }

    [Test]
    public static async Task SimulatedCamera_ExplicitPassId_ReconnectThenOrdinaryFrame_RestoresOccupancyWithoutRecounting()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 3);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, timeProvider, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block1Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block1Id,
                    Name = "B1",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "PassIdReconnectProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-pass",
                    Name = "Pass Cam",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 5_000,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        camera!.SubmitDetection("Z1", (string[])["L1"], sequence: 1, passId: "pass-42");
        await WaitUntilAsync(() =>
            counters.GetSnapshot().Single(c => c.InPort == 1).Count == 1UL
            && interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        camera.SetHealth(FeedbackSourceConnectionState.Disconnected);
        await WaitUntilAsync(() => interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Unknown).ConfigureAwait(false);

        camera.SetHealth(FeedbackSourceConnectionState.Connected);
        Assert.That(interlocking.Current.Blocks[block1Id].Occupancy, Is.EqualTo(BlockOccupancy.Unknown));

        // First post-reconnect ordinary frame with the same explicit passId must restore occupancy without recounting.
        camera.SubmitDetection("Z1", (string[])["L1"], sequence: 2, isPresent: true, isReconnectSnapshot: false, passId: "pass-42");
        await WaitUntilAsync(() => interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
    }

    [Test]
    public static async Task Z21_RBusPacketWithMultipleChangedPorts_FirstSubscriberThrows_StillDeliversAllPortsToOccupancySource()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        using var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await z21.ConnectAsync(IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);

        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new Z21OccupancyFeedbackSourceProvider(z21)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block1Id = Guid.NewGuid();
        var block2Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block1Id,
                    Name = "B1",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                },
                new BlockDefinition
                {
                    Id = block2Id,
                    Name = "B2",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 2, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "RBusIsolationProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-rbus",
                    Name = "Z21 R-BUS",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        // Register a failing subscriber BEFORE configuring Z21OccupancyFeedbackSource so it runs first.
        var failingCalls = 0;
        z21.Received += _ =>
        {
            Interlocked.Increment(ref failingCalls);
            throw new InvalidOperationException("Simulated failing Z21.Received subscriber");
        };

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "RBusIsolationProjectFresh",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-rbus-2",
                    Name = "Z21 R-BUS 2",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings =
                    [
                        new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 },
                        new FeedbackPortMapping { TechnicalChannel = "2", InPort = 2 }
                    ]
                }
            ]
        }).ConfigureAwait(false);

        // R-BUS group 0 with bits 0 and 1 set => InPort 1 and InPort 2 both become active in one packet.
        udp.RaiseReceived((byte[])[0x0F, 0x00, 0x80, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        await WaitUntilAsync(() =>
            interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Occupied
            && interlocking.Current.Blocks[block2Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref failingCalls), Is.EqualTo(2));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 2).Count, Is.EqualTo(1UL));
            Assert.That(z21.GetKnownOccupiedRawPorts(), Is.EqualTo((int[])[1, 2]));
        }
    }

    [Test]
    public static async Task Z21_StaleKeepaliveDisconnectContinuation_AfterReconnect_DoesNotClearFreshOccupancy()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        using var udp = new FakeUdpClientWrapper();
        using var z21 = TestRuntimes.CreateZ21(udp, eventBus);
        await z21.ConnectAsync(IPAddress.Loopback).ConfigureAwait(false);
        udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);

        var settings = CreateSettings(countOfFeedbackPoints: 2);
        var composer = new FeedbackSourceComposer(
            z21,
            settings,
            (IFeedbackSourceProvider[])[new Z21OccupancyFeedbackSourceProvider(z21)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);
        var interlocking = new InterlockingRuntimeService(
            z21, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var block1Id = Guid.NewGuid();
        await interlocking.ActivateAsync(new InterlockingDefinition
        {
            Blocks =
            [
                new BlockDefinition
                {
                    Id = block1Id,
                    Name = "B1",
                    FeedbackInputs = [new BlockFeedbackInput { InPort = 1, Role = BlockFeedbackRole.Occupied, ActiveState = true }]
                }
            ]
        }).ConfigureAwait(false);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "StaleKeepaliveProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "z21-rbus",
                    Name = "Z21 R-BUS",
                    SourceType = FeedbackSourceType.Occupancy,
                    ProviderKey = Z21OccupancyFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var onConnectionLostCount = 0;
        z21.OnConnectionLost += () => Interlocked.Increment(ref onConnectionLostCount);

        // Simulate keepalive loss whose post-DisconnectAsync continuation yields while a new session connects.
        await z21.HandleConnectionLostForTestAsync(async () =>
        {
            await z21.ConnectAsync(IPAddress.Loopback).ConfigureAwait(false);
            udp.RaiseReceived(Z21Packets.XBusStatusChangedAllFlags);
            udp.RaiseReceived((byte[])[0x0F, 0x00, 0x80, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        }).ConfigureAwait(false);

        await WaitUntilAsync(() => interlocking.Current.Blocks[block1Id].Occupancy == BlockOccupancy.Occupied).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref onConnectionLostCount), Is.Zero);
            Assert.That(counters.GetSourceStatuses().Single().State, Is.EqualTo(FeedbackSourceConnectionState.Connected));
            Assert.That(interlocking.Current.Blocks[block1Id].Occupancy, Is.EqualTo(BlockOccupancy.Occupied));
        }
    }

    [Test]
    public static async Task ActivateProjectAsync_WhenInterlockingActivationThrows_RetiresInstalledSourcesAndJourneyManager()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        using var rfidSource = new ControllableSource("rfid-fail-il", FeedbackSourceType.Rfid);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SingleSourceProvider("prov-rfid-fail-il", FeedbackSourceType.Rfid, rfidSource)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var journeyTransitions = 0;
        eventBus.Subscribe<JourneyRuntimeTransitionEvent>(e =>
        {
            if (e.Kind == JourneyRuntimeTransitionKind.FeedbackAccepted)
            {
                Interlocked.Increment(ref journeyTransitions);
            }
        });

        var interlocking = new InterlockingRuntimeService(
            z21.Object, eventBus, TimeProvider.System, NullLogger<InterlockingRuntimeService>.Instance);
        await using var interlockingLifetime = interlocking.ConfigureAwait(false);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = interlocking,
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var duplicateTurnoutId = Guid.NewGuid();
        var project = new Project
        {
            Name = "InvalidInterlocking",
            Workflows = [new Workflow { Name = "W" }],
            Journeys =
            [
                new Journey
                {
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 1, Count = 1, Enabled = true }]
                    }
                }
            ],
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-fail-il",
                    Name = "RFID Fail Interlocking",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-rfid-fail-il",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ],
            Interlocking = new InterlockingDefinition
            {
                Turnouts =
                [
                    new TurnoutDefinition { Id = duplicateTurnoutId, Name = "T1" },
                    new TurnoutDefinition { Id = duplicateTurnoutId, Name = "T2" }
                ]
            }
        };

        await Assert.ThrowsAsync<ArgumentException>(async () => await runtime.ActivateProjectAsync(project).ConfigureAwait(false)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rfidSource.Disposed, Is.True);
            Assert.That(runtime.Current.ProjectId, Is.EqualTo(Guid.Empty));
            Assert.That(runtime.Current.FeedbackSources, Is.Empty);
        }

        // Emitting on the retired source after failed activation must neither count nor trigger journeys.
        rfidSource.EmitObservation(1);
        await Task.Delay(50).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref journeyTransitions), Is.Zero);
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task DeactivateProjectAsync_WithFixedInStore_FlushesAndReloadsSavedCountsOnReactivation()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var sourceCount = 0;
        var provider = new FactorySourceProvider("prov-rfid-fixed", FeedbackSourceType.Rfid, () =>
            new ControllableSource($"rfid-fixed-{Interlocked.Increment(ref sourceCount)}", FeedbackSourceType.Rfid));
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[provider]);
        var store = new InMemoryCounterStore();
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InStore(store), eventBus);
        await counters.TryInitializeAsync().ConfigureAwait(false);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var project = new Project
        {
            Name = "FixedStoreProject",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-fixed",
                    Name = "RFID Fixed",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-rfid-fixed",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        provider.LastCreated!.EmitObservation(1);
        await WaitUntilAsync(() => counters.GetSnapshot().Single(c => c.InPort == 1).Count == 1UL).ConfigureAwait(false);

        await runtime.DeactivateProjectAsync().ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));

        provider.LastCreated!.EmitObservation(1);
        await WaitUntilAsync(() => counters.GetSnapshot().Single(c => c.InPort == 1).Count == 2UL).ConfigureAwait(false);
        await counters.FlushAsync().ConfigureAwait(false);
        Assert.That((await store.LoadAsync().ConfigureAwait(false))[1], Is.EqualTo(2UL));
    }

    [Test]
    public static void JourneyManager_FeedbackHandler_IsRemovedOnDispose_AllowingCollection()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(z21.Object, settings, Array.Empty<IFeedbackSourceProvider>());
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);

        var weakRef = CreateAttachAndDisposeDeferredJourneyManager(journeyFactory, counters, z21.Object);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.That(weakRef.TryGetTarget(out _), Is.False);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Moba.Backend.Manager.JourneyManager> CreateAttachAndDisposeDeferredJourneyManager(
        Moba.Backend.Manager.JourneyManagerFactory journeyFactory,
        InPortCounterService counters,
        IZ21 z21)
    {
        var project = new Project { Name = "DetachSameDelegate" };
        var manager = journeyFactory.CreateDeferred(project, new ActionExecutionContext { Z21 = z21 }, counters);
        var work = counters.BeginProjectSourceUpdate(
            project,
            seedRetainedOccupancy: false,
            advanceActivationRevision: false,
            nextJourneyFeedbackHandler: manager.FeedbackHandler);
        counters.CompleteProjectSourceUpdateAsync(work, publishSnapshot: false).GetAwaiter().GetResult();
        manager.Dispose();
        return new WeakReference<Moba.Backend.Manager.JourneyManager>(manager);
    }

    [Test]
    public static async Task FeedbackSourceComposer_NegativeCoalescingWindow_FaultsSource()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SimulatedRfidFeedbackSourceProvider(TimeProvider.System)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "NegativeCoalescing",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-neg",
                    Name = "RFID Negative Window",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = SimulatedRfidFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = -250,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "ANT-1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        var status = counters.GetSourceStatuses().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.State, Is.EqualTo(FeedbackSourceConnectionState.Faulted));
            Assert.That(status.ErrorCode, Is.EqualTo("feedback.invalid_coalescing_window"));
        }
    }

    [Test]
    public static async Task ActivateProjectAsync_HoldsObservationsAndWorkflowsUntilInterlockingReady_AndDiscardsOnFailure()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var sourceIndex = 0;
        var provider = new FactorySourceProvider("prov-rfid-gate", FeedbackSourceType.Rfid, () =>
            new ControllableSource($"rfid-gate-{Interlocked.Increment(ref sourceIndex)}", FeedbackSourceType.Rfid));
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[provider]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var journeyTransitions = 0;
        eventBus.Subscribe<JourneyRuntimeTransitionEvent>(e =>
        {
            if (e.Kind == JourneyRuntimeTransitionKind.FeedbackAccepted)
            {
                Interlocked.Increment(ref journeyTransitions);
            }
        });

        var activateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interlockingMock = new Mock<IInterlockingRuntime>();
        interlockingMock.SetupGet(i => i.Current).Returns(InterlockingRuntimeState.Empty);
        interlockingMock
            .Setup(i => i.ActivateAsync(It.IsAny<InterlockingDefinition>(), It.IsAny<CancellationToken>()))
            .Callback(() => activateStarted.TrySetResult())
            .Returns(() => activateGate.Task);
        interlockingMock.Setup(i => i.SynchronizeAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = interlockingMock.Object,
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        static Project CreateProject(string name) => new()
        {
            Name = name,
            Workflows = [new Workflow { Name = "W" }],
            Journeys =
            [
                new Journey
                {
                    Name = "J1",
                    IsActive = true,
                    EventPlan = new JourneyEventPlan
                    {
                        Events = [new JourneyEvent { InPort = 1, Count = 1, Enabled = true }]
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
                    ProviderKey = "prov-rfid-gate",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        };

        // Case 1: observation arriving while interlocking ActivateAsync is pending stays held until ready.
        var activateSuccessTask = runtime.ActivateProjectAsync(CreateProject("SuccessGate"));
        await activateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        provider.LastCreated!.EmitObservation(1);
        await Task.Delay(50).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref journeyTransitions), Is.Zero);
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
        }

        activateGate.SetResult();
        await activateSuccessTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await WaitUntilAsync(() => Volatile.Read(ref journeyTransitions) == 1).ConfigureAwait(false);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));

        // Case 2: observation arriving while interlocking ActivateAsync is pending is discarded when ActivateAsync fails.
        var failStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activateCall = 0;
        interlockingMock
            .Setup(i => i.ActivateAsync(It.IsAny<InterlockingDefinition>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (Interlocked.Increment(ref activateCall) == 1)
                {
                    failStarted.TrySetResult();
                    return failGate.Task;
                }

                return Task.CompletedTask;
            });

        var activateFailTask = runtime.ActivateProjectAsync(CreateProject("FailGate"));
        await failStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        provider.LastCreated!.EmitObservation(1);
        await Task.Delay(50).ConfigureAwait(false);
        failGate.SetException(new InvalidOperationException("Simulated interlocking failure"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await activateFailTask.ConfigureAwait(false)).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Volatile.Read(ref journeyTransitions), Is.EqualTo(1));
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.Zero);
        }
    }

    [Test]
    public static async Task InMemoryCounterService_SwitchingProjects_ResetsCountersAndTimerFilterTimestamp()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        settings.Counter.UseTimerFilter = true;
        settings.Counter.TimerIntervalSeconds = 10;
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 18, 1, 0, 0, TimeSpan.Zero));
        var sourceIndex = 0;
        var provider = new FactorySourceProvider("prov-cam-mem", FeedbackSourceType.Camera, () =>
            new ControllableSource($"cam-mem-{Interlocked.Increment(ref sourceIndex)}", FeedbackSourceType.Camera));
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[provider]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var locoA = new Locomotive { Id = Guid.NewGuid(), Name = "Loco A" };
        var projectA = new Project
        {
            Name = "Project A",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-a",
                    Name = "Cam A",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "prov-cam-mem",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        };
        var projectB = new Project
        {
            Name = "Project B",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-b",
                    Name = "Cam B",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = "prov-cam-mem",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        };

        await counters.ConfigureProjectSourcesAsync(projectA).ConfigureAwait(false);
        provider.LastCreated!.EmitObservation(1, FeedbackVehicleIdentity.Known(locoA.Id, "A"));
        var snapshotA = counters.GetSnapshot().Single(c => c.InPort == 1);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshotA.Count, Is.EqualTo(1UL));
            Assert.That(snapshotA.LastSourceType, Is.EqualTo(FeedbackSourceType.Camera));
            Assert.That(snapshotA.LastLocomotiveId, Is.EqualTo(locoA.Id));
        }

        // Advance only 1 second (< 10s TimerInterval) and switch to Project B.
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await counters.ConfigureProjectSourcesAsync(projectB).ConfigureAwait(false);

        var resetSnapshot = counters.GetSnapshot().Single(c => c.InPort == 1);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(resetSnapshot.Count, Is.EqualTo(1UL));
            Assert.That(resetSnapshot.LastFeedbackTime, Is.Null);
            Assert.That(resetSnapshot.LastLapTime, Is.Null);
            Assert.That(resetSnapshot.LastSourceType, Is.Null);
            Assert.That(resetSnapshot.LastLocomotiveId, Is.Null);
        }

        // Project B's first detection must not be suppressed by Project A's timer filter timestamp.
        provider.LastCreated!.EmitObservation(1);
        var snapshotB = counters.GetSnapshot().Single(c => c.InPort == 1);
        Assert.That(snapshotB.Count, Is.EqualTo(2UL));
    }

    [Test]
    public static async Task SimulatedCamera_WithoutPassId_LongerThanCoalescingWindow_CountsOnceUntilDeparture()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var timeProvider = new ManualTimeProvider(new DateTimeOffset(2026, 12, 18, 1, 10, 0, TimeSpan.Zero));
        var camProvider = new SimulatedCameraFeedbackSourceProvider(timeProvider);
        SimulatedCameraFeedbackSource? camera = null;
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new CapturingProvider(camProvider, s => camera = (SimulatedCameraFeedbackSource)s)]);
        using var counters = new InPortCounterService(
            composer, settings, timeProvider, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "ImplicitPresence",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-implicit",
                    Name = "Cam Implicit",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    CoalescingWindowMilliseconds = 500,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        }).ConfigureAwait(false);

        camera!.SubmitDetection("Z1", (string[])["BR 218"], sequence: 1);
        timeProvider.Advance(TimeSpan.FromSeconds(5));
        camera.SubmitDetection("Z1", (string[])["BR 218"], sequence: 2);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));

        camera.SubmitDetection("Z1", Array.Empty<string>(), sequence: 3, isPresent: false);
        camera.SubmitDetection("Z1", (string[])["BR 218"], sequence: 4);
        Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(2UL));
    }

    [Test]
    public static async Task FeedbackSourceComposer_UnnamedSourceWithoutInstanceId_UsesReadableTypeFallbackDisplayName()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[new SimulatedCameraFeedbackSourceProvider(TimeProvider.System)]);
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory, eventBus);

        var sourceDef = new FeedbackSourceDefinition
        {
            SourceInstanceId = string.Empty,
            Name = string.Empty,
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
        };

        await counters.ConfigureProjectSourcesAsync(new Project
        {
            Name = "UnnamedSource",
            FeedbackSources = [sourceDef]
        }).ConfigureAwait(false);

        var status = counters.GetSourceStatuses().Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(status.SourceInstanceId, Is.EqualTo(sourceDef.Id.ToString("D")));
            Assert.That(status.DisplayName, Is.EqualTo("Camera #1"));
        }
    }

    [Test]
    public static async Task ProjectRuntimeHost_UpdateAsyncDuringReplaceAsync_AppliesEditedDefinitionToReplacement()
    {
        var appBus = new EventBus(NullLogger<EventBus>.Instance);
        var registry = new Moba.Backend.Service.ProjectRuntimes.Z21ConnectionRegistry(
            () => new ForwardingEventBus(new EventBus(NullLogger<EventBus>.Instance), appBus),
            _ => Mock.Of<IZ21>());
        await using var registryLifetime = registry.ConfigureAwait(false);
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStore = true;
        var services = new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeServices
        {
            Settings = CreateSettings(countOfFeedbackPoints: 4),
            ActionExecutor = Mock.Of<IActionExecutor>(),
            WorkflowDependencies = new WorkflowServiceDependencies
            {
                Validator = Mock.Of<IWorkflowValidator>(),
                EffectPlanner = Mock.Of<IWorkflowEffectPlanner>(),
                EventBus = Mock.Of<IEventBus>(),
                TraceStore = Mock.Of<IWorkflowTraceStore>(),
                TimeProvider = TimeProvider.System,
                Logger = NullLogger<WorkflowService>.Instance
            },
            SharedExecutionContext = new ActionExecutionContext { Z21 = Mock.Of<IZ21>() },
            StopTransitionService = new JourneyStopTransitionService(),
            RuntimeStateStore = Mock.Of<IJourneyRuntimeStateStore>(),
            TimeProvider = TimeProvider.System,
            LoggerFactory = NullLoggerFactory.Instance,
            CounterPersistence = _ =>
            {
                if (firstStore)
                {
                    firstStore = false;
                    return InPortCounterPersistence.InStore(new BlockingSaveStoreWithSignal(saveStarted, releaseSave.Task));
                }

                return InPortCounterPersistence.InMemory;
            }
        };

        var host = new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeHost(
            new Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeFactory(registry, services),
            NullLogger<Moba.Backend.Service.ProjectRuntimes.ProjectRuntimeHost>.Instance,
            new Moba.Backend.Service.Validation.LocomotiveTrainReferenceAnalyzer());
        await using var hostLifetime = host.ConfigureAwait(false);

        var project = new Project
        {
            Name = "QueuedUpdateDuringReplace",
            Z21 = { IpAddress = "127.0.0.1" },
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "cam-1",
                    Name = "Cam 1",
                    SourceType = FeedbackSourceType.Camera,
                    ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z1", InPort = 1 }]
                }
            ]
        };

        await host.AddAsync(project).ConfigureAwait(false);
        host.Get(project.Id)!.Counters.Set(1, 2);
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        // Start ReplaceAsync; it detaches the old runtime and blocks flushing its pending save.
        var replaceTask = host.ReplaceAsync(project);
        await WaitUntilAsync(() => host.Get(project.Id) is null).ConfigureAwait(false);

        // Operator edits the project and SolutionSession sends UpdateAsync while detached during replacement.
        project.FeedbackSources.Add(new FeedbackSourceDefinition
        {
            SourceInstanceId = "cam-2",
            Name = "Cam 2",
            SourceType = FeedbackSourceType.Camera,
            ProviderKey = SimulatedCameraFeedbackSource.ProviderKeyName,
            PortMappings = [new FeedbackPortMapping { TechnicalChannel = "Z2", InPort = 2 }]
        });
        await host.UpdateAsync(project).ConfigureAwait(false);

        releaseSave.TrySetResult();
        await replaceTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var rebuilt = host.Get(project.Id)!;
        Assert.That(
            rebuilt.Runtime.Current.FeedbackSources.Select(s => s.SourceInstanceId),
            Is.EqualTo((string[])["cam-1", "cam-2"]));
    }

    [Test]
    public static async Task DeactivateProjectAsync_WhenFlushFails_RetainsUnsavedCountsForReselectionAndRetriesSave()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = CreateSettings(countOfFeedbackPoints: 4);
        var sourceIndex = 0;
        var provider = new FactorySourceProvider("prov-rfid-unsaved", FeedbackSourceType.Rfid, () =>
            new ControllableSource($"rfid-unsaved-{Interlocked.Increment(ref sourceIndex)}", FeedbackSourceType.Rfid));
        var composer = new FeedbackSourceComposer(
            z21.Object,
            settings,
            (IFeedbackSourceProvider[])[provider]);
        var store = new ToggleFailingSaveStore();
        var projectId = Guid.NewGuid();
        using var counters = new InPortCounterService(
            composer, settings, TimeProvider.System, NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.PerProject(id => id == projectId ? store : new ToggleFailingSaveStore()), eventBus);

        var journeyFactory = new Moba.Backend.Manager.JourneyManagerFactory(
            Mock.Of<IWorkflowService>(),
            Mock.Of<IJourneyStopTransitionService>(),
            Mock.Of<IJourneyRuntimeStateStore>(),
            eventBus,
            TimeProvider.System,
            NullLoggerFactory.Instance);
        using var runtime = new MobaRuntimeService(
            new MobaRuntimeServiceDependencies
            {
                Z21 = z21.Object,
                ExecutionContextFactory = new ActionExecutionContextFactory(new ActionExecutionContext { Z21 = z21.Object }),
                Settings = settings,
                EventBus = eventBus,
                JourneyManagerFactory = journeyFactory,
                InterlockingRuntime = Mock.Of<IInterlockingRuntime>(),
                InPortCounterService = counters,
                EndpointSource = TestRuntimes.NoZ21
            },
            NullLogger<MobaRuntimeService>.Instance);

        var project = new Project
        {
            Id = projectId,
            Name = "RetainUnsavedCounts",
            FeedbackSources =
            [
                new FeedbackSourceDefinition
                {
                    SourceInstanceId = "rfid-unsaved",
                    Name = "RFID Unsaved",
                    SourceType = FeedbackSourceType.Rfid,
                    ProviderKey = "prov-rfid-unsaved",
                    PortMappings = [new FeedbackPortMapping { TechnicalChannel = "A", InPort = 1 }]
                }
            ]
        };

        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        provider.LastCreated!.EmitObservation(1);
        await WaitUntilAsync(() => counters.GetSnapshot().Single(c => c.InPort == 1).Count == 1UL).ConfigureAwait(false);
        await counters.FlushAsync().ConfigureAwait(false);
        Assert.That((await store.LoadAsync().ConfigureAwait(false))[1], Is.EqualTo(1UL));

        store.ThrowOnNextSave = true;
        provider.LastCreated!.EmitObservation(1);
        await WaitUntilAsync(() => counters.GetSnapshot().Single(c => c.InPort == 1).Count == 2UL).ConfigureAwait(false);
        await Assert.ThrowsAsync<IOException>(async () => await runtime.DeactivateProjectAsync().ConfigureAwait(false)).ConfigureAwait(false);

        // Reselecting the project after a transient write failure restores the unsaved count (2)
        // instead of overwriting it with the stale saved value (1) and retries persistence.
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        await counters.FlushAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot().Single(c => c.InPort == 1).Count, Is.EqualTo(2UL));
            Assert.That((await store.LoadAsync().ConfigureAwait(false))[1], Is.EqualTo(2UL));
        }
    }

    private sealed class FactorySourceProvider(
        string key,
        FeedbackSourceType type,
        Func<ControllableSource> factory) : IFeedbackSourceProvider
    {
        public string ProviderKey => key;
        public FeedbackSourceType SourceType => type;
        public ControllableSource? LastCreated { get; private set; }

        public IFeedbackSource Create(FeedbackSourceConfig config)
        {
            LastCreated = factory();
            return LastCreated;
        }
    }

    private sealed class ToggleFailingSaveStore : IInPortCounterStore
    {
        private Dictionary<uint, ulong> _saved = [];

        public bool ThrowOnNextSave { get; set; }

        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, ulong>>(new Dictionary<uint, ulong>(_saved));

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default)
        {
            if (ThrowOnNextSave)
            {
                ThrowOnNextSave = false;
                throw new IOException("Simulated flush failure during project deselection.");
            }

            _saved = counts.ToDictionary(pair => pair.Key, pair => pair.Value);
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingSaveStoreWithSignal(
        TaskCompletionSource saveStarted,
        Task releaseSave) : IInPortCounterStore
    {
        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, ulong>>(new Dictionary<uint, ulong>());

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default)
        {
            saveStarted.TrySetResult();
            return releaseSave.WaitAsync(cancellationToken);
        }
    }

    private sealed class CapturingProvider(
        IFeedbackSourceProvider inner,
        Action<IFeedbackSource> onCreated) : IFeedbackSourceProvider
    {
        public string ProviderKey => inner.ProviderKey;
        public FeedbackSourceType SourceType => inner.SourceType;

        public IFeedbackSource Create(FeedbackSourceConfig config)
        {
            var created = inner.Create(config);
            onCreated(created);
            return created;
        }
    }

    private sealed class BlockingLoadStore : IInPortCounterStore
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

        public void FailLoad(Exception error) => _loadTcs.TrySetException(error);

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Condition did not become true within 5 seconds.");
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private static void RaiseZ21Received(Mock<IZ21> z21, FeedbackResult feedback) =>
        z21.Raise(z => z.Received += null, feedback);

    private static void RaiseZ21Connected(Mock<IZ21> z21, bool connected) =>
        z21.Raise(z => z.OnConnectedChanged += null, connected);

    private static AppSettings CreateSettings(int countOfFeedbackPoints)
    {
        var settings = new AppSettings();
        settings.Counter.CountOfFeedbackPoints = countOfFeedbackPoints;
        settings.Counter.UseTimerFilter = false;
        return settings;
    }

    private sealed class SingleSourceProvider(string key, FeedbackSourceType type, IFeedbackSource source) : IFeedbackSourceProvider
    {
        public string ProviderKey => key;
        public FeedbackSourceType SourceType => type;
        public IFeedbackSource Create(FeedbackSourceConfig config) => source;
    }

    private sealed class FailingCreateProvider(string key, FeedbackSourceType type) : IFeedbackSourceProvider
    {
        public string ProviderKey => key;
        public FeedbackSourceType SourceType => type;
        public IFeedbackSource Create(FeedbackSourceConfig config) =>
            throw new InvalidOperationException($"Simulated failure creating {config.SourceInstanceId}");
    }

    private sealed partial class ControllableSource(string sourceInstanceId, FeedbackSourceType sourceType, bool ignoreDispose = false, bool throwOnDispose = false) : IFeedbackSource
    {
        private FeedbackSourceHealth _health = new(sourceInstanceId, FeedbackSourceConnectionState.Connected);

        public string SourceInstanceId { get; } = sourceInstanceId;
        public FeedbackSourceType SourceType { get; } = sourceType;
        public FeedbackSourceCapabilities Capabilities { get; } = new(sourceType, true, true, true);
        public FeedbackSourceHealth CurrentHealth => _health;
        public bool Disposed { get; private set; }
        public bool ThrowOnUpdateBindings { get; set; }

        public event Action<FeedbackRawObservation>? ObservationProduced;
        public event Action<FeedbackOccupancyChanged>? OccupancyChanged;
        public event Action<FeedbackSourceHealth>? HealthChanged;

        public void EmitObservation(uint inPort, FeedbackVehicleIdentity? identity = null) =>
            ObservationProduced?.Invoke(new FeedbackRawObservation(
                SourceInstanceId,
                SourceType,
                inPort,
                identity ?? FeedbackVehicleIdentity.None,
                Guid.NewGuid()));

        public void EmitOccupancy(uint inPort, bool isOccupied, string? channel = null) =>
            OccupancyChanged?.Invoke(new FeedbackOccupancyChanged(SourceInstanceId, inPort, isOccupied, Guid.NewGuid(), channel));

        public void SetHealth(FeedbackSourceConnectionState state, string? errorCode = null, string? errorMessage = null)
        {
            _health = new FeedbackSourceHealth(SourceInstanceId, state, errorCode, errorMessage);
            HealthChanged?.Invoke(_health);
        }

        public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings)
        {
            if (ThrowOnUpdateBindings)
            {
                throw new InvalidOperationException($"Simulated binding update failure for {SourceInstanceId}");
            }
        }

        public void Dispose()
        {
            if (throwOnDispose && !Disposed)
            {
                Disposed = true;
                throw new InvalidOperationException($"Simulated dispose failure for {SourceInstanceId}");
            }

            if (!ignoreDispose)
            {
                Disposed = true;
            }
        }
    }

    private sealed class InMemoryCounterStore : IInPortCounterStore
    {
        private Dictionary<uint, ulong> _saved = [];

        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, ulong>>(new Dictionary<uint, ulong>(_saved));

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default)
        {
            _saved = counts.ToDictionary(pair => pair.Key, pair => pair.Value);
            return Task.CompletedTask;
        }
    }

    private sealed class BlockingSaveStore(TaskCompletionSource gate) : IInPortCounterStore
    {
        public Task<IReadOnlyDictionary<uint, ulong>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<uint, ulong>>(new Dictionary<uint, ulong>());

        public Task SaveAsync(IReadOnlyDictionary<uint, ulong> counts, CancellationToken cancellationToken = default) =>
            gate.Task;
    }
}
