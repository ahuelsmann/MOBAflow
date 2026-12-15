// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Simulation;
using Moba.Domain;

using System.Globalization;
using System.Net;

/// <summary>
/// The reserved simulation range 192.0.2.0/24, the startup transport policy and the reasons a project's endpoint
/// source gives for a simulated or blocked Z21 (#476).
/// </summary>
[TestFixture]
internal static class SimulatedZ21AddressTests
{
    [TestCase("192.0.2.21")]
    [TestCase("192.0.2.22")]
    [TestCase("192.0.2.0")]
    [TestCase("192.0.2.255")]
    [TestCase(" 192.0.2.21 ")]
    [TestCase("::ffff:192.0.2.21")]
    [TestCase("3221226005")]
    public static void IsReserved_RecognisesEveryFormOfTheSimulationRange(string address)
    {
        Assert.That(SimulatedZ21Address.IsReserved(address), Is.True);
    }

    [TestCase("192.0.3.21")]
    [TestCase("192.0.1.21")]
    [TestCase("192.168.0.111")]
    [TestCase("2001:db8::1")]
    [TestCase("not an address")]
    [TestCase("")]
    [TestCase(null)]
    public static void IsReserved_LeavesOtherAndInvalidAddressesAlone(string? address)
    {
        Assert.That(SimulatedZ21Address.IsReserved(address), Is.False);
    }

