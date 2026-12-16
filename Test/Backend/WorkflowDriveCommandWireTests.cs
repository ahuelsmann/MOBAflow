// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend;
using Moba.Backend.Service;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Common.IO;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.Test.Helpers;

using Moq;

/// <summary>
/// End-to-end acceptance for the workflow Command drive action (#578) without hardware: the real command handler,
/// planner, effect adapter and <see cref="Z21"/> client run over the in-process simulated Z21 (#476), and every
/// assertion compares the datagram captured at the transport boundary with literal bytes taken from the Z21 LAN
/// protocol specification (LAN_X_SET_LOCO_DRIVE: 0A 00 40 00 E4 13 ADR_MSB ADR_LSB RVVVVVVV XOR). The encoder's
/// own output is never the oracle.
/// </summary>
[TestFixture]
[Category("Integration")]
internal static class WorkflowDriveCommandWireTests
{
    private const byte XBusLocoHeader = 0xE4;

    private static readonly string[] Directions = ["Forward", "Backward"];

    /// <summary>The 6-byte spec frame prefix of every 128-step drive datagram.</summary>
    private static readonly byte[] DriveHeader = [0x0A, 0x00, 0x40, 0x00, 0xE4, 0x13];

    // Literal spec frames, XOR verified by hand: XOR(E4, 13, MSB, LSB, RVVVVVVV).
    [TestCase(3, 0, "Forward", "0A 00 40 00 E4 13 00 03 80 74", TestName = "{m}(Address3_Forward_Stop)")]
    [TestCase(3, 10, "Backward", "0A 00 40 00 E4 13 00 03 0B FF", TestName = "{m}(Address3_Reverse_Step10)")]
    [TestCase(127, 126, "Forward", "0A 00 40 00 E4 13 00 7F FF 77", TestName = "{m}(Address127_Forward_Step126)")]
    [TestCase(128, 1, "Forward", "0A 00 40 00 E4 13 C0 80 82 35", TestName = "{m}(Address128_Forward_Step1)")]
    [TestCase(9999, 126, "Backward", "0A 00 40 00 E4 13 E7 0F 7F 60", TestName = "{m}(Address9999_Reverse_Step126)")]
    public static async Task CommandAction_PutsTheLiteralSpecFrameOnTheWire(int address, int step, string direction, string expectedHex)
    {
        await WithRigAsync(async rig =>
        {
            await rig.RunAsync(DriveAction(address, step, direction)).ConfigureAwait(false);

            Assert.That(rig.LocoFrames(), Is.EqualTo(new[] { Hex(expectedHex) }));
        }).ConfigureAwait(false);
    }

