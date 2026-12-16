// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Network;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Test.Helpers;
using Moba.Test.Mocks;

using System.Collections.Concurrent;

/// <summary>
/// Locomotive functions F0-F31 in the simulated Z21 on literal Z21 LAN protocol bytes (#476 S3b, edge cases 63-70
/// and 80). Requests and replies are hand-derived from the spec, never from the app's encoder. Function frames are
/// <c>E4 F8 Adr_MSB Adr_LSB TTNNNNNN</c>; LOCO_INFO carries F0 in DB4 bit 4, F1-F4 in DB4 bits 0-3, F5-F12 in DB5,
/// F13-F20 in DB6, F21-F28 in DB7 and F29-F31 in DB8 bits 0-2.
/// </summary>
[TestFixture]
internal static class SimulatedZ21LocoFunctionTests
{
    private static readonly int[] Loco3 = [3];

    private const string Loco3Stopped = "0F 00 40 00 EF 00 03 04 80 00 00 00 00 00 68";
    private const string Loco3F0 = "0F 00 40 00 EF 00 03 04 80 10 00 00 00 00 78";
    private const string Loco3F1 = "0F 00 40 00 EF 00 03 04 80 01 00 00 00 00 69";
    private const string GetLoco3 = "09 00 40 00 E3 F0 00 03 10";
    private const string FunctionF0On = "0A 00 40 00 E4 F8 00 03 40 5F";
    private const string FunctionF1On = "0A 00 40 00 E4 F8 00 03 41 5E";
    private const string FunctionF1Off = "0A 00 40 00 E4 F8 00 03 01 1E";
    private const string FunctionF1Toggle = "0A 00 40 00 E4 F8 00 03 81 9E";
    private const string FunctionF5Off = "0A 00 40 00 E4 F8 00 03 05 1A";
    private const string Drive3ForwardStop = "0A 00 40 00 E4 13 00 03 80 74";

    // ---------------------------------------------------------------- 63 each function sets exactly its own bit

