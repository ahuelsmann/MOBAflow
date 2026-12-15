// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using System.Net;

/// <summary>
/// Thrown when a real Z21 is to be connected while only the simulated Z21 may be used (simulator-only mode), so
/// callers can react without matching exception messages. No transport and no socket exists when it is thrown.
/// </summary>
public sealed class RealZ21BlockedException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RealZ21BlockedException"/> class for a blocked address.
    /// </summary>
    /// <param name="address">The blocked address.</param>
    public RealZ21BlockedException(IPAddress address)
        : base($"Real Z21 {address} is blocked because only the simulated Z21 may be used.")
    {
        Address = address;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RealZ21BlockedException"/> class.
    /// </summary>
    public RealZ21BlockedException()
        : base("A real Z21 is blocked because only the simulated Z21 may be used.")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RealZ21BlockedException"/> class with a message.
    /// </summary>
    /// <param name="message">The error message.</param>
    public RealZ21BlockedException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RealZ21BlockedException"/> class with a message and cause.
    /// </summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The cause.</param>
    public RealZ21BlockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Gets the blocked address; null when the exception was created without one.</summary>
    public IPAddress? Address { get; }
}
