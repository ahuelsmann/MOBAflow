// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Events;
using Moba.Backend.Model;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Test.Helpers;

using Moq;

using System.Globalization;

/// <summary>
/// The "Simulated Z21" panel of the Monitor page (#476 S4b): state, decoded log, feedback injection with its five
/// results, following the selected project, and no work while the simulator is off or the page is hidden.
/// </summary>
[TestFixture]
internal static partial class SimulatedZ21PanelViewModelTests
{
    private const string NotConnected = "Not sent: no runtime is connected to the simulated Z21.";

    private static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    [TestCase(SimulatedZ21FeedbackOutcome.Reported, true, "InPort 81 reported as occupied.", TestName = "{m}(reported occupied)")]
    [TestCase(SimulatedZ21FeedbackOutcome.Reported, false, "InPort 81 reported as free.", TestName = "{m}(reported free)")]
    [TestCase(SimulatedZ21FeedbackOutcome.Unchanged, true, "InPort 81 is already occupied; nothing sent.", TestName = "{m}(unchanged occupied)")]
    [TestCase(SimulatedZ21FeedbackOutcome.Unchanged, false, "InPort 81 is already free; nothing sent.", TestName = "{m}(unchanged free)")]
    [TestCase(SimulatedZ21FeedbackOutcome.NotConnected, true, NotConnected, TestName = "{m}(not connected)")]
    [TestCase(SimulatedZ21FeedbackOutcome.NotSubscribed, true, "Not sent: the connected client has not subscribed to feedback broadcasts.", TestName = "{m}(not subscribed)")]
    [TestCase(SimulatedZ21FeedbackOutcome.Dropped, true, "Dropped: InPort 81 update was not delivered.", TestName = "{m}(dropped)")]
    public static void EveryOutcomeOfAnInjection_IsExplained(SimulatedZ21FeedbackOutcome outcome, bool occupied, string expected)
    {
        using var rig = new Rig();
        rig.Simulator.Outcome = outcome;
        rig.Panel.InPort = 81;

        rig.Click(occupied);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.InjectionResult, Is.EqualTo(expected));
            Assert.That(rig.Simulator.Injected, Is.EqualTo([(81, occupied)]));
        }
    }

    [TestCase(double.NaN)]
    [TestCase(0)]
    [TestCase(161)]
    [TestCase(1.5)]
    public static void AnInvalidInPort_SendsNothing(double inPort)
    {
        using var rig = new Rig();
        rig.Panel.InPort = inPort;

        rig.Click(occupied: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.InjectionResult, Is.EqualTo("Not sent: enter a whole InPort number from 1 to 160."));
            Assert.That(rig.Simulator.Injected, Is.Empty);
        }
    }

    [Test]
    public static void ARepeatedResult_IsReportedAgain()
    {
        using var rig = new Rig();
        rig.Simulator.Outcome = SimulatedZ21FeedbackOutcome.Unchanged;
        var reports = 0;
        rig.Panel.InjectionReported += (_, _) => reports++;

        rig.Click(occupied: true);
        rig.Click(occupied: true);

        Assert.That(reports, Is.EqualTo(2));
    }

    [Test]
    public static void WithoutASimulatedZ21_AnInjectionFails_AndTheStateIsUnknown()
    {
        using var rig = new Rig();
        rig.Selected.Current = null;
        rig.Panel.Activate();

        rig.Click(occupied: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.InjectionResult, Is.EqualTo(NotConnected));
            Assert.That(rig.Simulator.Injected, Is.Empty);
            Assert.That(rig.Panel.TrackPowerText, Is.EqualTo("Track power: Unknown"));
            Assert.That(rig.Panel.EmergencyStopText, Is.EqualTo("Emergency stop: Unknown"));
            Assert.That(rig.Panel.IsLogEmpty, Is.True);
        }
    }

    [Test]
    public static void ASimulatedZ21ThatWasJustDisposed_CountsAsNotConnected()
    {
        using var rig = new Rig();
        rig.Simulator.IsDisposed = true;

        rig.Click(occupied: true);

        Assert.That(rig.Panel.InjectionResult, Is.EqualTo(NotConnected));
    }

    [Test]
    public static void AnInjection_ReachesOnlyTheCurrentlySelectedProject_AlsoBeforeTheViewFollowed()
    {
        using var rig = new Rig();
        rig.Panel.Activate();
        var other = new FakeSimulator();
        rig.Selected.Current = other;

        rig.Click(occupied: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Simulator.Injected, Is.Empty);
            Assert.That(other.Injected, Is.EqualTo([(1, true)]));
        }
    }

    [Test]
    public static void TheState_IsShownInWords()
    {
        using var rig = new Rig();
        rig.Simulator.State = new SimulatedZ21State(TrackPowerOn: true, EmergencyStop: true, BroadcastFlags: 0);
        rig.Simulator.Locos =
        [
            new SimulatedZ21LocoState(3, Forward: true, RawSpeed: 0),
            new SimulatedZ21LocoState(24, Forward: false, RawSpeed: 1),
            new SimulatedZ21LocoState(128, Forward: true, RawSpeed: 127)
        ];
        rig.Simulator.Turnouts = [new SimulatedZ21TurnoutState(5, 1), new SimulatedZ21TurnoutState(6, 2)];
        rig.Simulator.Occupied = [1, 12];

        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.TrackPowerText, Is.EqualTo("Track power: On"));
            Assert.That(rig.Panel.EmergencyStopText, Is.EqualTo("Emergency stop: Active"));
            Assert.That(rig.Panel.LocomotivesText, Is.EqualTo(
                "DCC 3 · Forward · Step 0\nDCC 24 · Reverse · Emergency stop\nDCC 128 · Forward · Step 126"));
            Assert.That(rig.Panel.TurnoutsText, Is.EqualTo("DCC 5 · Position 1\nDCC 6 · Position 2"));
            Assert.That(rig.Panel.OccupiedInputsText, Is.EqualTo("InPort 1, 12"));
        }
    }

    [Test]
    public static void AnIdleSimulator_ShowsTheEmptyTexts()
    {
        using var rig = new Rig();

        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.TrackPowerText, Is.EqualTo("Track power: Off"));
            Assert.That(rig.Panel.EmergencyStopText, Is.EqualTo("Emergency stop: Off"));
            Assert.That(rig.Panel.LocomotivesText, Is.EqualTo("No locomotives addressed yet."));
            Assert.That(rig.Panel.TurnoutsText, Is.EqualTo("No turnouts switched yet."));
            Assert.That(rig.Panel.OccupiedInputsText, Is.EqualTo("No feedback inputs occupied."));
            Assert.That(rig.Panel.IsLogEmpty, Is.True);
        }
    }

    [TestCase(SimulatedZ21FrameOutcome.Accepted, "Accepted")]
    [TestCase(SimulatedZ21FrameOutcome.Rejected, "Rejected")]
    [TestCase(SimulatedZ21FrameOutcome.NotModelled, "Not simulated")]
    [TestCase(SimulatedZ21FrameOutcome.Unsupported, "Not supported")]
    [TestCase(SimulatedZ21FrameOutcome.Unhandled, "Unknown command")]
    public static void ALogRow_NamesTimeReasonAndOutcome(SimulatedZ21FrameOutcome outcome, string expected)
    {
        using var rig = new Rig();
        rig.Simulator.Receive("Drive with 28 steps", outcome);

        rig.Panel.Activate();
        var localTime = TimeZoneInfo.ConvertTime(Start, rig.Clock.LocalTimeZone).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.LogRows.Single().ToString(), Is.EqualTo($"{localTime}, Drive with 28 steps, {expected}"));
            Assert.That(rig.Panel.IsLogEmpty, Is.False);
        }
    }

    [Test]
    public static void Clear_EmptiesOnlyTheView_AndLaterEntriesStillAppear()
    {
        using var rig = new Rig();
        rig.Simulator.Receive("first");
        rig.Panel.Activate();

        rig.Panel.ClearLogCommand.Execute(null);
        var emptyAfterClear = rig.Panel.IsLogEmpty && rig.Panel.LogRows.Count == 0;
        rig.Simulator.Receive("second");
        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(emptyAfterClear, Is.True);
            Assert.That(rig.Simulator.Log, Has.Count.EqualTo(2), "The simulated Z21 keeps its log.");
            Assert.That(Descriptions(rig), Is.EqualTo(["second"]));
            Assert.That(rig.Panel.IsLogEmpty, Is.False);
        }
    }

    [Test]
    public static void ClearedRows_StayCleared_AfterSwitchingProjectsAndBack()
    {
        using var rig = new Rig();
        rig.Simulator.Receive("first");
        rig.Panel.Activate();
        rig.Panel.ClearLogCommand.Execute(null);

        rig.Selected.Current = new FakeSimulator();
        rig.Bus.Publish(new SelectedRuntimeChangedEvent());
        rig.Simulator.Receive("second");
        rig.Selected.Current = rig.Simulator;
        rig.Bus.Publish(new SelectedRuntimeChangedEvent());

        Assert.That(Descriptions(rig), Is.EqualTo(["second"]));
    }

    [Test]
    public static void TheLog_KeepsOnlyTheNewestRows_NewestFirst()
    {
        using var rig = new Rig();
        rig.Simulator.Receive("old");
        rig.Panel.Activate();
        for (var index = 1; index <= SimulatedZ21PanelViewModel.MaxLogRows; index++)
        {
            rig.Simulator.Receive($"entry {index}");
        }

        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.LogRows, Has.Count.EqualTo(SimulatedZ21PanelViewModel.MaxLogRows));
            Assert.That(rig.Panel.LogRows[0].Description, Is.EqualTo("entry 200"));
            Assert.That(rig.Panel.LogRows[^1].Description, Is.EqualTo("entry 1"));
        }
    }

    [Test]
    public static void SelectingAnotherProject_ShowsItsSimulatedZ21_AndDropsTheOldResult()
    {
        using var rig = new Rig();
        rig.Simulator.Receive("first project");
        rig.Simulator.Receive("first project");
        rig.Panel.Activate();
        rig.Click(occupied: true);
        var other = new FakeSimulator();
        other.Receive("second project");

        rig.Selected.Current = other;
        rig.Bus.Publish(new SelectedRuntimeChangedEvent());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Descriptions(rig), Is.EqualTo(["second project"]));
            Assert.That(rig.Panel.InjectionResult, Is.Empty);
        }
    }

    [Test]
    public static void TrafficBursts_AreFollowedByOneRefresh_AndLaterTrafficByTheNext()
    {
        using var rig = new Rig();
        rig.Panel.Activate();
        rig.Simulator.Receive("first");
        rig.PublishTraffic();
        rig.PublishTraffic();
        var pending = rig.Clock.PendingTimerCount;
        var rowsBefore = rig.Panel.LogRows.Count;

        rig.Clock.Advance(SimulatedZ21PanelViewModel.RefreshDelay);
        Assert.That(() => rig.Panel.LogRows.Count, Is.EqualTo(1).After(5000, 5));
        rig.Simulator.Receive("second");
        Assert.That(() =>
        {
            rig.PublishTraffic();
            return rig.Clock.PendingTimerCount;
        }, Is.EqualTo(1).After(5000, 5));
        rig.Clock.Advance(SimulatedZ21PanelViewModel.RefreshDelay);
        Assert.That(() => rig.Panel.LogRows.Count, Is.EqualTo(2).After(5000, 5));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pending, Is.EqualTo(1));
            Assert.That(rowsBefore, Is.Zero);
        }
    }

    [Test]
    public static void AHiddenPage_DoesNoWork_AndCatchesUpWhenShown()
    {
        using var rig = new Rig();
        rig.Panel.Activate();
        rig.Panel.Deactivate();
        rig.Simulator.Receive("while hidden");

        rig.PublishTraffic();
        rig.Bus.Publish(new SelectedRuntimeChangedEvent());
        var pending = rig.Clock.PendingTimerCount;
        var rows = rig.Panel.LogRows.Count;
        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pending, Is.Zero);
            Assert.That(rows, Is.Zero);
            Assert.That(Descriptions(rig), Is.EqualTo(["while hidden"]));
        }
    }

    [Test]
    public static void WithTheSimulatorOff_ThePanelIsUnavailable_AndListensToNothing()
    {
        using var rig = new Rig(Z21TransportMode.Off);
        rig.Simulator.Receive("never shown");

        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.IsAvailable, Is.False);
            Assert.That(rig.Panel.LogRows, Is.Empty);
            Assert.That(rig.Bus.GetSubscriberCount<Z21TrafficPacketLoggedEvent>(), Is.Zero);
            Assert.That(rig.Bus.GetSubscriberCount<SelectedRuntimeChangedEvent>(), Is.Zero);
        }
    }

    [TestCase(Z21TransportMode.SimulatorEnabled)]
    [TestCase(Z21TransportMode.SimulatorOnly)]
    public static void Dispose_EndsEverySubscriptionAndAPendingRefresh(Z21TransportMode mode)
    {
        using var rig = new Rig(mode);
        rig.Panel.Activate();
        rig.PublishTraffic();

        rig.Panel.Dispose();
        rig.Panel.Dispose();
        rig.Simulator.Receive("too late");
        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.IsAvailable, Is.True);
            Assert.That(rig.Clock.PendingTimerCount, Is.Zero);
            Assert.That(rig.Panel.LogRows, Is.Empty);
            Assert.That(rig.Bus.GetSubscriberCount<Z21TrafficPacketLoggedEvent>(), Is.Zero);
            Assert.That(rig.Bus.GetSubscriberCount<RuntimeSnapshotChangedEvent>(), Is.Zero);
            Assert.That(rig.Bus.GetSubscriberCount<SelectedRuntimeChangedEvent>(), Is.Zero);
        }
    }

    [Test]
    public static void TheExpansion_IsSaved()
    {
        using var rig = new Rig();

        rig.Panel.IsExpanded = false;

        Assert.That(rig.Settings.Layout.MonitorPage.IsSimulatedZ21Expanded, Is.False);
    }

    [TestCase(false, null, null, "")]
    [TestCase(true, null, null, "Log file: starts with the first command.")]
    [TestCase(true, "run.jsonl", null, "Log file: run.jsonl")]
    [TestCase(true, "run.jsonl", "Disk full.", "Log file ended: Disk full.")]
    public static void TheLogFileLine_SaysWhereTheFileIs_OrWhyItEnded(
        bool isEnabled, string? path, string? reason, string expected)
    {
        using var rig = new Rig(writesLog: isEnabled);
        if (path is not null)
        {
            rig.LogFile.SetFilePath(path);
        }

        if (reason is not null)
        {
            rig.LogFile.SetEndReason(reason);
        }

        rig.Panel.Activate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rig.Panel.HasLogFile, Is.EqualTo(isEnabled));
            Assert.That(rig.Panel.LogFileText, Is.EqualTo(expected));
        }
    }

    [Test]
    public static void TheLogFileLine_FollowsTheFile_WithoutTrafficOfTheSelectedProject()
    {
        using var rig = new Rig(writesLog: true);
        var ended = 0;
        rig.Panel.LogFileEnded += (_, _) => ended++;
        rig.Panel.Activate();

        rig.LogFile.SetFilePath("run.jsonl");
        var opened = rig.Panel.LogFileText;
        var endedWhenOpened = ended;
        rig.LogFile.SetEndReason("Disk full.");
        rig.LogFile.RaiseChanged();
        var afterTheEnd = rig.Panel.LogFileText;
        rig.Panel.Deactivate();
        rig.LogFile.RaiseChanged();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(opened, Is.EqualTo("Log file: run.jsonl"));
            Assert.That(endedWhenOpened, Is.Zero);
            Assert.That(afterTheEnd, Is.EqualTo("Log file ended: Disk full."));
            Assert.That(ended, Is.EqualTo(1), "A hidden page announces nothing.");
        }
    }

    private static IEnumerable<string> Descriptions(Rig rig) => rig.Panel.LogRows.Select(row => row.Description);

    private sealed partial class Rig : IDisposable
    {
        public Rig(Z21TransportMode mode = Z21TransportMode.SimulatorEnabled, bool writesLog = false)
        {
            LogFile = new(new Z21TransportPolicy(mode) { WritesSimulatorLog = writesLog });
            Selected.Current = Simulator;
            var dispatcher = new Mock<IUiDispatcher>();
            dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
            Panel = new SimulatedZ21PanelViewModel(
                Selected,
                LogFile,
                new Z21TransportPolicy(mode),
                Bus,
                TestLayouts.Create(Settings),
                dispatcher.Object,
                Clock,
                NullLogger<SimulatedZ21PanelViewModel>.Instance);
        }

        public FakeSimulator Simulator { get; } = new();

        public FakeSelection Selected { get; } = new();

        public SimulatedZ21LogFileStatus LogFile { get; }

        public EventBus Bus { get; } = new(NullLogger<EventBus>.Instance);

        public ManualTimeProvider Clock { get; } = new(Start);

        public UiSettings Settings { get; } = new();

        public SimulatedZ21PanelViewModel Panel { get; }

        public void Click(bool occupied) =>
            (occupied ? Panel.ReportOccupiedCommand : Panel.ReportFreeCommand).Execute(null);

        public void PublishTraffic() => Bus.Publish(new Z21TrafficPacketLoggedEvent(new Z21TrafficPacket()));

        public void Dispose() => Panel.Dispose();
    }

    private sealed class FakeSelection : ISelectedSimulatedZ21
    {
        public ISimulatedZ21? Current { get; set; }
    }

    private sealed class FakeSimulator : ISimulatedZ21
    {
        public SimulatedZ21State State { get; set; } = new(TrackPowerOn: false, EmergencyStop: false, BroadcastFlags: 0);

        public SimulatedZ21LocoState[] Locos { get; set; } = [];

        public SimulatedZ21TurnoutState[] Turnouts { get; set; } = [];

        public int[] Occupied { get; set; } = [];

        public List<SimulatedZ21LogEntry> Log { get; } = [];

        public List<(int InPort, bool Occupied)> Injected { get; } = [];

        public SimulatedZ21FeedbackOutcome Outcome { get; set; }

        public bool IsDisposed { get; set; }

        public long DroppedReplyCount => 0;

        public long EvictedCaptureCount => 0;

        public void Receive(string description, SimulatedZ21FrameOutcome outcome = SimulatedZ21FrameOutcome.Accepted) =>
            Log.Add(new SimulatedZ21LogEntry(Log.Count + 1, outcome, description) { ReceivedAt = Start });

        public SimulatedZ21FeedbackOutcome SetFeedback(int inPort, bool occupied)
        {
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            Injected.Add((inPort, occupied));
            return Outcome;
        }

        public IReadOnlyList<int> GetOccupiedInPorts() => Occupied;

        public IReadOnlyList<SimulatedZ21WireFrame> GetWireFrames() => [];

        public IReadOnlyList<SimulatedZ21LogEntry> GetLog() => Log.ToArray();

        public SimulatedZ21State GetState() => State;

        public IReadOnlyList<SimulatedZ21LocoState> GetLocos() => Locos;

        public IReadOnlyList<int> GetSubscribedLocos() => [];

        public IReadOnlyList<SimulatedZ21TurnoutState> GetTurnouts() => Turnouts;
    }
}
