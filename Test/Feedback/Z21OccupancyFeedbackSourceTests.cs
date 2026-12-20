// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Protocol;
using Moba.Backend.Service;
using Moba.Backend.Service.Feedback;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Feedback.Base;
using Moba.Test.Helpers;
using Moq;

/// <summary>Edge cases of #142 slice 1B-1: the counter reads Z21 occupancy through one owned feedback source.</summary>
[TestFixture]
internal sealed partial class Z21OccupancyFeedbackSourceTests
{
    [Test]
    public void Received_WithPositiveInPort_ProducesExactlyOneObservationWithTheOriginalCorrelation()
    {
        var z21 = new Mock<IZ21>();
        using var source = new Z21OccupancyFeedbackSource(z21.Object);
        var observations = new List<FeedbackRawObservation>();
        source.ObservationProduced += observations.Add;
        var correlationId = Guid.NewGuid();

        z21.Raise(z => z.Received += null, new FeedbackResult(Z21FeedbackParser.BuildDataChanged(3), correlationId));

        Assert.That(observations, Has.Count.EqualTo(1));
        var observation = observations[0];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(observation.SourceInstanceId, Is.EqualTo(Z21OccupancyFeedbackSource.DefaultSourceInstanceId));
            Assert.That(observation.SourceType, Is.EqualTo(FeedbackSourceType.Occupancy));
            Assert.That(observation.InPort, Is.EqualTo(3u));
            Assert.That(observation.VehicleIdentity, Is.EqualTo(FeedbackVehicleIdentity.None));
            Assert.That(observation.CorrelationId, Is.EqualTo(correlationId));
        }
    }

    [Test]
    public void Received_WithoutActiveInPort_ProducesNoObservation()
    {
        var z21 = new Mock<IZ21>();
        using var source = new Z21OccupancyFeedbackSource(z21.Object);
        var produced = 0;
        source.ObservationProduced += _ => produced++;

        var inactive = Z21FeedbackParser.BuildDataChanged(1);
        inactive[5] = 0x00;
        z21.Raise(z => z.Received += null, new FeedbackResult(inactive));

        Assert.That(produced, Is.Zero);
    }

    [Test]
    public void Health_FollowsTheZ21ConnectionAndStopsAfterDispose()
    {
        var z21 = new Mock<IZ21>();
        z21.SetupGet(z => z.IsConnected).Returns(false);
        using var source = new Z21OccupancyFeedbackSource(z21.Object);
        var reported = new List<FeedbackSourceConnectionState>();
        source.HealthChanged += health => reported.Add(health.State);

        Assert.That(source.CurrentHealth.State, Is.EqualTo(FeedbackSourceConnectionState.Disconnected));
        z21.Raise(z => z.OnConnectedChanged += null, true);
        source.Dispose();
        z21.Raise(z => z.OnConnectedChanged += null, false);

        Assert.That(reported, Is.EqualTo(new[] { FeedbackSourceConnectionState.Connected }));
    }

    [Test]
    public void E1_TwoRuntimes_FeedbackOnOneZ21NeverCountsInTheOther()
    {
        var z21A = new Mock<IZ21>();
        var z21B = new Mock<IZ21>();
        using var countersA = CreateCounters(z21A);
        using var countersB = CreateCounters(z21B);

        Raise(z21A, 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(countersA.GetSnapshot()[0].Count, Is.EqualTo(1UL));
            Assert.That(countersB.GetSnapshot()[0].Count, Is.Zero);
        }
    }

    [Test]
    public void E4_Dispose_UnsubscribesFromTheZ21AndALatePacketDoesNotThrow()
    {
        var z21 = new Mock<IZ21>();
        z21.SetupAdd(z => z.Received += It.IsAny<FeedbackReceivedHandler>());
        z21.SetupRemove(z => z.Received -= It.IsAny<FeedbackReceivedHandler>());
        var counters = CreateCounters(z21);

        counters.Dispose();

        z21.VerifyRemove(z => z.Received -= It.IsAny<FeedbackReceivedHandler>(), Times.Once);
        Assert.DoesNotThrow(() => Raise(z21, 1));
    }

    [Test]
    public void E5_ReconnectKeepsOneSubscriptionAndCountsOnce()
    {
        var z21 = new Mock<IZ21>();
        var adds = 0;
        z21.SetupAdd(z => z.Received += It.IsAny<FeedbackReceivedHandler>()).Callback(() => adds++);
        using var counters = CreateCounters(z21);

        z21.Raise(z => z.OnConnectedChanged += null, false);
        z21.Raise(z => z.OnConnectedChanged += null, true);
        Raise(z21, 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(adds, Is.EqualTo(1));
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public void E6_UnconfiguredInPort_IsIgnoredByTheCounter()
    {
        var z21 = new Mock<IZ21>();
        using var counters = CreateCounters(z21, inputCount: 2);

        Raise(z21, 7);

        Assert.That(counters.GetSnapshot().Select(c => c.Count), Is.All.Zero);
    }

    [Test]
    public void E7_CorrelationIdReachesCountedUnchanged()
    {
        var z21 = new Mock<IZ21>();
        using var counters = CreateCounters(z21);
        var counted = new List<Guid>();
        counters.Counted += (_, e) => counted.Add(e.CorrelationId);
        var correlationId = Guid.NewGuid();

        z21.Raise(z => z.Received += null, new FeedbackResult(Z21FeedbackParser.BuildDataChanged(1), correlationId));

        Assert.That(counted, Is.EqualTo(new[] { correlationId }));
    }

    [Test]
    public void E9_HandlerCapturedBeforeDispose_DoesNotCountOrThrowAfterDetach()
    {
        var z21 = new Mock<IZ21>();
        FeedbackReceivedHandler? captured = null;
        z21.SetupAdd(z => z.Received += It.IsAny<FeedbackReceivedHandler>())
            .Callback<FeedbackReceivedHandler>(handler => captured = handler);
        var counters = CreateCounters(z21);
        var counted = 0;
        counters.Counted += (_, _) => counted++;

        counters.Dispose();

        Assert.That(captured, Is.Not.Null);
        Assert.DoesNotThrow(() => captured!(InPortFeedback(1)));
        Assert.That(counted, Is.Zero);
    }

    [Test]
    public void E9b_CounterCallbackCapturedBeforeDispose_IsDroppedByTheCounter()
    {
        using var source = new CapturingFeedbackSource();
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = new InPortCounterService(source, settings, TimeProvider.System,
            NullLogger<InPortCounterService>.Instance, InPortCounterPersistence.InMemory);
        var counted = 0;
        counters.Counted += (_, _) => counted++;
        var callback = source.Captured!;

        counters.Dispose();
        callback(new FeedbackRawObservation(
            Z21OccupancyFeedbackSource.DefaultSourceInstanceId, FeedbackSourceType.Occupancy, 1,
            FeedbackVehicleIdentity.None, Guid.NewGuid()));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counted, Is.Zero);
            Assert.That(source.Disposed, Is.True);
            Assert.That(source.Subscribers, Is.Zero);
        }
    }

    [Test]
    public void E10_SameEndpointTakeover_OnlyTheNewCounterCountsAfterTheOldIsDisposed()
    {
        var z21 = new Mock<IZ21>();
        var oldCounters = CreateCounters(z21);
        using var newCounters = CreateCounters(z21);

        oldCounters.Dispose();
        Raise(z21, 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(oldCounters.GetSnapshot()[0].Count, Is.Zero);
            Assert.That(newCounters.GetSnapshot()[0].Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public async Task E11_DisposeDetachesBeforeAwaitingAPausedFlushThatThenFails()
    {
        var z21 = new Mock<IZ21>();
        FeedbackReceivedHandler? captured = null;
        z21.SetupAdd(z => z.Received += It.IsAny<FeedbackReceivedHandler>())
            .Callback<FeedbackReceivedHandler>(handler => captured = handler);
        var detached = false;
        z21.SetupRemove(z => z.Received -= It.IsAny<FeedbackReceivedHandler>()).Callback(() => detached = true);
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new Mock<IInPortCounterStore>();
        store.Setup(s => s.LoadAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<uint, ulong>());
        store.Setup(s => s.SaveAsync(It.IsAny<IReadOnlyDictionary<uint, ulong>>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                saveStarted.TrySetResult();
                await releaseSave.Task.ConfigureAwait(false);
                throw new IOException("disk full");
            });
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        var counters = TestRuntimes.Counters(z21.Object, settings, store: store.Object);
        await counters.InitializeAsync().ConfigureAwait(false);
        captured!(InPortFeedback(1));
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        var counted = 0;
        counters.Counted += (_, _) => counted++;

        var disposing = counters.DisposeAsync().AsTask();

        // The flush is still paused: the gate is closed and the source detached before it is awaited.
        captured(InPortFeedback(1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(disposing.IsCompleted, Is.False);
            Assert.That(detached, Is.True);
            Assert.That(counted, Is.Zero);
        }

        releaseSave.SetResult();
        await disposing.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        captured(InPortFeedback(1));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counted, Is.Zero);
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(1UL));
        }
    }

    [Test]
    public void E12_MultiBitPacket_CountsOnlyTheFirstActiveInPortAsBefore()
    {
        var z21 = new Mock<IZ21>();
        using var counters = CreateCounters(z21, inputCount: 8);

        // 0xFF in the first module reports inputs 1-8 as active; FeedbackResult.InPort is the first set bit.
        var packet = Z21FeedbackParser.BuildDataChanged(1);
        packet[5] = 0xFF;
        var feedback = new FeedbackResult(packet);
        Assert.That(feedback.ActiveInPorts, Has.Count.EqualTo(8));
        z21.Raise(z => z.Received += null, feedback);

        var counts = counters.GetSnapshot().Select(c => c.Count).ToArray();
        Assert.That(counts, Is.EqualTo(new ulong[] { 1, 0, 0, 0, 0, 0, 0, 0 }));
    }

    [Test]
    public void E13_RepeatedCallbacksWithoutTimerFilter_CountEveryNotification()
    {
        var z21 = new Mock<IZ21>();
        using var counters = CreateCounters(z21);

        for (var i = 0; i < 5; i++) Raise(z21, 1);

        Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(5UL));
    }

    private static InPortCounterService CreateCounters(Mock<IZ21> z21, int inputCount = 1) =>
        TestRuntimes.Counters(z21.Object,
            new AppSettings { Counter = { CountOfFeedbackPoints = inputCount, UseTimerFilter = false } });

    private static FeedbackResult InPortFeedback(int inPort) => new(Z21FeedbackParser.BuildDataChanged(inPort));

    private static void Raise(Mock<IZ21> z21, int inPort) =>
        z21.Raise(z => z.Received += null, InPortFeedback(inPort));

    /// <summary>Keeps the subscribed counter callback so a test can invoke it after the counter detached.</summary>
    private sealed partial class CapturingFeedbackSource : IFeedbackSource
    {
        public Action<FeedbackRawObservation>? Captured { get; private set; }

        public int Subscribers { get; private set; }

        public bool Disposed { get; private set; }

        public string SourceInstanceId => Z21OccupancyFeedbackSource.DefaultSourceInstanceId;

        public FeedbackSourceType SourceType => FeedbackSourceType.Occupancy;

        public FeedbackSourceCapabilities Capabilities { get; } = new(FeedbackSourceType.Occupancy, false, false, false);

        public FeedbackSourceHealth CurrentHealth { get; } = new("test", FeedbackSourceConnectionState.Connected);

        public event Action<FeedbackRawObservation>? ObservationProduced
        {
            add
            {
                Captured = value;
                Subscribers++;
            }
            remove => Subscribers--;
        }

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

        public void UpdateVehicleBindings(IReadOnlyList<FeedbackVehicleBinding> bindings)
        {
        }

        public void Dispose() => Disposed = true;
    }
}