    [Test]
    public static void IsSimulator_IsTrueOnlyForTheSimulatedZ21()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SimulatedZ21Address.IsSimulator(IPAddress.Parse("192.0.2.21")), Is.True);
            Assert.That(SimulatedZ21Address.IsSimulator(IPAddress.Parse("::ffff:192.0.2.21")), Is.True);
            Assert.That(SimulatedZ21Address.IsSimulator(IPAddress.Parse("192.0.2.22")), Is.False);
            Assert.That(SimulatedZ21Address.IsSimulator(IPAddress.Parse("192.168.0.111")), Is.False);
            Assert.That(SimulatedZ21Address.IsSimulator(null), Is.False);
            Assert.That(SimulatedZ21Address.SimulatorAddress, Is.EqualTo(IPAddress.Parse("192.0.2.21")));
        }
    }

    [TestCase(false, false, false, Z21TransportMode.Off)]
    [TestCase(true, false, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(false, true, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(true, true, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(false, false, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(true, false, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(false, true, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(true, true, true, Z21TransportMode.SimulatorOnly)]
    public static void FromStartup_SettingOrSwitchEnables_AndSimulatorOnlyTakesPrecedence(
        bool setting, bool simulatorSwitch, bool simulatorOnlySwitch, Z21TransportMode expected)
    {
        var policy = Z21TransportPolicy.FromStartup(setting, simulatorSwitch, simulatorOnlySwitch);

        Assert.That(policy.Mode, Is.EqualTo(expected));
    }

    [TestCase(false, false, false, Z21TransportMode.Off)]
    [TestCase(true, false, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(false, true, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(true, true, false, Z21TransportMode.SimulatorEnabled)]
    [TestCase(false, false, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(true, false, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(false, true, true, Z21TransportMode.SimulatorOnly)]
    [TestCase(true, true, true, Z21TransportMode.SimulatorOnly)]
    public static void FromStartup_ReadsTheSwitchesFromTheCommandLine(
        bool setting, bool simulatorSwitch, bool simulatorOnlySwitch, Z21TransportMode expected)
    {
        var arguments = new List<string> { @"C:\Program Files\MOBAflow\MOBAflow.exe", "--solution", "sample.json" };
        if (simulatorOnlySwitch)
        {
            arguments.Add(Z21TransportPolicy.SimulatorOnlySwitch);
        }

        if (simulatorSwitch)
        {
            arguments.Add(Z21TransportPolicy.SimulatorSwitch);
        }

        var policy = Z21TransportPolicy.FromStartup(setting, arguments);

        Assert.That(policy.Mode, Is.EqualTo(expected));
    }

    [TestCase("--Z21-SIMULATOR-ONLY", Z21TransportMode.SimulatorOnly)]
    [TestCase("--Z21-Simulator", Z21TransportMode.SimulatorEnabled)]
    [TestCase("--z21-simulator=true", Z21TransportMode.Off)]
    [TestCase("--z21-simulator-on", Z21TransportMode.Off)]
    [TestCase("z21-simulator", Z21TransportMode.Off)]
    [TestCase(" --z21-simulator", Z21TransportMode.Off)]
    [TestCase("", Z21TransportMode.Off)]
    public static void FromStartup_MatchesOnlyTheExactSwitch_IgnoringCaseWithoutCulture(string argument, Z21TransportMode expected)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // Turkish casing maps "i" differently; switches must still match.
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            Assert.That(Z21TransportPolicy.FromStartup(false, (string[])["MOBAflow.exe", argument]).Mode, Is.EqualTo(expected));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public static void FromStartup_WithoutArguments_UsesTheSettingAndRefusesANullList()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Z21TransportPolicy.FromStartup(false, Array.Empty<string>()).Mode, Is.EqualTo(Z21TransportMode.Off));
            Assert.That(Z21TransportPolicy.FromStartup(true, Array.Empty<string>()).Mode, Is.EqualTo(Z21TransportMode.SimulatorEnabled));
            Assert.That(Z21TransportPolicy.FromStartup(false, (string[])[null!, "--z21-simulator"]).Mode, Is.EqualTo(Z21TransportMode.SimulatorEnabled));
            Assert.Throws<ArgumentNullException>(() => Z21TransportPolicy.FromStartup(false, null!));
        }
    }

    [TestCase(Z21TransportMode.Off, "192.0.2.21", Z21TransportPolicy.SimulatorTurnedOffReason)]
    [TestCase(Z21TransportMode.Off, "192.0.2.22", Z21TransportPolicy.ReservedAddressReason)]
    [TestCase(Z21TransportMode.Off, "192.168.0.111", null)]
    [TestCase(Z21TransportMode.SimulatorEnabled, "192.0.2.21", null)]
    [TestCase(Z21TransportMode.SimulatorEnabled, "192.0.2.22", Z21TransportPolicy.ReservedAddressReason)]
    [TestCase(Z21TransportMode.SimulatorEnabled, "192.168.0.111", null)]
    [TestCase(Z21TransportMode.SimulatorOnly, "192.0.2.21", null)]
    [TestCase(Z21TransportMode.SimulatorOnly, "192.0.2.22", Z21TransportPolicy.ReservedAddressReason)]
    [TestCase(Z21TransportMode.SimulatorOnly, "192.168.0.111", Z21TransportPolicy.RealZ21BlockedReason)]
    public static void GetUnavailableReason_FollowsTheModeAndTheReservedRange(Z21TransportMode mode, string address, string? expected)
    {
        var policy = new Z21TransportPolicy(mode);

        Assert.That(policy.GetUnavailableReason(IPAddress.Parse(address)), Is.EqualTo(expected));
    }

    [Test]
    public static async Task EndpointSource_InAHostWithoutSimulatorSupport_RefusesAPersistedSimulatedAssignment()
    {
        var source = new ProjectZ21EndpointSource(() => SimulatedProject("192.0.2.21"));

        var resolution = await source.ResolveAsync().ConfigureAwait(false);

        AssertUnavailable(resolution, Z21TransportPolicy.SimulatorNotSupportedReason);
    }

    [Test]
    public static async Task EndpointSource_WithTheSimulatorOff_SaysSo()
    {
        var source = new ProjectZ21EndpointSource(() => SimulatedProject("192.0.2.21"), transportPolicy: Z21TransportPolicy.Off);

        var resolution = await source.ResolveAsync().ConfigureAwait(false);

        AssertUnavailable(resolution, Z21TransportPolicy.SimulatorTurnedOffReason);
    }

    [Test]
    public static async Task EndpointSource_WithTheSimulatorOn_ResolvesOnlyTheSimulatedZ21()
    {
        var policy = new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled);
        var simulated = new ProjectZ21EndpointSource(() => SimulatedProject("192.0.2.21"), transportPolicy: policy);
        var otherReserved = new ProjectZ21EndpointSource(() => SimulatedProject("192.0.2.22"), transportPolicy: policy);

        var resolved = await simulated.ResolveAsync().ConfigureAwait(false);
        var refused = await otherReserved.ResolveAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Address, Is.EqualTo(SimulatedZ21Address.SimulatorAddress));
            Assert.That(resolved.Error, Is.Null);
            AssertUnavailable(refused, Z21TransportPolicy.ReservedAddressReason);
        }
    }

    [Test]
    public static async Task EndpointSource_InSimulatorOnlyMode_BlocksARealZ21()
    {
        var source = new ProjectZ21EndpointSource(
            () => SimulatedProject("192.168.0.111"), transportPolicy: new Z21TransportPolicy(Z21TransportMode.SimulatorOnly));

        var resolution = await source.ResolveAsync().ConfigureAwait(false);

        AssertUnavailable(resolution, Z21TransportPolicy.RealZ21BlockedReason);
    }

    [Test]
    public static async Task EndpointSource_FixedProjectCopy_AppliesThePolicyToo()
    {
        var source = new ProjectZ21EndpointSource(SimulatedProject("192.0.2.21"), transportPolicy: Z21TransportPolicy.Off);

        var resolution = await source.ResolveAsync().ConfigureAwait(false);

        AssertUnavailable(resolution, Z21TransportPolicy.SimulatorTurnedOffReason);
    }

    private static Project SimulatedProject(string address) =>
        new() { Name = "Simulated", Z21 = { IpAddress = address, Port = 21105 } };

    private static void AssertUnavailable(Z21EndpointResolution resolution, string expectedReason)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolution.Address, Is.Null);
            Assert.That(resolution.Error, Is.EqualTo(expectedReason));
        }
    }
}
