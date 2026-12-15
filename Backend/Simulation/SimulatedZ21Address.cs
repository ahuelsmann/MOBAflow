// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// The addresses reserved for Z21 simulation. The whole RFC 5737 documentation range 192.0.2.0/24 is reserved: no
/// real UDP transport or discovery probe may use it, on any port. Only <see cref="SimulatorAddress"/> resolves to the
/// simulated Z21; every other address in the range stays unavailable.
/// </summary>
public static class SimulatedZ21Address
{
    private const byte RangeFirstOctet = 192;
    private const byte RangeSecondOctet = 0;
    private const byte RangeThirdOctet = 2;
    private const byte SimulatorHostOctet = 21;

    /// <summary>Gets the address of the simulated Z21, 192.0.2.21.</summary>
    public static IPAddress SimulatorAddress =>
        new([RangeFirstOctet, RangeSecondOctet, RangeThirdOctet, SimulatorHostOctet]);

    /// <summary>
    /// Returns true when the text parses to an address inside the reserved range. Surrounding whitespace, integer
    /// notation and IPv4-mapped IPv6 forms count; unparseable text is not reserved.
    /// </summary>
    public static bool IsReserved(string? address) =>
        !string.IsNullOrWhiteSpace(address) && IPAddress.TryParse(address.Trim(), out var parsed) && IsReserved(parsed);

    /// <summary>Returns true when the address lies inside 192.0.2.0/24, also as an IPv4-mapped IPv6 address.</summary>
    public static bool IsReserved(IPAddress? address) =>
        TryGetIpv4Bytes(address, out var bytes)
        && bytes[0] == RangeFirstOctet && bytes[1] == RangeSecondOctet && bytes[2] == RangeThirdOctet;

    /// <summary>
    /// Returns true only when the text parses to the simulated Z21, 192.0.2.21, with the same parsing rules as
    /// <see cref="IsReserved(string?)"/>. Other addresses of the reserved range are not the simulator.
    /// </summary>
    public static bool IsSimulatorAddress(string? address) =>
        !string.IsNullOrWhiteSpace(address) && IPAddress.TryParse(address.Trim(), out var parsed) && IsSimulator(parsed);

    /// <summary>Returns true only for the simulated Z21, 192.0.2.21, also as an IPv4-mapped IPv6 address.</summary>
    public static bool IsSimulator(IPAddress? address) =>
        IsReserved(address) && TryGetIpv4Bytes(address, out var bytes) && bytes[3] == SimulatorHostOctet;

    /// <summary>Throws <see cref="ReservedZ21AddressException"/> when a real transport is asked to use the range.</summary>
    /// <param name="address">The address a real transport or probe is about to use.</param>
    public static void ThrowIfReserved(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (IsReserved(address))
        {
            throw new ReservedZ21AddressException(address);
        }
    }

    private static bool TryGetIpv4Bytes(IPAddress? address, out byte[] bytes)
    {
        bytes = [];
        if (address is null)
        {
            return false;
        }

        var ipv4 = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (ipv4.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        bytes = ipv4.GetAddressBytes();
        return true;
    }
}