    [TestCase(0, "0A 00 40 00 E4 F8 00 03 40 5F", "0F 00 40 00 EF 00 03 04 80 10 00 00 00 00 78", TestName = "{m}(F0 is DB4 bit 4)")]
    [TestCase(1, "0A 00 40 00 E4 F8 00 03 41 5E", "0F 00 40 00 EF 00 03 04 80 01 00 00 00 00 69", TestName = "{m}(F1 is DB4 bit 0)")]
    [TestCase(2, "0A 00 40 00 E4 F8 00 03 42 5D", "0F 00 40 00 EF 00 03 04 80 02 00 00 00 00 6A", TestName = "{m}(F2 is DB4 bit 1)")]
    [TestCase(3, "0A 00 40 00 E4 F8 00 03 43 5C", "0F 00 40 00 EF 00 03 04 80 04 00 00 00 00 6C", TestName = "{m}(F3 is DB4 bit 2)")]
    [TestCase(4, "0A 00 40 00 E4 F8 00 03 44 5B", "0F 00 40 00 EF 00 03 04 80 08 00 00 00 00 60", TestName = "{m}(F4 is DB4 bit 3)")]
    [TestCase(5, "0A 00 40 00 E4 F8 00 03 45 5A", "0F 00 40 00 EF 00 03 04 80 00 01 00 00 00 69", TestName = "{m}(F5 is DB5 bit 0)")]
    [TestCase(6, "0A 00 40 00 E4 F8 00 03 46 59", "0F 00 40 00 EF 00 03 04 80 00 02 00 00 00 6A", TestName = "{m}(F6 is DB5 bit 1)")]
    [TestCase(7, "0A 00 40 00 E4 F8 00 03 47 58", "0F 00 40 00 EF 00 03 04 80 00 04 00 00 00 6C", TestName = "{m}(F7 is DB5 bit 2)")]
    [TestCase(8, "0A 00 40 00 E4 F8 00 03 48 57", "0F 00 40 00 EF 00 03 04 80 00 08 00 00 00 60", TestName = "{m}(F8 is DB5 bit 3)")]
    [TestCase(9, "0A 00 40 00 E4 F8 00 03 49 56", "0F 00 40 00 EF 00 03 04 80 00 10 00 00 00 78", TestName = "{m}(F9 is DB5 bit 4)")]
    [TestCase(10, "0A 00 40 00 E4 F8 00 03 4A 55", "0F 00 40 00 EF 00 03 04 80 00 20 00 00 00 48", TestName = "{m}(F10 is DB5 bit 5)")]
    [TestCase(11, "0A 00 40 00 E4 F8 00 03 4B 54", "0F 00 40 00 EF 00 03 04 80 00 40 00 00 00 28", TestName = "{m}(F11 is DB5 bit 6)")]
    [TestCase(12, "0A 00 40 00 E4 F8 00 03 4C 53", "0F 00 40 00 EF 00 03 04 80 00 80 00 00 00 E8", TestName = "{m}(F12 is DB5 bit 7)")]
    [TestCase(13, "0A 00 40 00 E4 F8 00 03 4D 52", "0F 00 40 00 EF 00 03 04 80 00 00 01 00 00 69", TestName = "{m}(F13 is DB6 bit 0)")]
    [TestCase(14, "0A 00 40 00 E4 F8 00 03 4E 51", "0F 00 40 00 EF 00 03 04 80 00 00 02 00 00 6A", TestName = "{m}(F14 is DB6 bit 1)")]
    [TestCase(15, "0A 00 40 00 E4 F8 00 03 4F 50", "0F 00 40 00 EF 00 03 04 80 00 00 04 00 00 6C", TestName = "{m}(F15 is DB6 bit 2)")]
    [TestCase(16, "0A 00 40 00 E4 F8 00 03 50 4F", "0F 00 40 00 EF 00 03 04 80 00 00 08 00 00 60", TestName = "{m}(F16 is DB6 bit 3)")]
    [TestCase(17, "0A 00 40 00 E4 F8 00 03 51 4E", "0F 00 40 00 EF 00 03 04 80 00 00 10 00 00 78", TestName = "{m}(F17 is DB6 bit 4)")]
    [TestCase(18, "0A 00 40 00 E4 F8 00 03 52 4D", "0F 00 40 00 EF 00 03 04 80 00 00 20 00 00 48", TestName = "{m}(F18 is DB6 bit 5)")]
    [TestCase(19, "0A 00 40 00 E4 F8 00 03 53 4C", "0F 00 40 00 EF 00 03 04 80 00 00 40 00 00 28", TestName = "{m}(F19 is DB6 bit 6)")]
    [TestCase(20, "0A 00 40 00 E4 F8 00 03 54 4B", "0F 00 40 00 EF 00 03 04 80 00 00 80 00 00 E8", TestName = "{m}(F20 is DB6 bit 7)")]
    [TestCase(21, "0A 00 40 00 E4 F8 00 03 55 4A", "0F 00 40 00 EF 00 03 04 80 00 00 00 01 00 69", TestName = "{m}(F21 is DB7 bit 0)")]
    [TestCase(22, "0A 00 40 00 E4 F8 00 03 56 49", "0F 00 40 00 EF 00 03 04 80 00 00 00 02 00 6A", TestName = "{m}(F22 is DB7 bit 1)")]
    [TestCase(23, "0A 00 40 00 E4 F8 00 03 57 48", "0F 00 40 00 EF 00 03 04 80 00 00 00 04 00 6C", TestName = "{m}(F23 is DB7 bit 2)")]
    [TestCase(24, "0A 00 40 00 E4 F8 00 03 58 47", "0F 00 40 00 EF 00 03 04 80 00 00 00 08 00 60", TestName = "{m}(F24 is DB7 bit 3)")]
    [TestCase(25, "0A 00 40 00 E4 F8 00 03 59 46", "0F 00 40 00 EF 00 03 04 80 00 00 00 10 00 78", TestName = "{m}(F25 is DB7 bit 4)")]
    [TestCase(26, "0A 00 40 00 E4 F8 00 03 5A 45", "0F 00 40 00 EF 00 03 04 80 00 00 00 20 00 48", TestName = "{m}(F26 is DB7 bit 5)")]
    [TestCase(27, "0A 00 40 00 E4 F8 00 03 5B 44", "0F 00 40 00 EF 00 03 04 80 00 00 00 40 00 28", TestName = "{m}(F27 is DB7 bit 6)")]
    [TestCase(28, "0A 00 40 00 E4 F8 00 03 5C 43", "0F 00 40 00 EF 00 03 04 80 00 00 00 80 00 E8", TestName = "{m}(F28 is DB7 bit 7)")]
    [TestCase(29, "0A 00 40 00 E4 F8 00 03 5D 42", "0F 00 40 00 EF 00 03 04 80 00 00 00 00 01 69", TestName = "{m}(F29 is DB8 bit 0)")]
    [TestCase(30, "0A 00 40 00 E4 F8 00 03 5E 41", "0F 00 40 00 EF 00 03 04 80 00 00 00 00 02 6A", TestName = "{m}(F30 is DB8 bit 1)")]
    [TestCase(31, "0A 00 40 00 E4 F8 00 03 5F 40", "0F 00 40 00 EF 00 03 04 80 00 00 00 00 04 6C", TestName = "{m}(F31 is DB8 bit 2)")]
    public static void FunctionOn_OfASubscribedLoco_SetsExactlyItsOwnBit_InTheLiteralLocoInfo(int function, string request, string expected)
    {
        var device = SubscribedDevice();

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result, expected);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, Forward: true, RawSpeed: 0, Functions: 1u << function) }));
        }
    }

    // ---------------------------------------------------------------- 64 off / toggle

    [Test]
    public static void Case64_OffForAFunctionThatIsAlreadyOff_BroadcastsNothing()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(Drive3ForwardStop));

        var result = device.Apply(Hex(FunctionF5Off));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            Assert.That(result.Description, Does.Contain("unchanged"));
            AssertReplies(result);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0) }));
        }
    }

    [Test]
    public static void Case64_OffForAFunctionOfAnUnknownLoco_StoresNothing()
    {
        var device = SubscribedDevice();

        var result = device.Apply(Hex(FunctionF5Off));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result);
            Assert.That(device.Locos, Is.Empty);
        }
    }

    [Test]
    public static void Case64_OnForAFunctionThatIsAlreadyOn_BroadcastsNothing()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF1On));

        var result = device.Apply(Hex(FunctionF1On));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Description, Does.Contain("unchanged"));
            AssertReplies(result);
        }
    }

    [Test]
    public static void Case64_Off_ForAFunctionThatIsOn_BroadcastsTheLocoInfoWithoutIt()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF1On));

        var result = device.Apply(Hex(FunctionF1Off));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, Loco3Stopped);
            Assert.That(device.Locos.Single().Functions, Is.Zero);
        }
    }

    [Test]
    public static void Case64_ToggleTwice_ReturnsToTheOriginalState_WithTwoBroadcasts()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(Drive3ForwardStop));

        var first = device.Apply(Hex(FunctionF1Toggle));
        var second = device.Apply(Hex(FunctionF1Toggle));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(first, Loco3F1);
            AssertReplies(second, Loco3Stopped);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0) }));
        }
    }

    // ---------------------------------------------------------------- 65 TT = 11 rejected, N 32-63 unsupported

    [TestCase("0A 00 40 00 E4 F8 00 03 C0 DF", TestName = "{m}(TT 11, F0)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 FF E0", TestName = "{m}(TT 11, N 63)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 E0 FF", TestName = "{m}(TT 11, N 32 is rejected for its type first)")]
    public static void FunctionTypeEleven_IsRejected_WithoutReplyOrState(string request)
    {
        var device = SubscribedDevice(0xFFFF_FFFF);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain("function type 11"));
            AssertReplies(result);
            Assert.That(device.Locos, Is.Empty);
        }
    }

    [TestCase("0A 00 40 00 E4 F8 00 03 60 7F", "32", TestName = "{m}(F32 on)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 20 3F", "32", TestName = "{m}(F32 off)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 A0 BF", "32", TestName = "{m}(F32 toggle)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 7F 60", "63", TestName = "{m}(F63 on)")]
    [TestCase("0A 00 40 00 E4 F8 00 03 3F 20", "63", TestName = "{m}(F63 off)")]
    public static void FunctionsAbove31_AreUnsupported_WithoutReplyOrState(string request, string function)
    {
        var device = SubscribedDevice(0xFFFF_FFFF);
        device.Apply(Hex(Drive3ForwardStop));

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Unsupported));
            Assert.That(result.Description, Does.Contain($"function {function}"));
            AssertReplies(result);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0) }));
        }
    }

    // ---------------------------------------------------------------- 66 each command changes only its own part

    [Test]
    public static void Case66_ADrive_KeepsTheFunctions()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF0On));

        var result = device.Apply(Hex("0A 00 40 00 E4 13 00 03 8B 7F"));
        var query = device.Apply(Hex(GetLoco3));

        const string expected = "0F 00 40 00 EF 00 03 04 8B 10 00 00 00 00 73";
        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, expected);
            AssertReplies(query, expected);
            Assert.That(device.Locos.Single().Functions, Is.EqualTo(1u));
        }
    }

    [Test]
    public static void Case66_AFunction_KeepsDirectionAndSpeed()
    {
        var device = SubscribedDevice();
        device.Apply(Hex("0A 00 40 00 E4 13 00 03 0B FF"));

        var result = device.Apply(Hex(FunctionF0On));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, "0F 00 40 00 EF 00 03 04 0B 10 00 00 00 00 F3");
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, Forward: false, RawSpeed: 0x0B, Functions: 1) }));
        }
    }

    [Test]
    public static void Case66_TheGlobalStop_KeepsTheFunctions()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF0On));
        device.Apply(Hex("0A 00 40 00 E4 13 00 03 8B 7F"));

        device.Apply(SimulatedZ21TestFrames.Stop);
        var query = device.Apply(Hex(GetLoco3));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(query, "0F 00 40 00 EF 00 03 04 81 10 00 00 00 00 79");
            Assert.That(device.Locos.Single().Functions, Is.EqualTo(1u));
        }
    }

    [Test]
    public static void Case66_ThePerLocoEmergencyStop_KeepsTheFunctions()
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF0On));

        var result = device.Apply(Hex("0A 00 40 00 E4 13 00 03 81 75"));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, "0F 00 40 00 EF 00 03 04 81 10 00 00 00 00 79");
            Assert.That(device.Locos.Single().Functions, Is.EqualTo(1u));
        }
    }

    // ---------------------------------------------------------------- 67 never-driven loco

    [Test]
    public static void Case67_AFunctionOnANeverDrivenLoco_IsStoredWithForwardAndV0()
    {
        var device = SubscribedDevice();

        var result = device.Apply(Hex(FunctionF0On));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result, Loco3F0);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, Forward: true, RawSpeed: 0, Functions: 1) }));
        }
    }

    // ---------------------------------------------------------------- 68 the address rules of drives

    [TestCase("0A 00 40 00 E4 F8 00 80 40 DC", "without 0xC0 marker", TestName = "{m}(Address 128 without the marker)")]
    [TestCase("0A 00 40 00 E4 F8 40 80 40 9C", "partial 0xC0 marker", TestName = "{m}(Partial marker 0x40)")]
    [TestCase("0A 00 40 00 E4 F8 80 80 40 5C", "partial 0xC0 marker", TestName = "{m}(Partial marker 0x80)")]
    [TestCase("0A 00 40 00 E4 F8 00 00 40 5C", "address 0", TestName = "{m}(Short address 0)")]
    [TestCase("0A 00 40 00 E4 F8 C0 00 40 9C", "address 0", TestName = "{m}(Long-form address 0)")]
    [TestCase("0A 00 40 00 E4 F8 E7 10 40 AB", "address 10000 above 9999", TestName = "{m}(Address 10000)")]
    [TestCase("0A 00 40 00 E4 F8 FF FF 40 5C", "address 16383 above 9999", TestName = "{m}(Address 16383)")]
    public static void FunctionFrames_FollowTheAddressRulesOfDrives_AndAreRejectedWithTheirReason(string request, string reason)
    {
        var device = SubscribedDevice(0xFFFF_FFFF);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Rejected));
            Assert.That(result.Description, Does.Contain(reason));
            AssertReplies(result);
            Assert.That(device.Locos, Is.Empty);
        }
    }

    [TestCase("0A 00 40 00 E4 F8 C0 80 40 1C", 128, "0F 00 40 00 EF C0 80 04 80 10 00 00 00 00 3B", TestName = "{m}(Address 128 with the marker)")]
    [TestCase("0A 00 40 00 E4 F8 00 7F 40 23", 127, "0F 00 40 00 EF 00 7F 04 80 10 00 00 00 00 04", TestName = "{m}(Address 127, short form)")]
    [TestCase("0A 00 40 00 E4 F8 E7 0F 5F AB", 9999, "0F 00 40 00 EF E7 0F 04 80 00 00 00 00 04 87", TestName = "{m}(Address 9999, F31)")]
    [TestCase("0A 00 40 00 E4 F8 C0 03 40 9F", 3, "0F 00 40 00 EF 00 03 04 80 10 00 00 00 00 78", TestName = "{m}(Long-form short address 3 shares the short loco)")]
    public static void FunctionFrames_OfValidAddresses_AreAccepted(string request, int address, string expected)
    {
        var device = SubscribedDevice(0x0001_0000);

        var result = device.Apply(Hex(request));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted), result.Description);
            AssertReplies(result, expected);
            Assert.That(device.Locos.Single().Address, Is.EqualTo(address));
        }
    }

    [Test]
    public static void AFunctionFrame_DoesNotSubscribe()
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(0x0000_0001));

        var result = device.Apply(Hex(FunctionF0On));

        using (Assert.EnterMultipleScope())
        {
            AssertReplies(result);
            Assert.That(device.SubscribedLocos, Is.Empty);
            Assert.That(device.Locos.Single().Functions, Is.EqualTo(1u));
        }
    }

    [Test]
    public static void AFunctionFrame_LeavesTheSubscriptionListUnchanged()
    {
        var device = SubscribedDevice();

        device.Apply(Hex(FunctionF0On));
        device.Apply(Hex("0A 00 40 00 E4 F8 00 7F 40 23"));

        Assert.That(device.SubscribedLocos, Is.EqualTo(Loco3));
    }

    // ---------------------------------------------------------------- 69 all functions off, through the real Z21

    [Test]
    public static async Task Case69_SetAllLocoFunctionsOff_BroadcastsOnceForEachFunctionThatWasOn()
    {
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var z21 = TestRuntimes.CreateZ21(transport, new EventBus(NullLogger<EventBus>.Instance));
        var locoInfos = new ConcurrentQueue<byte[]>();
        var signal = new SemaphoreSlim(0);
        transport.Received += (_, args) =>
        {
            if (args.Buffer.Length > 4 && args.Buffer[4] == 0xEF)
            {
                locoInfos.Enqueue(args.Buffer);
                signal.Release();
            }
        };

        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await z21.GetLocoInfoAsync(3).ConfigureAwait(false);
            await z21.SetLocoFunctionAsync(3, 0, on: true).ConfigureAwait(false);
            await z21.SetLocoFunctionAsync(3, 5, on: true).ConfigureAwait(false);
            await z21.SetLocoFunctionAsync(3, 31, on: true).ConfigureAwait(false);
            await WaitForAsync(signal, 4).ConfigureAwait(false);

            await z21.SetAllLocoFunctionsOffAsync(3).ConfigureAwait(false);
            // Fence: replies arrive in order, so once loco 4 answers, no further broadcast of the batch can be on its way.
            await z21.GetLocoInfoAsync(4).ConfigureAwait(false);
            do
            {
                await WaitForAsync(signal, 1).ConfigureAwait(false);
            }
            while (locoInfos.All(info => info[6] != 4));

            var wireOff = transport.GetWireFrames().Select(frame => frame.Data.ToArray()).Where(frame => frame.Length == 10 && frame[4] == 0xE4 && frame[5] == 0xF8 && (frame[8] & 0xC0) == 0).ToArray();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(wireOff, Has.Length.EqualTo(32), "One off frame for each of F0-F31.");
                Assert.That(locoInfos, Is.EqualTo(new[]
                {
                    Hex(Loco3Stopped),
                    Hex(Loco3F0),
                    Hex("0F 00 40 00 EF 00 03 04 80 10 01 00 00 00 79"),
                    Hex("0F 00 40 00 EF 00 03 04 80 10 01 00 00 04 7D"),
                    Hex("0F 00 40 00 EF 00 03 04 80 00 01 00 00 04 6D"),
                    Hex("0F 00 40 00 EF 00 03 04 80 00 00 00 00 04 6C"),
                    Hex(Loco3Stopped),
                    Hex("0F 00 40 00 EF 00 04 04 80 00 00 00 00 00 6F")
                }), "Three on-broadcasts after the query, then exactly one broadcast for each of the three functions that was on.");
                Assert.That(transport.GetLocos().Single().Functions, Is.Zero);
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
            signal.Dispose();
        }
    }

    // ---------------------------------------------------------------- 70 session end

    [TestCase(false, TestName = "{m}(EndSession)")]
    [TestCase(true, TestName = "{m}(LAN_LOGOFF frame)")]
    public static void Case70_WhenTheSessionEnds_FunctionsAndTurnoutsStay_AndTheSubscriptionsEnd(bool logoff)
    {
        var device = SubscribedDevice();
        device.Apply(Hex(FunctionF0On));
        device.Apply(Hex("09 00 40 00 53 00 C8 89 12"));

        if (logoff)
        {
            device.Apply(SimulatedZ21TestFrames.Logoff);
        }
        else
        {
            device.EndSession();
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(device.SubscribedLocos, Is.Empty);
            Assert.That(device.State.BroadcastFlags, Is.Zero);
            Assert.That(device.Locos, Is.EqualTo(new[] { new SimulatedZ21LocoState(3, true, 0, Functions: 1) }));
            Assert.That(device.Turnouts, Is.EqualTo(new[] { new SimulatedZ21TurnoutState(201, Position: 2) }));
        }

        device.StartSession();
        var locoInfo = device.Apply(Hex(GetLoco3));
        var turnoutInfo = device.Apply(Hex("08 00 40 00 43 00 C8 8B"));
        using (Assert.EnterMultipleScope())
        {
            AssertReplies(locoInfo, Loco3F0);
            AssertReplies(turnoutInfo, "09 00 40 00 43 00 C8 02 89");
        }
    }

    // ---------------------------------------------------------------- 80 power off and emergency stop

    [Test]
    public static void Case80_AFunctionWhileTrackPowerIsOff_IsStored_WithThePolicyNote()
    {
        var device = SubscribedDevice();
        device.Apply(SimulatedZ21TestFrames.TrackPowerOff);

        var result = device.Apply(Hex(FunctionF0On));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Outcome, Is.EqualTo(SimulatedZ21FrameOutcome.Accepted));
            Assert.That(result.Description, Does.Contain("policy: stored while track power is off"));
            AssertReplies(result, Loco3F0);
            Assert.That(device.Locos.Single().Functions, Is.EqualTo(1u));
            Assert.That(device.State.TrackPowerOn, Is.False);
        }
    }

    [Test]
    public static void Case80_AFunctionDuringTheEmergencyStop_IsStored_WithThePolicyNote()
    {
        var device = SubscribedDevice();
        device.Apply(SimulatedZ21TestFrames.Stop);

        var result = device.Apply(Hex(FunctionF0On));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Description, Does.Contain("policy: stored during emergency stop"));
            AssertReplies(result, Loco3F0);
            Assert.That(device.State.EmergencyStop, Is.True);
        }
    }

    [Test]
    public static void TheDecodedLog_NamesTheAddressAndTheFunction()
    {
        var device = SubscribedDevice();

        var result = device.Apply(Hex("0A 00 40 00 E4 F8 00 03 5D 42"));

        Assert.That(result.Description, Does.Contain("loco 3").And.Contain("F29").And.Contain("on"));
    }

    // ---------------------------------------------------------------- 83 no real transport

    [Test]
    public static async Task Case83_FunctionCommandsOnTheSimulatedZ21_CreateNoRealTransport()
    {
        var policy = new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled);
        using var real = new FakeUdpClientWrapper();
        var realCreated = 0;
        using var simulated = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        IUdpClientWrapper CreateReal()
        {
            Interlocked.Increment(ref realCreated);
            return real;
        }

        using var selector = new Z21TransportSelector(policy, CreateReal, () => simulated);
        var z21 = TestRuntimes.CreateZ21(selector, new EventBus(NullLogger<EventBus>.Instance));
        try
        {
            await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await z21.SetLocoFunctionAsync(3, 0, on: true).ConfigureAwait(false);
            await z21.SetTurnoutAsync(201, 1, activate: true).ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(realCreated, Is.Zero);
                Assert.That(real.SentPayloads, Is.Empty);
                Assert.That(simulated.GetWireFrames().Select(frame => frame.Data.ToArray()),
                    Has.Some.EqualTo(Hex(FunctionF0On)).And.Some.EqualTo(Hex("09 00 40 00 53 00 C8 89 12")));
            }
        }
        finally
        {
            await z21.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static SimulatedZ21Device SubscribedDevice(uint flags = 0x0000_0001)
    {
        var device = new SimulatedZ21Device();
        device.Apply(SimulatedZ21TestFrames.SetFlags(flags));
        device.Apply(Hex(GetLoco3));
        return device;
    }

    private static byte[] Hex(string hex) => FrameTestData.Hex(hex);

    private static void AssertReplies(SimulatedZ21FrameResult result, params string[] expected) =>
        Assert.That(result.Replies.Select(reply => reply.ToArray()), Is.EqualTo(expected.Select(Hex)));

    private static async Task WaitForAsync(SemaphoreSlim signal, int count)
    {
        for (var index = 0; index < count; index++)
        {
            Assert.That(await signal.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false), Is.True, "A LOCO_INFO arrived in time.");
        }
    }
}