    [Test]
    public static async Task CommandAction_NeverEncodesANormalSpeedAsEmergencyStop_AndUsesVEqualsStepPlusOne()
    {
        await WithRigAsync(async rig =>
        {
            foreach (var direction in Directions)
            {
                for (var step = 0; step <= 126; step++)
                {
                    await rig.RunAsync(DriveAction(3, step, direction)).ConfigureAwait(false);
                }
            }

            var frames = rig.LocoFrames();
            Assert.That(frames, Has.Count.EqualTo(254));
            for (var i = 0; i < frames.Count; i++)
            {
                var step = i % 127;
                var forward = i < 127;
                var expectedV = step == 0 ? 0 : step + 1;
                var frame = frames[i];
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(frame[8] & 0x7F, Is.EqualTo(expectedV), $"V for step {step}");
                    Assert.That(step == 0 || (frame[8] & 0x7F) != 1, Is.True, "V = 1 is emergency stop and never a normal speed");
                    Assert.That((frame[8] & 0x80) != 0, Is.EqualTo(forward), $"direction bit for step {step}");
                    Assert.That(frame[..6], Is.EqualTo(DriveHeader));
                    Assert.That((byte)(frame[4] ^ frame[5] ^ frame[6] ^ frame[7] ^ frame[8]), Is.EqualTo(frame[9]), "XOR");
                }
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public static async Task EmergencyStop_UsesTheSpecStopFrame_NotAV1DriveFrame()
    {
        await WithRigAsync(async rig =>
        {
            await rig.Z21.SetEmergencyStopAsync().ConfigureAwait(false);

            // LAN_X_SET_STOP per spec: 06 00 40 00 80 80.
            var stop = Hex("06 00 40 00 80 80");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(rig.Transport.GetWireFrames().Any(f => f.Data.Span.SequenceEqual(stop)), Is.True, "LAN_X_SET_STOP frame on the wire");
                Assert.That(rig.LocoFrames(), Is.Empty, "emergency stop must not be a drive frame with V = 1");
            }
        }).ConfigureAwait(false);
    }

    [TestCase(127, 0x00, TestName = "{m}(Address127_HasNoLongAddressMarker)")]
    [TestCase(1, 0x00, TestName = "{m}(Address1_HasNoLongAddressMarker)")]
    [TestCase(128, 0xC0, TestName = "{m}(Address128_HasTheLongAddressMarker)")]
    [TestCase(9999, 0xC0, TestName = "{m}(Address9999_HasTheLongAddressMarker)")]
    public static async Task CommandAction_LongAddressMarker0xC0_IsPresentFor128AndAbsentFor127(int address, int expectedMarker)
    {
        await WithRigAsync(async rig =>
        {
            await rig.RunAsync(DriveAction(address, 5, "Forward")).ConfigureAwait(false);

            var frame = rig.LocoFrames().Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(frame[6] & 0xC0, Is.EqualTo(expectedMarker));
                Assert.That(((frame[6] & 0x3F) << 8) | frame[7], Is.EqualTo(address));
            }
        }).ConfigureAwait(false);
    }

    private static IEnumerable<TestCaseData> FailClosedActions()
    {
        // Legacy: no encoding marker, with or without semantic fields or stored bytes.
        yield return Case("LegacyBytesOnly_DriveShapedFrame", new CommandActionPayload { BytesBase64 = Convert.ToBase64String(Hex("0A 00 40 00 E4 13 00 03 B3 47")) });
        // Valid frame (XOR E4^13^00^03^81 = 75), so it is rejected as legacy and not as malformed.
        yield return Case("LegacyBytesWithEmergencyStopV1", new CommandActionPayload { BytesBase64 = Convert.ToBase64String(Hex("0A 00 40 00 E4 13 00 03 81 75")) });
        yield return Case("LegacySemanticFieldsWithoutEncoding", new CommandActionPayload { Address = 3, Speed = 10, Direction = "Forward" });
        yield return Case("LegacyEncodingZero", new CommandActionPayload { Encoding = 0, Address = 3, Speed = 10, Direction = "Forward" });

        // Unsupported encodings.
        yield return Case("UnsupportedEncoding1", new CommandActionPayload { Encoding = 1, Address = 3, Speed = 10, Direction = "Forward" });
        yield return Case("UnsupportedEncoding3", new CommandActionPayload { Encoding = 3, Address = 3, Speed = 10, Direction = "Forward" });
        yield return Case("UnsupportedEncodingNegative", new CommandActionPayload { Encoding = -1, Address = 3, Speed = 10, Direction = "Forward" });

        // Spec encoding with unusable fields.
        yield return Case("Address0", new CommandActionPayload { Encoding = 2, Address = 0, Speed = 10, Direction = "Forward" });
        yield return Case("Address10000", new CommandActionPayload { Encoding = 2, Address = 10000, Speed = 10, Direction = "Forward" });
        yield return Case("AddressMissing", new CommandActionPayload { Encoding = 2, Speed = 10, Direction = "Forward" });
        yield return Case("SpeedNegative", new CommandActionPayload { Encoding = 2, Address = 3, Speed = -1, Direction = "Forward" });
        yield return Case("Speed127", new CommandActionPayload { Encoding = 2, Address = 3, Speed = 127, Direction = "Forward" });
        yield return Case("DirectionMissing", new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10 });
        yield return Case("DirectionEmpty", new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "" });
        yield return Case("DirectionUnknown", new CommandActionPayload { Encoding = 2, Address = 3, Speed = 10, Direction = "Sideways" });
    }

    [TestCaseSource(nameof(FailClosedActions))]
    public static async Task LegacyAndUnsupportedEncodings_FailClosed_ZeroFramesSent(WorkflowAction action)
    {
        await WithRigAsync(async rig =>
        {
            await rig.RunAsync(action).ConfigureAwait(false);

            // Connect awaits the whole handshake, and the 30 s keepalive and polling timers cannot fire inside a test, so
            // after setup the capture must stay exactly as it was: no drive frame, no LAN_X_SET_STOP, nothing at all.
            using (Assert.EnterMultipleScope())
            {
                Assert.That(rig.Transport.GetWireFrames(), Has.Count.EqualTo(rig.SetupFrameCount), "no outbound frame after setup");
                Assert.That(rig.LocoFrames(), Is.Empty, "no drive frame may reach the wire");
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public static async Task SpecEncodingIgnoresStaleStoredBytes_AndSendsOnlyTheSemanticFrame()
    {
        await WithRigAsync(async rig =>
        {
            var action = DriveAction(3, 10, "Backward");
            action.Command!.BytesBase64 = Convert.ToBase64String(Hex("0A 00 40 00 E4 13 00 03 B3 47"));

            await rig.RunAsync(action).ConfigureAwait(false);

            Assert.That(rig.LocoFrames(), Is.EqualTo(new[] { Hex("0A 00 40 00 E4 13 00 03 0B FF") }));
        }).ConfigureAwait(false);
    }

    [Test]
    public static async Task NonDriveRawCommand_IsStillForwardedUnchanged()
    {
        await WithRigAsync(async rig =>
        {
            var raw = Hex("07 00 40 00 21 24 05");
            var before = rig.Transport.GetWireFrames().Count;

            await rig.RunAsync(new WorkflowAction
            {
                Type = ActionType.Command,
                Command = new CommandActionPayload { BytesBase64 = Convert.ToBase64String(raw) }
            }).ConfigureAwait(false);

            Assert.That(rig.Transport.GetWireFrames().Skip(before).Select(f => f.Data.ToArray()).Any(f => f.AsSpan().SequenceEqual(raw)), Is.True);
        }).ConfigureAwait(false);
    }

    private static async Task WithRigAsync(Func<Rig, Task> body)
    {
        var rig = await Rig.StartAsync().ConfigureAwait(false);
        try
        {
            await body(rig).ConfigureAwait(false);
        }
        finally
        {
            await rig.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static TestCaseData Case(string name, CommandActionPayload payload) =>
        new TestCaseData(new WorkflowAction { Type = ActionType.Command, Command = payload }).SetArgDisplayNames(name);

    private static WorkflowAction DriveAction(int address, int step, string direction) => new()
    {
        Type = ActionType.Command,
        Command = new CommandActionPayload { Encoding = 2, Address = address, Speed = step, Direction = direction }
    };

    private static byte[] Hex(string hex) => hex.Split(' ').Select(part => Convert.ToByte(part, 16)).ToArray();

    private sealed class Rig : IAsyncDisposable
    {
        private readonly CommandWorkflowActionHandler _handler;
        private readonly ActionExecutionContext _context;

        private Rig(SimulatedZ21Transport transport, Z21 z21)
        {
            Transport = transport;
            Z21 = z21;
            var adapter = new ProductionWorkflowEffectAdapter(
                new Mock<IAnnouncementService>().Object,
                new Mock<IFileSystem>().Object,
                NullLogger<ProductionWorkflowEffectAdapter>.Instance);
            _handler = new CommandWorkflowActionHandler(NullLogger<CommandWorkflowActionHandler>.Instance, adapter);
            _context = new ActionExecutionContext { Z21 = z21 };
        }

        public SimulatedZ21Transport Transport { get; }

        public Z21 Z21 { get; }

        /// <summary>Gets the number of datagrams captured once connect and handshake have completed.</summary>
        public int SetupFrameCount { get; private set; }

        public static async Task<Rig> StartAsync()
        {
            var transport = new SimulatedZ21Transport(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
            var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            return new Rig(transport, z21) { SetupFrameCount = transport.GetWireFrames().Count };
        }

        public Task RunAsync(WorkflowAction action) => _handler.ExecuteAsync(action, _context);

        /// <summary>Gets every captured datagram whose X-BUS header is 0xE4 (loco commands), as exact bytes.</summary>
        public List<byte[]> LocoFrames() => Transport.GetWireFrames()
            .Select(frame => frame.Data.ToArray())
            .Where(data => data.Length > 4 && data[2] == 0x40 && data[3] == 0x00 && data[4] == XBusLocoHeader)
            .ToList();

        public async ValueTask DisposeAsync()
        {
            await Z21.DisposeAsync().ConfigureAwait(false);
            Transport.Dispose();
        }
    }
}
