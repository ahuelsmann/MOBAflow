// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using System.Net;

/// <summary>
/// Thrown when a real UDP transport is asked to use an address reserved for Z21 simulation, so callers can react
/// without matching exception messages. No socket exists when it is thrown.
/// </summary>
public sealed class ReservedZ21AddressException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReservedZ21AddressException"/> class for a refused address.
    /// </summary>
    /// <param name="address">The refused address.</param>
    public ReservedZ21AddressException(IPAddress address)
        : base($"Z21 address {address} is reserved for simulation and never used for real network traffic.")
    {
        Address = address;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReservedZ21AddressException"/> class.
    /// </summary>
    public ReservedZ21AddressException()
        : base("The Z21 address is reserved for simulation and never used for real network traffic.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReservedZ21AddressException"/> class with a message.
    /// </summary>
    /// <param name="message">The error message.</param>
    public ReservedZ21AddressException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ReservedZ21AddressException"/> class with a message and cause.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The cause.</param>
    public ReservedZ21AddressException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets the refused address; null when the exception was created without one.</summary>
    public IPAddress? Address { get; }
}
